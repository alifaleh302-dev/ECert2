import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/widgets/app_error_views.dart';
import '../../core/widgets/async_state_view.dart';
import '../../models/portal_models.dart';
import 'portal_controllers.dart';
import 'widgets/portal_widgets.dart';

class PortalNotificationsScreen extends ConsumerWidget {
  const PortalNotificationsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final notifications = ref.watch(portalNotificationsProvider);

    return Scaffold(
      appBar: AppBar(title: const Text('إشعاراتي')),
      body: RefreshIndicator(
        onRefresh: () =>
            ref.read(portalNotificationsProvider.notifier).refresh(),
        child: AsyncStateView<PortalNotificationsPage>(
          value: notifications,
          onRetry: () =>
              ref.read(portalNotificationsProvider.notifier).refresh(),
          isEmpty: (page) => page.notifications.isEmpty,
          emptyBuilder: (context) => ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.only(top: 60),
            children: const [
              EmptyView(
                title: 'لا توجد إشعارات',
                message: 'ستظهر هنا إشعاراتك الشخصية وتنبيهات الدفع والدورات.',
                icon: Icons.notifications_none_rounded,
              ),
            ],
          ),
          builder: (page) => ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.fromLTRB(16, 16, 16, 24),
            children: [
              if (page.unreadCount > 0)
                Padding(
                  padding: const EdgeInsets.only(bottom: 10),
                  child: Text(
                    'لديك ${page.unreadCount} إشعار غير مقروء',
                    style: Theme.of(context).textTheme.labelMedium?.copyWith(
                      color: Theme.of(context).colorScheme.primary,
                      fontWeight: FontWeight.w700,
                    ),
                  ),
                ),
              for (var i = 0; i < page.notifications.length; i++) ...[
                if (i > 0) const SizedBox(height: 10),
                PortalNotificationTile(
                  notification: page.notifications[i],
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }
}
