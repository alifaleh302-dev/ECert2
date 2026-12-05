import '../config/app_config.dart';

/// Turns a relative media path from the API into an absolute URL.
String? resolveMediaUrl(String? path) {
  if (path == null) return null;
  final raw = path.trim();
  if (raw.isEmpty) return null;
  if (raw.startsWith('http://') || raw.startsWith('https://')) return raw;
  if (raw.startsWith('//')) return 'https:$raw';
  return raw.startsWith('/')
      ? '${AppConfig.resolvedBaseUrl}$raw'
      : '${AppConfig.resolvedBaseUrl}/$raw';
}
