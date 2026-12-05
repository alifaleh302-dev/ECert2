import 'dart:ui';

/// Defensive JSON helpers: the API may omit optional fields, send numbers as
/// strings, or wrap lists in objects. Screens must never crash on that.
Map<String, dynamic> asMap(Object? value) {
  if (value is Map<String, dynamic>) return value;
  if (value is Map) {
    return value.map((key, item) => MapEntry(key.toString(), item));
  }
  return <String, dynamic>{};
}

Map<String, dynamic>? asMapOrNull(Object? value) {
  if (value is Map) return asMap(value);
  return null;
}

List<dynamic> asList(Object? value) =>
    value is List ? value : const <dynamic>[];

String? asString(Object? value) {
  if (value is String) {
    final trimmed = value.trim();
    return trimmed.isEmpty ? null : trimmed;
  }
  if (value is num || value is bool) return value.toString();
  return null;
}

String asStringOr(Object? value, String fallback) =>
    asString(value) ?? fallback;

int? asIntOrNull(Object? value) {
  if (value is int) return value;
  if (value is num) return value.toInt();
  if (value is String) return int.tryParse(value.trim());
  return null;
}

int asInt(Object? value, [int fallback = 0]) => asIntOrNull(value) ?? fallback;

double? asDoubleOrNull(Object? value) {
  if (value is num) return value.toDouble();
  if (value is String) return double.tryParse(value.trim());
  return null;
}

double asDouble(Object? value, [double fallback = 0]) =>
    asDoubleOrNull(value) ?? fallback;

bool asBool(Object? value, [bool fallback = false]) {
  if (value is bool) return value;
  if (value is num) return value != 0;
  if (value is String) {
    final normalized = value.trim().toLowerCase();
    if (normalized == 'true' || normalized == '1' || normalized == 'yes') {
      return true;
    }
    if (normalized == 'false' || normalized == '0' || normalized == 'no') {
      return false;
    }
  }
  return fallback;
}

DateTime? asDate(Object? value) {
  final raw = asString(value);
  if (raw == null) return null;
  return DateTime.tryParse(raw)?.toLocal();
}

/// Parses `#RRGGBB` or `#AARRGGBB` theme colors; returns null for anything else
/// so the caller can fall back to the bundled palette.
Color? asColor(Object? value) {
  final raw = asString(value);
  if (raw == null) return null;
  var hex = raw.replaceFirst('#', '');
  if (hex.length == 3) {
    hex = hex.split('').map((c) => '$c$c').join();
  }
  if (hex.length == 6) hex = 'FF$hex';
  if (hex.length != 8) return null;
  final parsed = int.tryParse(hex, radix: 16);
  return parsed == null ? null : Color(parsed);
}
