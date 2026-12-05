import 'dart:convert';
import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:ecert_mobile/core/api/api_client.dart';
import 'package:ecert_mobile/core/storage/token_store.dart';
import 'package:ecert_mobile/data/home_repository.dart';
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

HttpHomeRepository _repository(_FakeAdapter adapter) {
  final dio = Dio()..httpClientAdapter = adapter;
  return HttpHomeRepository(
    ApiClient(
      tokenStore: MemoryTokenStore(),
      dio: dio,
      baseUrl: 'https://api.test',
    ),
  );
}

void main() {
  test('certificate verification forwards the signed link signature', () async {
    final calls = <RequestOptions>[];
    final repository = _repository(
      _FakeAdapter((options) async {
        calls.add(options);
        return _json({
          'success': true,
          'data': {
            'valid': true,
            'publicId': 'EC-2026-1',
            'studentName': 'طالب',
            'courseName': 'دورة',
            'issuedAt': '2026-12-01',
            'status': 'Valid',
          },
        });
      }),
    );

    final result = await repository.verifyCertificate(
      'EC-2026-1',
      signature: 'signed-token',
    );

    expect(result.valid, isTrue);
    expect(calls.single.path, '/api/v1/public/certificates/EC-2026-1');
    expect(calls.single.queryParameters, {'sig': 'signed-token'});
  });

  test('certificate verification omits an empty signature', () async {
    final calls = <RequestOptions>[];
    final repository = _repository(
      _FakeAdapter((options) async {
        calls.add(options);
        return _json({
          'success': true,
          'data': {'valid': false, 'publicId': 'EC-2026-1'},
        });
      }),
    );

    await repository.verifyCertificate('EC-2026-1');

    expect(calls.single.queryParameters, isEmpty);
  });
}
