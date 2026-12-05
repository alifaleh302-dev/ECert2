import '../utils/json_utils.dart';

/// Machine-readable error categories used by screens to pick the right state.
enum ApiErrorKind {
  network,
  timeout,
  unauthorized,
  forbidden,
  notFound,
  unavailable,
  rateLimited,
  server,
  business,
  invalidResponse,
  unknown,
}

/// A single typed exception carrying an Arabic message ready for display.
class ApiException implements Exception {
  const ApiException({
    required this.kind,
    required this.message,
    this.statusCode,
  });

  final ApiErrorKind kind;
  final String message;
  final int? statusCode;

  bool get isUnauthorized => kind == ApiErrorKind.unauthorized;
  bool get isUnavailable => kind == ApiErrorKind.unavailable;
  bool get isNetwork =>
      kind == ApiErrorKind.network || kind == ApiErrorKind.timeout;

  static String defaultMessage(ApiErrorKind kind) {
    switch (kind) {
      case ApiErrorKind.network:
        return 'تعذر الاتصال بالخادم. تحقق من الإنترنت ثم أعد المحاولة.';
      case ApiErrorKind.timeout:
        return 'انتهت مدة الاتصال بالخادم. أعد المحاولة.';
      case ApiErrorKind.unauthorized:
        return 'انتهت الجلسة. سجّل الدخول من جديد.';
      case ApiErrorKind.forbidden:
        return 'لا تملك صلاحية لهذا الإجراء.';
      case ApiErrorKind.notFound:
        return 'العنصر المطلوب غير موجود.';
      case ApiErrorKind.unavailable:
        return 'غير متاح بعد';
      case ApiErrorKind.rateLimited:
        return 'محاولات كثيرة. انتظر قليلاً ثم أعد المحاولة.';
      case ApiErrorKind.server:
        return 'حدث خطأ في الخادم. أعد المحاولة لاحقاً.';
      case ApiErrorKind.business:
        return 'تعذر إكمال العملية.';
      case ApiErrorKind.invalidResponse:
        return 'وصل رد غير متوقع من الخادم.';
      case ApiErrorKind.unknown:
        return 'حدث خطأ غير متوقع. أعد المحاولة.';
    }
  }

  /// Maps an HTTP response to a typed error. A 404/405/501 without the standard
  /// `{ success, message }` envelope means the endpoint is not deployed yet, so
  /// screens show «غير متاح بعد» instead of a misleading «غير موجود».
  factory ApiException.fromResponse(int statusCode, Object? body) {
    String? serverMessage;
    var hasEnvelope = false;
    if (body is Map) {
      if (body['success'] is bool) {
        hasEnvelope = true;
        serverMessage = asString(body['message']);
      } else {
        serverMessage =
            asString(body['message']) ??
            asString(body['detail']) ??
            asString(body['title']);
      }
    }

    ApiErrorKind kind;
    if (statusCode == 401) {
      kind = ApiErrorKind.unauthorized;
    } else if (statusCode == 403) {
      kind = ApiErrorKind.forbidden;
    } else if (statusCode == 404 || statusCode == 405 || statusCode == 501) {
      kind = hasEnvelope ? ApiErrorKind.notFound : ApiErrorKind.unavailable;
    } else if (statusCode == 429) {
      kind = ApiErrorKind.rateLimited;
    } else if (statusCode >= 500) {
      kind = ApiErrorKind.server;
    } else if (hasEnvelope) {
      kind = ApiErrorKind.business;
    } else {
      kind = ApiErrorKind.unknown;
    }

    final fallback = kind == ApiErrorKind.unavailable
        ? 'غير متاح بعد'
        : defaultMessage(kind);
    return ApiException(
      kind: kind,
      message: serverMessage?.trim().isNotEmpty == true
          ? serverMessage!.trim()
          : fallback,
      statusCode: statusCode,
    );
  }

  @override
  String toString() => 'ApiException(${kind.name}, $statusCode): $message';
}
