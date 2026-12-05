import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/providers.dart';
import '../../models/portal_models.dart';

/// Read-only portal data with pull-to-refresh. Each screen owns an
/// AsyncNotifier so a 401 anywhere closes the guarded routes.
abstract class PortalListController<T> extends AsyncNotifier<List<T>> {
  Future<List<T>> fetch();

  @override
  Future<List<T>> build() => fetch();

  Future<void> refresh() async {
    state = await AsyncValue.guard(fetch);
  }
}

final portalDashboardProvider =
    AsyncNotifierProvider<PortalDashboardController, PortalDashboard>(
      PortalDashboardController.new,
    );

final portalCoursesProvider =
    AsyncNotifierProvider<PortalCoursesController, List<PortalCourseCard>>(
      PortalCoursesController.new,
    );

final portalCertificatesProvider =
    AsyncNotifierProvider<
      PortalCertificatesController,
      List<PortalCertificateRow>
    >(PortalCertificatesController.new);

final portalPaymentsProvider =
    AsyncNotifierProvider<PortalPaymentsController, List<PortalPaymentRow>>(
      PortalPaymentsController.new,
    );

final portalNotificationsProvider =
    AsyncNotifierProvider<
      PortalNotificationsController,
      PortalNotificationsPage
    >(PortalNotificationsController.new);

final portalProfileProvider =
    AsyncNotifierProvider<PortalProfileController, PortalProfile>(
      PortalProfileController.new,
    );

class PortalDashboardController extends AsyncNotifier<PortalDashboard> {
  @override
  Future<PortalDashboard> build() =>
      ref.read(portalRepositoryProvider).dashboard();

  Future<void> refresh() async {
    state = await AsyncValue.guard(
      () => ref.read(portalRepositoryProvider).dashboard(),
    );
  }
}

class PortalCoursesController extends PortalListController<PortalCourseCard> {
  @override
  Future<List<PortalCourseCard>> fetch() =>
      ref.read(portalRepositoryProvider).courses();
}

class PortalCertificatesController
    extends PortalListController<PortalCertificateRow> {
  @override
  Future<List<PortalCertificateRow>> fetch() =>
      ref.read(portalRepositoryProvider).certificates();
}

class PortalPaymentsController extends PortalListController<PortalPaymentRow> {
  @override
  Future<List<PortalPaymentRow>> fetch() =>
      ref.read(portalRepositoryProvider).payments();
}

class PortalNotificationsController
    extends AsyncNotifier<PortalNotificationsPage> {
  @override
  Future<PortalNotificationsPage> build() =>
      ref.read(portalRepositoryProvider).notifications();

  Future<void> refresh() async {
    state = await AsyncValue.guard(
      () => ref.read(portalRepositoryProvider).notifications(),
    );
  }
}

class PortalProfileController extends AsyncNotifier<PortalProfile> {
  @override
  Future<PortalProfile> build() => ref.read(portalRepositoryProvider).me();

  Future<void> refresh() async {
    state = await AsyncValue.guard(
      () => ref.read(portalRepositoryProvider).me(),
    );
  }
}
