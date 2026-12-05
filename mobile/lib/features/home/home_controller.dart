import 'dart:convert';

import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/api/api_exception.dart';
import '../../core/providers.dart';
import '../../core/storage/local_cache.dart';
import '../../core/theme/app_palette_controller.dart';
import '../../core/utils/json_utils.dart';
import '../../models/home_data.dart';

class HomeState {
  const HomeState({required this.data, this.offline = false, this.cachedAt});

  final HomeData data;
  final bool offline;
  final DateTime? cachedAt;
}

final homeControllerProvider = AsyncNotifierProvider<HomeController, HomeState>(
  HomeController.new,
);

class HomeController extends AsyncNotifier<HomeState> {
  @override
  Future<HomeState> build() => _load();

  Future<HomeState> _load() async {
    final cache = ref.read(localCacheProvider);
    try {
      final snapshot = await ref.read(homeRepositoryProvider).fetchHome();
      await _writeCache(cache, snapshot);
      _applyTheme(snapshot);
      return HomeState(data: snapshot.data);
    } on ApiException catch (error) {
      if (error.isNetwork) {
        final cached = await _readCache(cache);
        if (cached != null) return cached;
      }
      rethrow;
    }
  }

  void _applyTheme(HomeSnapshot snapshot) {
    ref.read(appPaletteProvider.notifier).apply(snapshot.data.theme);
  }

  Future<void> _writeCache(LocalCache cache, HomeSnapshot snapshot) async {
    try {
      await cache.write(
        CacheKeys.home,
        jsonEncode(<String, dynamic>{
          'savedAt': DateTime.now().toIso8601String(),
          'data': snapshot.raw,
        }),
      );
    } catch (_) {
      // Best effort only.
    }
  }

  Future<HomeState?> _readCache(LocalCache cache) async {
    final raw = await cache.read(CacheKeys.home);
    if (raw == null || raw.isEmpty) return null;
    try {
      final decoded = jsonDecode(raw);
      if (decoded is! Map) return null;
      final map = asMap(decoded);
      final data = asMap(map['data']);
      if (data.isEmpty) return null;
      final snapshot = HomeSnapshot(data: HomeData.fromJson(data), raw: data);
      _applyTheme(snapshot);
      return HomeState(
        data: snapshot.data,
        offline: true,
        cachedAt: asDate(map['savedAt']),
      );
    } catch (_) {
      return null;
    }
  }

  Future<void> refresh() async {
    state = await AsyncValue.guard(_load);
  }

  Future<void> retry() async {
    state = const AsyncValue.loading();
    state = await AsyncValue.guard(_load);
  }
}
