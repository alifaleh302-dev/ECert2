import '../core/storage/auth_tokens.dart';
import '../core/utils/json_utils.dart';
import 'portal_models.dart';

class OtpChallenge {
  const OtpChallenge({
    required this.token,
    this.maskedDestination,
    this.channel,
    this.purpose,
    this.expiresInSeconds,
  });

  final String token;
  final String? maskedDestination;
  final String? channel;
  final String? purpose;
  final int? expiresInSeconds;

  String get channelLabel {
    switch (channel) {
      case 'Email':
        return 'البريد الإلكتروني';
      case 'WhatsApp':
        return 'واتساب';
      default:
        return 'الهاتف أو البريد';
    }
  }

  factory OtpChallenge.fromJson(Map<String, dynamic> json) {
    return OtpChallenge(
      token: asStringOr(json['token'], ''),
      maskedDestination: asString(json['maskedDestination']),
      channel: asString(json['channel']),
      purpose: asString(json['purpose']),
      expiresInSeconds: asIntOrNull(json['expiresInSeconds']),
    );
  }
}

class AuthLoginResult {
  const AuthLoginResult({
    this.tokens,
    this.profile,
    this.requiresPasswordSetup = false,
    this.passwordSetupToken,
  });

  final AuthTokens? tokens;
  final PortalProfile? profile;
  final bool requiresPasswordSetup;
  final String? passwordSetupToken;

  bool get isAuthenticated => tokens != null;

  static AuthLoginResult fromJson(Map<String, dynamic> json) {
    final accessToken =
        asString(json['accessToken']) ?? asString(json['token']);
    final refreshToken = asString(json['refreshToken']);
    AuthTokens? tokens;
    if (accessToken != null && refreshToken != null) {
      tokens = AuthTokens(
        accessToken: accessToken,
        refreshToken: refreshToken,
        accessTokenExpiresAt:
            asDate(json['accessTokenExpiresAt']) ??
            asDate(json['accessExpiresAt']),
        refreshTokenExpiresAt: asDate(json['refreshTokenExpiresAt']),
      );
    }

    final profileJson = asMapOrNull(json['profile']);
    return AuthLoginResult(
      tokens: tokens,
      profile: profileJson == null
          ? null
          : PortalProfile.fromJson(profileJson),
      requiresPasswordSetup: asBool(json['requiresPasswordSetup']),
      passwordSetupToken: asString(json['passwordSetupToken']),
    );
  }
}
