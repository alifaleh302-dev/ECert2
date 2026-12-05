import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../features/auth/auth_controller.dart';
import '../features/auth/login_screen.dart';
import '../features/courses/course_detail_screen.dart';
import '../features/courses/courses_screen.dart';
import '../features/enrollment/enrollment_screen.dart';
import '../features/home/home_screen.dart';
import '../features/portal/portal_certificates_screen.dart';
import '../features/portal/portal_courses_screen.dart';
import '../features/portal/portal_dashboard_screen.dart';
import '../features/portal/portal_notifications_screen.dart';
import '../features/portal/portal_payments_screen.dart';
import '../features/portal/portal_profile_screen.dart';
import '../features/settings/settings_screen.dart';
import '../features/verify/verify_screen.dart';
import '../widgets/app_shell.dart';

final routerProvider = Provider<GoRouter>((ref) {
  final refresh = ValueNotifier<AuthState>(ref.read(authControllerProvider));
  ref.listen<AuthState>(authControllerProvider, (_, next) {
    refresh.value = next;
  });

  final router = GoRouter(
    initialLocation: '/',
    refreshListenable: refresh,
    redirect: (context, state) {
      final auth = refresh.value;
      if (auth.isInitializing) return null;

      final location = state.matchedLocation;
      final isPortal = location == '/portal' || location.startsWith('/portal/');
      final isEnrollment =
          location.startsWith('/courses/') && location.endsWith('/apply');

      if ((isPortal || isEnrollment) && !auth.isAuthenticated) {
        final from = Uri.encodeComponent(state.uri.toString());
        return '/login?from=$from';
      }
      if (location == '/login' && auth.isAuthenticated) {
        final from = state.uri.queryParameters['from'];
        if (from != null &&
            from.startsWith('/') &&
            !from.startsWith('//') &&
            !from.startsWith('/login')) {
          return from;
        }
        return '/portal';
      }
      return null;
    },
    routes: [
      StatefulShellRoute.indexedStack(
        builder: (context, state, navigationShell) =>
            AppShell(navigationShell: navigationShell),
        branches: [
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: '/',
                builder: (context, state) => const HomeScreen(),
              ),
            ],
          ),
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: '/courses',
                builder: (context, state) => CoursesScreen(
                  initialCategoryId: int.tryParse(
                    state.uri.queryParameters['categoryId'] ?? '',
                  ),
                ),
                routes: [
                  GoRoute(
                    path: ':id',
                    builder: (context, state) => CourseDetailScreen(
                      courseId:
                          int.tryParse(state.pathParameters['id'] ?? '') ?? 0,
                    ),
                  ),
                ],
              ),
            ],
          ),
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: '/portal',
                builder: (context, state) => const PortalDashboardScreen(),
                routes: [
                  GoRoute(
                    path: 'courses',
                    builder: (context, state) => const PortalCoursesScreen(),
                  ),
                  GoRoute(
                    path: 'certificates',
                    builder: (context, state) =>
                        const PortalCertificatesScreen(),
                  ),
                  GoRoute(
                    path: 'payments',
                    builder: (context, state) => const PortalPaymentsScreen(),
                  ),
                  GoRoute(
                    path: 'notifications',
                    builder: (context, state) =>
                        const PortalNotificationsScreen(),
                  ),
                  GoRoute(
                    path: 'profile',
                    builder: (context, state) => const PortalProfileScreen(),
                  ),
                ],
              ),
            ],
          ),
          StatefulShellBranch(
            routes: [
              GoRoute(
                path: '/more',
                builder: (context, state) => const SettingsScreen(),
              ),
            ],
          ),
        ],
      ),
      GoRoute(
        path: '/courses/:id/apply',
        builder: (context, state) => EnrollmentScreen(
          courseId: int.tryParse(state.pathParameters['id'] ?? '') ?? 0,
        ),
      ),
      GoRoute(
        path: '/login',
        builder: (context, state) =>
            LoginScreen(from: state.uri.queryParameters['from']),
      ),
      GoRoute(
        path: '/verify',
        builder: (context, state) => VerifyScreen(
          initialPublicId: state.uri.queryParameters['publicId'],
          initialSignature: state.uri.queryParameters['sig'],
        ),
      ),
    ],
  );

  ref.onDispose(() {
    router.dispose();
    refresh.dispose();
  });

  return router;
});
