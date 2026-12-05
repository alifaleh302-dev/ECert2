import 'dart:convert';
import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:ecert_mobile/core/api/api_client.dart';
import 'package:ecert_mobile/core/api/api_exception.dart';
import 'package:ecert_mobile/core/storage/auth_tokens.dart';
import 'package:ecert_mobile/core/storage/token_store.dart';
import 'package:flutter_test/flutter_test.dart';

class _FakeAdapter implements HttpClientAdapter {
  _FakeAdapter(this.handler);

  final Future<ResponseBody> Function(RequestOptions options) handler;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) {
    return handler(options);
  }

  @override
  void close({bool force = false}) {}
}

ResponseBody _json(Object body, [int status = 200]) {
  return ResponseBody.fromString(
    jsonEncode(body),
    status,
    headers: {
      Headers.contentTypeHeader: [Headers.jsonContentType],
    },
  );
}

ApiClient _client(
  _FakeAdapter adapter, {
  TokenStore? store,
  void Function()? onSessionExpired,
}) {
  final dio = Dio();
  dio.httpClientAdapter = adapter;
  return ApiClient(
    tokenStore: store ?? MemoryTokenStore(),
    dio: dio,
    baseUrl: 'https://api.test',
    onSessionExpired: onSessionExpired,
  );
}

