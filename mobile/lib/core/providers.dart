import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../data/auth_repository.dart';
import '../data/home_repository.dart';
import '../data/portal_repository.dart';
import 'api/api_client.dart';
import 'storage/local_cache.dart';
import 'storage/token_store.dart';

final tokenStoreProvider = Provider<TokenStore>((ref) => SecureTokenStore());

final localCacheProvider = Provider<LocalCache>((ref) => PrefsCache());

final apiClientProvider = Provider<ApiClient>((ref) {
  return ApiClient(tokenStore: ref.watch(tokenStoreProvider));
});

final authRepositoryProvider = Provider<AuthRepository>((ref) {
  return HttpAuthRepository(ref.watch(apiClientProvider));
});

final homeRepositoryProvider = Provider<HomeRepository>((ref) {
  return HttpHomeRepository(ref.watch(apiClientProvider));
});

final portalRepositoryProvider = Provider<PortalRepository>((ref) {
  return HttpPortalRepository(ref.watch(apiClientProvider));
});
