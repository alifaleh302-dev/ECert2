import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'app_palette.dart';

final appPaletteProvider =
    NotifierProvider<AppPaletteController, AppThemeColors>(
      AppPaletteController.new,
    );

/// Holds the live theme colors. Starts from the bundled fallback and is
/// updated whenever `/api/v1/public/home` returns a `theme` block.
class AppPaletteController extends Notifier<AppThemeColors> {
  @override
  AppThemeColors build() => AppThemeColors.fallback;

  void apply(AppThemeColors colors) {
    if (state.primary == colors.primary &&
        state.secondary == colors.secondary &&
        state.button == colors.button &&
        state.navbar == colors.navbar &&
        state.footer == colors.footer) {
      return;
    }
    state = colors;
  }

  void reset() => state = AppThemeColors.fallback;
}
