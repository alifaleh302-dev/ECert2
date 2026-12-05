import '../core/api/api_client.dart';
import '../models/auth_models.dart';

abstract class AuthRepository {
  Future<OtpChallenge> requestCode(
    String identifier, {
    String purpose = 'Login',
  });

  Future<AuthLoginResult> verifyCode({
    required String token,
    required String code,
  });

  Future<AuthLoginResult> loginWithPassword({
    required String identifier,
    required String password,
  });

  Future<AuthLoginResult> completePasswordSetup({
    required String token,
    required String password,
    required String confirmPassword,
  });

  Future<void> logout();
}

class HttpAuthRepository implements AuthRepository {
  HttpAuthRepository(this._api);

  final ApiClient _api;

  @override
  Future<OtpChallenge> requestCode(
    String identifier, {
    String purpose = 'Login',
  }) async {
    final payload = await _api.postObject(
      '/api/portal/auth/request-code',
      body: <String, dynamic>{
        'identifier': identifier.trim(),
        'purpose': purpose,
      },
    );
    return OtpChallenge.fromJson(payload);
  }

  @override
  Future<AuthLoginResult> verifyCode({
    required String token,
    required String code,
  }) async {
    return _persist(
      await _api.postObject(
        '/api/portal/auth/verify-code',
        body: <String, dynamic>{'token': token, 'code': code.trim()},
      ),
    );
  }

  @override
  Future<AuthLoginResult> loginWithPassword({
    required String identifier,
    required String password,
  }) async {
    return _persist(
      await _api.postObject(
        '/api/portal/auth/login',
        body: <String, dynamic>{
          'identifier': identifier.trim(),
          'password': password,
        },
      ),
    );
  }

  @override
  Future<AuthLoginResult> completePasswordSetup({
    required String token,
    required String password,
    required String confirmPassword,
  }) async {
    return _persist(
      await _api.postObject(
        '/api/portal/auth/set-password',
        body: <String, dynamic>{
          'passwordSetupToken': token,
          'newPassword': password,
          'confirmPassword': confirmPassword,
        },
      ),
    );
  }

  @override
  Future<void> logout() async {
    final tokens = await _api.loadTokens();
    try {
      // Keep the stored refresh token as-is: refreshing first would rotate it and
      // leave the new token alive on the server after the local session is cleared.
      await _api.postEmpty(
        '/api/portal/auth/logout',
        body: tokens == null
            ? const <String, dynamic>{}
            : <String, dynamic>{'refreshToken': tokens.refreshToken},
      );
    } catch (_) {
      // The local session is cleared regardless of the server response.
    } finally {
      await _api.clearTokens();
    }
  }

  Future<AuthLoginResult> _persist(Map<String, dynamic> payload) async {
    final result = AuthLoginResult.fromJson(payload);
    final tokens = result.tokens;
    if (tokens != null) {
      await _api.saveTokens(tokens);
    }
    return result;
  }
}
