import 'dart:async';

import 'package:dio/dio.dart';

import '../config/app_config.dart';
import '../storage/auth_tokens.dart';
import '../storage/token_store.dart';
import '../utils/json_utils.dart';
import 'api_exception.dart';

typedef SessionExpiredCallback = void Function();

/// Single HTTP gateway for the ECert JSON API.
///
/// * unwraps `{ success, message, data }` envelopes,
/// * attaches `Authorization: Bearer` when a token is available,
/// * rotates the refresh token on the first 401 and retries once,
/// * maps every failure to [ApiException] with an Arabic message.
class ApiClient {
  ApiClient({
    required this.tokenStore,
    Dio? dio,
    String? baseUrl,
    this.onSessionExpired,
  }) : baseUrl = _normalizeBaseUrl(baseUrl ?? AppConfig.apiBaseUrl),
       dio = dio ?? Dio() {
    this.dio.options
      ..baseUrl = this.baseUrl
      ..connectTimeout = AppConfig.requestTimeout
      ..sendTimeout = AppConfig.requestTimeout
      ..receiveTimeout = AppConfig.requestTimeout
      ..responseType = ResponseType.json
      ..headers.addAll(const {
        'Accept': 'application/json',
        'Accept-Language': 'ar',
      });
  }

  final TokenStore tokenStore;
  final Dio dio;
  final String baseUrl;
  SessionExpiredCallback? onSessionExpired;

  AuthTokens? _tokens;
  bool _loaded = false;
  Future<bool>? _refreshInFlight;

  AuthTokens? get tokens => _tokens;

  static String _normalizeBaseUrl(String value) {
    final trimmed = value.trim();
    if (trimmed.isEmpty) return AppConfig.apiBaseUrl;
    return trimmed.endsWith('/')
        ? trimmed.substring(0, trimmed.length - 1)
        : trimmed;
  }

  String? resolveMediaUrl(String? path) {
    final raw = asString(path);
    if (raw == null) return null;
    if (raw.startsWith('http://') || raw.startsWith('https://')) return raw;
    if (raw.startsWith('//')) return 'https:$raw';
    return raw.startsWith('/') ? '$baseUrl$raw' : '$baseUrl/$raw';
  }

  Future<void> ensureLoaded() async {
    if (_loaded) return;
    _tokens = await tokenStore.read();
    _loaded = true;
  }

  Future<AuthTokens?> loadTokens() async {
    await ensureLoaded();
    return _tokens;
  }

  Future<void> saveTokens(AuthTokens tokens) async {
    _tokens = tokens;
    _loaded = true;
    await tokenStore.write(tokens);
  }

  Future<void> clearTokens() async {
    _tokens = null;
    _loaded = true;
    await tokenStore.clear();
  }

  Future<Map<String, dynamic>> getObject(
    String path, {
    Map<String, dynamic>? query,
    bool auth = true,
  }) async {
    final payload = await getPayload(path, query: query, auth: auth);
    return _requireObject(payload);
  }

  Future<Object?> getPayload(
    String path, {
    Map<String, dynamic>? query,
    bool auth = true,
  }) async {
    final response = await _send('GET', path, query: query, auth: auth);
    return _unwrap(response.data);
  }

  Future<List<dynamic>> getList(
    String path, {
    Map<String, dynamic>? query,
    bool auth = true,
  }) async {
    final payload = await getPayload(path, query: query, auth: auth);
    if (payload is List) return payload;
    return asList(asMap(payload)['items']);
  }

  Future<Map<String, dynamic>> postObject(
    String path, {
    Object? body,
    bool auth = false,
  }) async {
    final response = await _send('POST', path, body: body, auth: auth);
    return _requireObject(_unwrap(response.data));
  }

  Future<void> postEmpty(String path, {Object? body, bool auth = false}) async {
    await _send('POST', path, body: body, auth: auth);
  }

  Future<void> deleteEmpty(
    String path, {
    Object? body,
    bool auth = false,
  }) async {
    await _send('DELETE', path, body: body, auth: auth);
  }

  Map<String, dynamic> _requireObject(Object? payload) {
    if (payload == null) return <String, dynamic>{};
    if (payload is Map) return asMap(payload);
    throw const ApiException(
      kind: ApiErrorKind.invalidResponse,
      message: 'وصل رد غير متوقع من الخادم.',
    );
  }

  Future<Response<dynamic>> _send(
    String method,
    String path, {
    Map<String, dynamic>? query,
    Object? body,
    required bool auth,
  }) async {
    await ensureLoaded();

    if (auth && _tokens?.isAccessTokenExpiringSoon == true) {
      try {
        await _refreshTokens();
      } on ApiException {
        // A transport failure while rotating must not kill a still-valid token.
      }
    }

    var response = await _execute(
      method,
      path,
      query: query,
      body: body,
      auth: auth,
    );

    if (response.statusCode == 401 && auth) {
      final refreshed = await _refreshTokens();
      if (refreshed) {
        response = await _execute(
          method,
          path,
          query: query,
          body: body,
          auth: auth,
        );
        if (response.statusCode == 401) {
          await _expireSession();
        }
      }
    }

    final status = response.statusCode ?? 0;
    if (status >= 400) {
      throw ApiException.fromResponse(status, response.data);
    }
    return response;
  }

