import 'dart:convert';
import 'dart:typed_data';

import 'package:dio/dio.dart';
import 'package:ecert_mobile/core/api/api_client.dart';
import 'package:ecert_mobile/core/storage/token_store.dart';
import 'package:ecert_mobile/data/portal_repository.dart';
import 'package:ecert_mobile/models/registration_models.dart';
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
  test('loads the registration form for the requested course', () async {
    final calls = <RequestOptions>[];
    final repository = _repository(
      _FakeAdapter((options) async {
        calls.add(options);
        return _json({
          'success': true,
          'data': {
            'courseId': 9,
            'courseName': 'دورة اختبار',
            'studentNumber': 'STU-1',
            'phone': '+967700000000',
            'batches': [
              {'batchId': 4, 'batchCode': 'B-1', 'price': 500},
            ],
          },
        });
      }),
    );

    final form = await repository.registrationForm(9);

    expect(calls.single.method, 'GET');
    expect(calls.single.path, '/api/portal/registration/9');
    expect(form.courseId, 9);
    expect(form.initialBatch?.batchId, 4);
  });

  test('submits the application and parses the receipt', () async {
    final calls = <RequestOptions>[];
    final repository = _repository(
      _FakeAdapter((options) async {
        calls.add(options);
        return _json({
          'success': true,
          'message': 'تم إرسال طلب التسجيل.',
          'data': {
            'applicationId': 77,
            'applicationNumber': 'APP-77',
            'courseName': 'دورة اختبار',
            'batchCode': 'B-1',
            'stage': 'Submitted',
            'stageLabel': 'تم الإرسال',
            'waitlisted': true,
          },
        });
      }),
    );

    final receipt = await repository.apply(
      const RegistrationRequest(
        courseId: 9,
        batchId: 4,
        acceptTerms: true,
        gender: 'Male',
      ),
    );

    expect(calls.single.method, 'POST');
    expect(calls.single.path, '/api/portal/applications');
    final body = calls.single.data as Map<String, dynamic>;
    expect(body['courseId'], 9);
    expect(body['batchId'], 4);
    expect(body['acceptTerms'], isTrue);
    expect(body['gender'], 'Male');
    expect(receipt.applicationNumber, 'APP-77');
    expect(receipt.waitlisted, isTrue);
  });
}
