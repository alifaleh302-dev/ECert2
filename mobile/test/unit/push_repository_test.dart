import 'dart:convert';
import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:ecert_mobile/core/api/api_client.dart';
import 'package:ecert_mobile/core/config/firebase_config.dart';
import 'package:ecert_mobile/core/storage/token_store.dart';
import 'package:ecert_mobile/data/portal_repository.dart';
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

ResponseBody _json(Object body) => ResponseBody.fromString(
  jsonEncode(body),
  200,
  headers: {
    Headers.contentTypeHeader: [Headers.jsonContentType],
  },
);

HttpPortalRepository _repository(_FakeAdapter adapter) {
  final dio = Dio()..httpClientAdapter = adapter;
  return HttpPortalRepository(
    ApiClient(
      tokenStore: MemoryTokenStore(),
      dio: dio,
      baseUrl: 'https://api.test',
    ),
  );
}

void main() {
  test(
    'registers the Firebase installation id with the authenticated API',
    () async {
      final calls = <RequestOptions>[];
      final repository = _repository(
        _FakeAdapter((options) async {
          calls.add(options);
          return _json({
            'success': true,
            'data': {'deviceId': 3},
          });
        }),
      );

      await repository.registerPushDevice(
        token: 'installation-1',
        platform: 'android',
        deviceName: 'android',
        appVersion: '1.0.0',
      );

      expect(calls.single.method, 'POST');
      expect(calls.single.path, '/api/portal/push-devices');
      expect(calls.single.data, {
        'token': 'installation-1',
        'platform': 'android',
        'deviceName': 'android',
        'appVersion': '1.0.0',
      });
    },
  );

  test('unregisters the installation id with a DELETE body', () async {
    final calls = <RequestOptions>[];
    final repository = _repository(
      _FakeAdapter((options) async {
        calls.add(options);
        return _json({'success': true});
      }),
    );

    await repository.unregisterPushDevice('installation-1');

    expect(calls.single.method, 'DELETE');
    expect(calls.single.path, '/api/portal/push-devices');
    expect(calls.single.data, {'token': 'installation-1'});
  });

  test(
    'Firebase client configuration stays disabled without build defines',
    () {
      expect(FirebaseConfig.isConfigured, isFalse);
      expect(FirebaseConfig.options, isNull);
    },
  );
}
