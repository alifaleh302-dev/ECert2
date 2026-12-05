import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/providers.dart';
import '../../models/content_models.dart';

final verifyControllerProvider =
    AsyncNotifierProvider<VerifyController, CertificateVerification?>(
      VerifyController.new,
    );

class VerifyController extends AsyncNotifier<CertificateVerification?> {
  @override
  Future<CertificateVerification?> build() async => null;

  Future<void> verify(String publicId, {String? signature}) async {
    final id = publicId.trim();
    if (id.isEmpty) return;
    state = const AsyncValue.loading();
    state = await AsyncValue.guard(
      () => ref
          .read(homeRepositoryProvider)
          .verifyCertificate(id, signature: signature),
    );
  }

  void reset() => state = const AsyncValue.data(null);
}
