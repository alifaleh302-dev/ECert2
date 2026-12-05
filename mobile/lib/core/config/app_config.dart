/// Compile-time configuration. Override the API origin at build time:
/// `flutter run --dart-define=API_BASE_URL=http://10.0.2.2:5000`
class AppConfig {
  const AppConfig._();

  static const String appName = 'ECert';
  static const String appVersion = '1.0.0';

  static const String apiBaseUrl = String.fromEnvironment(
    'API_BASE_URL',
    defaultValue: 'http://10.0.2.2:5000',
  );

  static const Duration requestTimeout = Duration(seconds: 20);
  static const int pageSize = 20;

  /// Android emulators reach the host machine through 10.0.2.2, iOS simulators
  /// and desktop builds use localhost.
  static String get resolvedBaseUrl {
    final value = apiBaseUrl.trim();
    return value.endsWith('/') ? value.substring(0, value.length - 1) : value;
  }
}
