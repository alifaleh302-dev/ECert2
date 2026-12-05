import 'package:material_ui/material_ui.dart';

import '../utils/json_utils.dart';

/// Colors served by `/api/v1/public/home` under `theme`, with safe fallbacks
/// matching the ECert web identity.
class AppThemeColors {
  const AppThemeColors({
    required this.primary,
    required this.secondary,
    required this.button,
    required this.navbar,
    required this.footer,
  });

  final Color primary;
  final Color secondary;
  final Color button;
  final Color navbar;
  final Color footer;

  static const AppThemeColors fallback = AppThemeColors(
    primary: Color(0xFF2563EB),
    secondary: Color(0xFFF59E0B),
    button: Color(0xFF2563EB),
    navbar: Color(0xFF0F172A),
    footer: Color(0xFF111827),
  );

  factory AppThemeColors.fromJson(Map<String, dynamic> json) {
    return AppThemeColors(
      primary: asColor(json['primaryColor']) ?? fallback.primary,
      secondary: asColor(json['secondaryColor']) ?? fallback.secondary,
      button: asColor(json['buttonColor']) ?? fallback.button,
      navbar: asColor(json['navbarColor']) ?? fallback.navbar,
      footer: asColor(json['footerColor']) ?? fallback.footer,
    );
  }

  bool get isDefault =>
      primary == fallback.primary &&
      secondary == fallback.secondary &&
      button == fallback.button &&
      navbar == fallback.navbar &&
      footer == fallback.footer;
}