void main() {
  group('ApiClient envelope', () {
    test('unwraps data and sends Arabic Accept-Language', () async {
      final calls = <RequestOptions>[];
      final client = _client(
        _FakeAdapter((options) async {
          calls.add(options);
          return _json({
            'success': true,
            'data': {'name': 'مركز ECert'},
          });
        }),
      );

      final payload = await client.getPayload(
        '/api/v1/public/home',
        auth: false,
      );

      expect(payload, {'name': 'مركز ECert'});
      expect(calls.single.headers['Accept-Language'], 'ar');
      expect(calls.single.headers['Authorization'], isNull);
    });

    test('attaches bearer token for authenticated calls', () async {
      final store = MemoryTokenStore(
        const AuthTokens(accessToken: 'access-1', refreshToken: 'refresh-1'),
      );
      RequestOptions? seen;
      final client = _client(
        _FakeAdapter((options) async {
          seen = options;
          return _json({
            'success': true,
            'data': {'studentId': 1},
          });
        }),
        store: store,
      );

      final data = await client.getObject('/api/v1/portal/me');

      expect(data['studentId'], 1);
      expect(seen?.headers['Authorization'], 'Bearer access-1');
    });

    test('surfaces business errors with the server Arabic message', () async {
      final client = _client(
        _FakeAdapter(
          (options) async =>
              _json({'success': false, 'message': 'رقم الهاتف غير صحيح'}),
        ),
      );

      await expectLater(
        client.postObject(
          '/api/portal/auth/request-code',
          body: {'identifier': '000'},
        ),
        throwsA(
          isA<ApiException>()
              .having((e) => e.kind, 'kind', ApiErrorKind.business)
              .having((e) => e.message, 'message', 'رقم الهاتف غير صحيح'),
        ),
      );
    });
  });

  group('ApiClient refresh rotation', () {
    test('refreshes once on 401, rotates tokens and retries', () async {
      final store = MemoryTokenStore(
        const AuthTokens(accessToken: 'old', refreshToken: 'r1'),
      );
      final authorization = <String?>[];
      var refreshCalls = 0;
      Map<String, dynamic>? refreshBody;

      final client = _client(
        _FakeAdapter((options) async {
          if (options.path == '/api/portal/auth/refresh') {
            refreshCalls++;
            refreshBody = (options.data as Map).cast<String, dynamic>();
            return _json({
              'success': true,
              'data': {
                'accessToken': 'new',
                'refreshToken': 'r2',
                'accessTokenExpiresAt': '2030-01-01T00:00:00Z',
              },
            });
          }

          authorization.add(options.headers['Authorization'] as String?);
          if (options.headers['Authorization'] == 'Bearer old') {
            return _json({'success': false, 'message': 'انتهت الجلسة'}, 401);
          }
          return _json({
            'success': true,
            'data': {'studentId': 7},
          });
        }),
        store: store,
      );

      final data = await client.getObject('/api/v1/portal/me');

      expect(data['studentId'], 7);
      expect(refreshCalls, 1);
      expect(refreshBody, {'refreshToken': 'r1'});
      expect(authorization, ['Bearer old', 'Bearer new']);
      expect(store.current?.accessToken, 'new');
      expect(store.current?.refreshToken, 'r2');
      expect(client.tokens?.accessToken, 'new');
    });

    test('expires the session when the refresh token is rejected', () async {
      final store = MemoryTokenStore(
        const AuthTokens(accessToken: 'old', refreshToken: 'r1'),
      );
      var expired = 0;

      final client = _client(
        _FakeAdapter((options) async {
          if (options.path == '/api/portal/auth/refresh') {
            return _json({'success': false, 'message': 'invalid'}, 401);
          }
          return _json({'success': false, 'message': 'expired'}, 401);
        }),
        store: store,
        onSessionExpired: () => expired++,
      );

      await expectLater(
        client.getObject('/api/v1/portal/me'),
        throwsA(
          isA<ApiException>().having(
            (e) => e.kind,
            'kind',
            ApiErrorKind.unauthorized,
          ),
        ),
      );
      expect(store.current, isNull);
      expect(expired, 1);
    });

    test('single-flight refresh for concurrent 401 responses', () async {
      final store = MemoryTokenStore(
        const AuthTokens(accessToken: 'old', refreshToken: 'r1'),
      );
      var refreshCalls = 0;
      final seenTokens = <String?>[];

      final client = _client(
        _FakeAdapter((options) async {
          if (options.path == '/api/portal/auth/refresh') {
            refreshCalls++;
            await Future<void>.delayed(const Duration(milliseconds: 20));
            return _json({
              'success': true,
              'data': {'accessToken': 'new', 'refreshToken': 'r2'},
            });
          }

          final auth = options.headers['Authorization'] as String?;
          seenTokens.add(auth);
          if (auth == 'Bearer old') {
            return _json({'success': false, 'message': 'expired'}, 401);
          }
          return _json({
            'success': true,
            'data': {'ok': true},
          });
        }),
        store: store,
      );

      await Future.wait([
        client.getObject('/api/v1/portal/me'),
        client.getObject('/api/v1/portal/dashboard'),
      ]);

      expect(refreshCalls, 1);
      expect(seenTokens.where((t) => t == 'Bearer old'), hasLength(2));
      expect(seenTokens.where((t) => t == 'Bearer new'), hasLength(2));
    });

    test('expires the session when the retried request is still 401', () async {
      final store = MemoryTokenStore(
        const AuthTokens(accessToken: 'old', refreshToken: 'r1'),
      );
      var expired = 0;

      final client = _client(
        _FakeAdapter((options) async {
          if (options.path == '/api/portal/auth/refresh') {
            return _json({
              'success': true,
              'data': {'accessToken': 'new', 'refreshToken': 'r2'},
            });
          }
          return _json({'success': false, 'message': 'expired'}, 401);
        }),
        store: store,
        onSessionExpired: () => expired++,
      );

      await expectLater(
        client.getObject('/api/v1/portal/me'),
        throwsA(
          isA<ApiException>().having(
            (e) => e.kind,
            'kind',
            ApiErrorKind.unauthorized,
          ),
        ),
      );
      expect(store.current, isNull);
      expect(expired, 1);
    });

    test(
      'keeps using the current token when proactive refresh is offline',
      () async {
        final store = MemoryTokenStore(
          AuthTokens(
            accessToken: 'still-valid',
            refreshToken: 'r1',
            accessTokenExpiresAt: DateTime.now().add(
              const Duration(seconds: 10),
            ),
          ),
        );
        String? seenAuthorization;

        final client = _client(
          _FakeAdapter((options) async {
            if (options.path == '/api/portal/auth/refresh') {
              throw DioException(
                requestOptions: options,
                type: DioExceptionType.connectionError,
              );
            }
            seenAuthorization = options.headers['Authorization'] as String?;
            return _json({
              'success': true,
              'data': {'ok': true},
            });
          }),
          store: store,
        );

        final data = await client.getObject('/api/v1/portal/me');

        expect(data['ok'], isTrue);
        expect(seenAuthorization, 'Bearer still-valid');
        expect(store.current?.accessToken, 'still-valid');
        expect(store.current?.refreshToken, 'r1');
      },
    );

    test(
      'keeps tokens when the refresh request fails at transport level',
      () async {
        final store = MemoryTokenStore(
          const AuthTokens(accessToken: 'old', refreshToken: 'r1'),
        );

        final client = _client(
          _FakeAdapter((options) async {
            if (options.path == '/api/portal/auth/refresh') {
              throw DioException(
                requestOptions: options,
                type: DioExceptionType.connectionError,
                message: 'offline',
              );
            }
            return _json({'success': false, 'message': 'expired'}, 401);
          }),
          store: store,
        );

        await expectLater(
          client.getObject('/api/v1/portal/me'),
          throwsA(
            isA<ApiException>().having((e) => e.isNetwork, 'isNetwork', isTrue),
          ),
        );
        expect(store.current?.accessToken, 'old');
        expect(store.current?.refreshToken, 'r1');
      },
    );
  });

  group('ApiClient errors', () {
    test('maps transport failures to Arabic retryable errors', () async {
      final client = _client(
        _FakeAdapter(
          (options) async => throw DioException(
            requestOptions: options,
            type: DioExceptionType.connectionError,
            message: 'offline',
          ),
        ),
      );

      await expectLater(
        client.getPayload('/api/v1/public/home', auth: false),
        throwsA(
          isA<ApiException>()
              .having((e) => e.kind, 'kind', ApiErrorKind.network)
              .having((e) => e.message, 'message', contains('تعذر الاتصال')),
        ),
      );
    });

    test('maps unimplemented endpoints to unavailable', () async {
      final client = _client(
        _FakeAdapter((options) async => _json('Not Found', 404)),
      );

      await expectLater(
        client.getPayload('/api/v1/public/certificates/verify/x', auth: false),
        throwsA(
          isA<ApiException>()
              .having((e) => e.isUnavailable, 'isUnavailable', isTrue)
              .having((e) => e.message, 'message', 'غير متاح بعد'),
        ),
      );
    });
  });

  group('ApiClient media urls', () {
    test('resolves relative media paths against the base url', () {
      final client = _client(_FakeAdapter((options) async => _json({})));
      expect(
        client.resolveMediaUrl('/media/logo.png'),
        'https://api.test/media/logo.png',
      );
      expect(
        client.resolveMediaUrl('media/logo.png'),
        'https://api.test/media/logo.png',
      );
      expect(
        client.resolveMediaUrl('https://cdn.test/logo.png'),
        'https://cdn.test/logo.png',
      );
      expect(client.resolveMediaUrl(null), isNull);
    });
  });
}
