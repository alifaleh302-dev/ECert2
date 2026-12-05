import 'package:shared_preferences/shared_preferences.dart';

/// Small read/write cache used for the last successful home payload so the
/// app can render something useful when the network is gone.
abstract class LocalCache {
  Future<String?> read(String key);
  Future<void> write(String key, String value);
  Future<void> remove(String key);
  Future<void> clear();
}

class CacheKeys {
  const CacheKeys._();

  static const String home = 'cache.home.v1';
}

class PrefsCache implements LocalCache {
  PrefsCache({SharedPreferencesAsync? prefs})
    : _prefs = prefs ?? SharedPreferencesAsync();

  final SharedPreferencesAsync _prefs;

  @override
  Future<String?> read(String key) async {
    try {
      return await _prefs.getString(key);
    } catch (_) {
      return null;
    }
  }

  @override
  Future<void> write(String key, String value) async {
    try {
      await _prefs.setString(key, value);
    } catch (_) {
      // Caching is best-effort; never break the screen because of it.
    }
  }

  @override
  Future<void> remove(String key) async {
    try {
      await _prefs.remove(key);
    } catch (_) {}
  }

  @override
  Future<void> clear() async {
    try {
      await _prefs.clear();
    } catch (_) {}
  }
}

class MemoryCache implements LocalCache {
  MemoryCache([Map<String, String>? seed]) : _values = {...?seed};

  final Map<String, String> _values;

  @override
  Future<String?> read(String key) async => _values[key];

  @override
  Future<void> write(String key, String value) async => _values[key] = value;

  @override
  Future<void> remove(String key) async => _values.remove(key);

  @override
  Future<void> clear() async => _values.clear();
}
