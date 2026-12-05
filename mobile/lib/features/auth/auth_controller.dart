import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_exception.dart';
import '../../core/providers.dart';
import '../../core/push/push_notification_service.dart';
import '../../core/storage/auth_tokens.dart';
import '../../models/auth_models.dart';
import '../../models/portal_models.dart';

enum AuthStatus { initializing, guest, authenticated }

class AuthState {
  const AuthState({required this.status, this.tokens, this.profile});

  const AuthState.initializing() : this(status: AuthStatus.initializing);

  const AuthState.guest() : this(status: AuthStatus.guest);

  const AuthState.authenticated(AuthTokens tokens, [PortalProfile? profile])
    : this(status: AuthStatus.authenticated, tokens: tokens, profile: profile);

  final AuthStatus status;
  final AuthTokens? tokens;
  final PortalProfile? profile;

  bool get isAuthenticated =>
      status == AuthStatus.authenticated && tokens != null;
  bool get isInitializing => status == AuthStatus.initializing;

  AuthState withProfile(PortalProfile profile) =>
      AuthState(status: status, tokens: tokens, profile: profile);
}

final authControllerProvider = NotifierProvider<AuthController, AuthState>(
  AuthController.new,
);

class AuthController extends Notifier<AuthState> {
  @override
  AuthState build() {
    final api = ref.watch(apiClientProvider);
    api.onSessionExpired = _handleSessionExpired;
    Future<void>.microtask(_restore);
    return const AuthState.initializing();
  }

  Future<void> _restore() async {
    final api = ref.read(apiClientProvider);
    await api.ensureLoaded();
    final tokens = api.tokens;
    if (tokens == null) {
      state = const AuthState.guest();
      return;
    }

    try {
      final profile = await ref.read(portalRepositoryProvider).me();
      state = AuthState.authenticated(tokens, profile);
    } on ApiException catch (error) {
      if (error.isUnauthorized) {
        await api.clearTokens();
        state = const AuthState.guest();
      } else {
        // Offline or server trouble: keep the session and let screens retry.
        state = AuthState.authenticated(tokens);
      }
    } catch (_) {
      state = AuthState.authenticated(tokens);
    }
    if (state.isAuthenticated) _syncPush();
  }

  void _handleSessionExpired() {
    if (state.status == AuthStatus.guest) return;
    unawaited(ref.read(pushNotificationServiceProvider).detach());
    state = const AuthState.guest();
  }

  Future<OtpChallenge> requestCode(String identifier) {
    return ref.read(authRepositoryProvider).requestCode(identifier);
  }

  Future<AuthLoginResult> verifyCode({
    required String token,
    required String code,
  }) async {
    final result = await ref
        .read(authRepositoryProvider)
        .verifyCode(token: token, code: code);
    _apply(result);
    return result;
  }

  Future<AuthLoginResult> signInWithPassword({
    required String identifier,
    required String password,
  }) async {
    final result = await ref
        .read(authRepositoryProvider)
        .loginWithPassword(identifier: identifier, password: password);
    _apply(result);
    return result;
  }

  Future<AuthLoginResult> completePasswordSetup({
    required String token,
    required String password,
    required String confirmPassword,
  }) async {
    final result = await ref
        .read(authRepositoryProvider)
        .completePasswordSetup(
          token: token,
          password: password,
          confirmPassword: confirmPassword,
        );
    _apply(result);
    return result;
  }

  Future<void> refreshProfile() async {
    if (!state.isAuthenticated) return;
    try {
      final profile = await ref.read(portalRepositoryProvider).me();
      state = state.withProfile(profile);
    } on ApiException catch (error) {
      if (error.isUnauthorized) {
        await _signOutLocally();
      }
    }
  }

  Future<void> signOut() async {
    await ref.read(pushNotificationServiceProvider).onSignedOut();
    await ref.read(authRepositoryProvider).logout();
    await ref.read(localCacheProvider).clear();
    state = const AuthState.guest();
  }

  Future<void> _signOutLocally() async {
    await ref.read(pushNotificationServiceProvider).detach();
    await ref.read(apiClientProvider).clearTokens();
    state = const AuthState.guest();
  }

  void _apply(AuthLoginResult result) {
    final tokens = result.tokens;
    if (tokens == null) return;
    state = AuthState.authenticated(tokens, result.profile);
    _syncPush();
  }

  void _syncPush() {
    unawaited(ref.read(pushNotificationServiceProvider).onAuthenticated());
  }
}
