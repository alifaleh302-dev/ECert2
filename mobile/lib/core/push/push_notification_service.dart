import 'dart:async';

import 'package:firebase_core/firebase_core.dart';
import 'package:firebase_messaging/firebase_messaging.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../data/portal_repository.dart';
import '../config/app_config.dart';
import '../config/firebase_config.dart';
import '../providers.dart';

class PushMessage {
  const PushMessage({required this.title, required this.body, this.url});

  final String title;
  final String body;
  final String? url;
}

/// Initializes Firebase Messaging, keeps the server's device token in sync and exposes
/// foreground/opened events to the UI. It is a no-op until the Firebase build defines exist.
class PushNotificationService {
  PushNotificationService(this._portal);

  final PortalRepository _portal;
  final StreamController<PushMessage> _foreground =
      StreamController<PushMessage>.broadcast();
  final StreamController<String> _opened = StreamController<String>.broadcast();

  FirebaseMessaging? _messaging;
  StreamSubscription<RemoteMessage>? _foregroundSubscription;
  StreamSubscription<RemoteMessage>? _openedSubscription;
  StreamSubscription<String>? _tokenSubscription;
  Future<void>? _initializing;
  String? _lastToken;
  String? _initialUrl;

  Stream<PushMessage> get foregroundMessages => _foreground.stream;
  Stream<String> get openedUrls => _opened.stream;

  Future<void> initialize() => _initializing ??= _initialize();

  Future<void> _initialize() async {
    final options = FirebaseConfig.options;
    if (options == null) return;

    try {
      await Firebase.initializeApp(options: options);
      final messaging = FirebaseMessaging.instance;
      _messaging = messaging;

      _foregroundSubscription ??= FirebaseMessaging.onMessage.listen(
        _handleForeground,
      );
      _openedSubscription ??= FirebaseMessaging.onMessageOpenedApp.listen(
        _handleOpened,
      );

      final initial = await messaging.getInitialMessage();
      final initialUrl = initial == null ? null : _urlOf(initial);
      if (initialUrl != null) {
        if (_opened.hasListener) {
          _opened.add(initialUrl);
        } else {
          _initialUrl = initialUrl;
        }
      }
    } catch (error) {
      debugPrint('Firebase Messaging initialization failed: $error');
      _messaging = null;
    }
  }

  /// Requests permission and registers this installation after a successful sign-in.
  Future<void> onAuthenticated() async {
    await initialize();
    final messaging = _messaging;
    if (messaging == null) return;

    try {
      final settings = await messaging.requestPermission(
        alert: true,
        badge: true,
        sound: true,
      );
      if (settings.authorizationStatus == AuthorizationStatus.denied) return;

      _tokenSubscription ??= messaging.onRegistered.listen((installationId) {
        _lastToken = installationId;
        unawaited(_register(installationId));
      });
      await messaging.register();
    } catch (error) {
      debugPrint('Firebase Messaging token registration failed: $error');
    }
  }

  /// Removes the token from the server before the session is cleared.
  Future<void> onSignedOut() async {
    await _tokenSubscription?.cancel();
    _tokenSubscription = null;

    final token = _lastToken;
    _lastToken = null;
    if (token == null || token.isEmpty) return;

    try {
      await _portal.unregisterPushDevice(token);
    } catch (error) {
      debugPrint('Firebase token unregister failed: $error');
    }
  }

  /// Drops local listeners when the session ends without a server call.
  Future<void> detach() async {
    await _tokenSubscription?.cancel();
    _tokenSubscription = null;
    _lastToken = null;
  }

  String? takeInitialUrl() {
    final url = _initialUrl;
    _initialUrl = null;
    return url;
  }

  Future<void> _register(String token) async {
    try {
      await _portal.registerPushDevice(
        token: token,
        platform: _platform,
        deviceName: _deviceName,
        appVersion: AppConfig.appVersion,
      );
    } catch (error) {
      debugPrint('Firebase token registration failed: $error');
    }
  }

  void _handleForeground(RemoteMessage message) {
    final notification = message.notification;
    final title = notification?.title ?? 'ECert';
    final body = notification?.body ?? '';
    if (body.isEmpty) return;
    _foreground.add(
      PushMessage(title: title, body: body, url: _urlOf(message)),
    );
  }

  void _handleOpened(RemoteMessage message) {
    final url = _urlOf(message);
    if (url != null) _opened.add(url);
  }

  String? _urlOf(RemoteMessage message) {
    final url = message.data['url'];
    if (url is String && url.startsWith('/') && !url.startsWith('//')) {
      return url;
    }
    return '/portal/notifications';
  }

  String get _platform =>
      defaultTargetPlatform == TargetPlatform.iOS ? 'ios' : 'android';

  String? get _deviceName {
    final name = defaultTargetPlatform.name;
    return name.isEmpty ? null : name;
  }

  void dispose() {
    _tokenSubscription?.cancel();
    _foregroundSubscription?.cancel();
    _openedSubscription?.cancel();
    _foreground.close();
    _opened.close();
  }
}

final pushNotificationServiceProvider = Provider<PushNotificationService>((
  ref,
) {
  final service = PushNotificationService(ref.watch(portalRepositoryProvider));
  ref.onDispose(service.dispose);
  return service;
});
