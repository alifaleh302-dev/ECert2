import '../core/api/api_client.dart';
import '../core/utils/json_utils.dart';
import '../models/portal_models.dart';
import '../models/registration_models.dart';

abstract class PortalRepository {
  Future<PortalProfile> me();

  Future<PortalDashboard> dashboard();

  Future<List<PortalCourseCard>> courses();

  Future<List<PortalCertificateRow>> certificates();

  Future<List<PortalPaymentRow>> payments();

  Future<List<PortalInvoiceRow>> invoices();

  Future<PortalNotificationsPage> notifications();

  Future<List<PortalNotice>> news();

  Future<List<PortalApplicationRow>> applications();

  Future<RegistrationForm> registrationForm(int courseId);

  Future<ApplicationReceipt> apply(RegistrationRequest request);

  Future<void> registerPushDevice({
    required String token,
    required String platform,
    String? deviceName,
    String? appVersion,
  });

  Future<void> unregisterPushDevice(String token);
}

class HttpPortalRepository implements PortalRepository {
  HttpPortalRepository(this._api);

  final ApiClient _api;

  List<T> _parseList<T>(
    Object? payload,
    T Function(Map<String, dynamic> json) parse,
  ) {
    final list = payload is List ? payload : asList(asMap(payload)['items']);
    return list
        .whereType<Map>()
        .map((item) => parse(asMap(item)))
        .toList(growable: false);
  }

  @override
  Future<PortalProfile> me() async {
    return PortalProfile.fromJson(await _api.getObject('/api/portal/me'));
  }

  @override
  Future<PortalDashboard> dashboard() async {
    return PortalDashboard.fromJson(
      await _api.getObject('/api/portal/dashboard'),
    );
  }

  @override
  Future<List<PortalCourseCard>> courses() async {
    return _parseList(
      await _api.getPayload('/api/portal/courses'),
      PortalCourseCard.fromJson,
    );
  }

  @override
  Future<List<PortalCertificateRow>> certificates() async {
    return _parseList(
      await _api.getPayload('/api/portal/certificates'),
      PortalCertificateRow.fromJson,
    );
  }

  @override
  Future<List<PortalPaymentRow>> payments() async {
    return _parseList(
      await _api.getPayload('/api/portal/payments'),
      PortalPaymentRow.fromJson,
    );
  }

  @override
  Future<List<PortalInvoiceRow>> invoices() async {
    return _parseList(
      await _api.getPayload('/api/portal/invoices'),
      PortalInvoiceRow.fromJson,
    );
  }

  @override
  Future<PortalNotificationsPage> notifications() async {
    return PortalNotificationsPage.fromJson(
      await _api.getObject('/api/portal/notifications'),
    );
  }

  @override
  Future<List<PortalNotice>> news() async {
    return _parseList(
      await _api.getPayload('/api/portal/news'),
      PortalNotice.fromJson,
    );
  }

  @override
  Future<List<PortalApplicationRow>> applications() async {
    return _parseList(
      await _api.getPayload('/api/portal/applications'),
      PortalApplicationRow.fromJson,
    );
  }

  @override
  Future<RegistrationForm> registrationForm(int courseId) async {
    return RegistrationForm.fromJson(
      await _api.getObject('/api/portal/registration/$courseId'),
    );
  }

  @override
  Future<ApplicationReceipt> apply(RegistrationRequest request) async {
    return ApplicationReceipt.fromJson(
      await _api.postObject(
        '/api/portal/applications',
        body: request.toJson(),
        auth: true,
      ),
    );
  }

  @override
  Future<void> registerPushDevice({
    required String token,
    required String platform,
    String? deviceName,
    String? appVersion,
  }) async {
    await _api.postObject(
      '/api/portal/push-devices',
      body: {
        'token': token,
        'platform': platform,
        'deviceName': deviceName,
        'appVersion': appVersion,
      },
      auth: true,
    );
  }

  @override
  Future<void> unregisterPushDevice(String token) async {
    await _api.deleteEmpty(
      '/api/portal/push-devices',
      body: {'token': token},
      auth: true,
    );
  }
}