  Future<Response<dynamic>> _execute(
    String method,
    String path, {
    Map<String, dynamic>? query,
    Object? body,
    required bool auth,
  }) async {
    final headers = <String, dynamic>{
      'Accept': 'application/json',
      'Accept-Language': 'ar',
    };
    final accessToken = _tokens?.accessToken;
    if (auth && accessToken != null && accessToken.isNotEmpty) {
      headers['Authorization'] = 'Bearer $accessToken';
    }

    try {
      return await dio.request<dynamic>(
        path,
        data: body,
        queryParameters: query,
        options: Options(
          method: method,
          headers: headers,
          contentType: body == null ? null : Headers.jsonContentType,
          validateStatus: (status) => status != null,
        ),
      );
    } on DioException catch (error) {
      throw _mapDioError(error);
    }
  }

  ApiException _mapDioError(DioException error) {
    switch (error.type) {
      case DioExceptionType.connectionTimeout:
      case DioExceptionType.sendTimeout:
      case DioExceptionType.receiveTimeout:
      case DioExceptionType.transformTimeout:
        return ApiException(
          kind: ApiErrorKind.timeout,
          message: ApiException.defaultMessage(ApiErrorKind.timeout),
        );
      case DioExceptionType.badResponse:
        final status = error.response?.statusCode;
        if (status != null) {
          return ApiException.fromResponse(status, error.response?.data);
        }
        return ApiException(
          kind: ApiErrorKind.server,
          message: ApiException.defaultMessage(ApiErrorKind.server),
        );
      case DioExceptionType.connectionError:
      case DioExceptionType.unknown:
        return ApiException(
          kind: ApiErrorKind.network,
          message: ApiException.defaultMessage(ApiErrorKind.network),
        );
      case DioExceptionType.cancel:
        return const ApiException(
          kind: ApiErrorKind.unknown,
          message: 'أُلغي الطلب.',
        );
      case DioExceptionType.badCertificate:
        return const ApiException(
          kind: ApiErrorKind.network,
          message: 'شهادة الخادم غير موثوقة. تحقق من إعدادات الاتصال.',
        );
    }
  }

  Object? _unwrap(Object? raw) {
    if (raw is Map) {
      final map = asMap(raw);
      if (map.containsKey('success')) {
        final success = map['success'] == true;
        final message = asString(map['message']);
        if (!success) {
          throw ApiException(
            kind: ApiErrorKind.business,
            message:
                message ?? ApiException.defaultMessage(ApiErrorKind.business),
          );
        }
        return map['data'];
      }
      return map;
    }
    return raw;
  }

  Future<bool> _refreshTokens() {
    return _refreshInFlight ??= _doRefresh().whenComplete(() {
      _refreshInFlight = null;
    });
  }

  Future<bool> _doRefresh() async {
    final current = _tokens;
    final refreshToken = current?.refreshToken;
    if (refreshToken == null || refreshToken.isEmpty) {
      await _expireSession();
      return false;
    }

    final Response<dynamic> response;
    try {
      response = await dio.request<dynamic>(
        '/api/portal/auth/refresh',
        data: <String, dynamic>{'refreshToken': refreshToken},
        options: Options(
          method: 'POST',
          headers: const {
            'Accept': 'application/json',
            'Accept-Language': 'ar',
          },
          contentType: Headers.jsonContentType,
          validateStatus: (status) => status != null,
        ),
      );
    } on DioException catch (error) {
      // Transport failure: keep tokens so the user can retry when online.
      throw _mapDioError(error);
    }

    final status = response.statusCode ?? 0;
    if (status == 401 || status == 403) {
      await _expireSession();
      return false;
    }
    if (status >= 400) {
      throw ApiException.fromResponse(status, response.data);
    }

    final payload = _unwrap(response.data);
    final map = asMap(payload);
    final accessToken = asString(map['accessToken']) ?? asString(map['token']);
    final rotatedRefresh =
        asString(map['refreshToken']) ?? current!.refreshToken;

    if (accessToken == null || accessToken.isEmpty) {
      await _expireSession();
      return false;
    }

    await saveTokens(
      AuthTokens(
        accessToken: accessToken,
        refreshToken: rotatedRefresh,
        accessTokenExpiresAt:
            asDate(map['accessTokenExpiresAt']) ??
            asDate(map['accessExpiresAt']),
        refreshTokenExpiresAt: asDate(map['refreshTokenExpiresAt']),
      ),
    );
    return true;
  }

  Future<void> _expireSession() async {
    await clearTokens();
    onSessionExpired?.call();
  }
}
