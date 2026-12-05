import 'dart:convert';
import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:ecert_mobile/core/api/api_client.dart';
import 'package:ecert_mobile/core/storage/auth_tokens.dart';
import 'package:ecert_mobile/core/storage/token_store.dart';
import 'package:ecert_mobile/data/auth_repository.dart';
import 'package:flutter_test/flutter_test.dart';

class _FakeAdapter implements HttpClientAdapter {
  _FakeAdapter(this.handler);

  final Future<ResponseBody> Function(RequestOptions options) handler;

  @override
  Future<ResponseBody> fetch(
    RequestOptions options,
    Stream<Uint8List>? requestStream,
    Future<void>? cancelFuture,
  ) => handler(options);

  @override
  void close({bool force = false}) {}
}

void main() {
  test(
    'logout revokes the stored refresh token without rotating it first',
    () async {
      final store = MemoryTokenStore(
        const AuthTokens(accessToken: 'access', refreshToken: 'refresh'),
      );
      RequestOptions? seen;
      final dio = Dio()
        ..httpClientAdapter = _FakeAdapter((options) async {
          seen = options;
          return ResponseBody.fromString(
            jsonEncode({'success': true, 'message': 'تم تسجيل الخروج.'}),
            200,
            headers: {
              Headers.contentTypeHeader: [Headers.jsonContentType],
            },
          );
        });

      final repository = HttpAuthRepository(
        ApiClient(tokenStore: store, dio: dio, baseUrl: 'https://api.test'),
      );

      await repository.logout();

      expect(seen?.path, '/api/portal/auth/logout');
      expect(seen?.data, {'refreshToken': 'refresh'});
      expect(seen?.headers['Authorization'], isNull);
      expect(store.current, isNull);
    },
  );
}
