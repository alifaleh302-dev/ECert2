import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/utils/formatters.dart';
import '../../core/widgets/async_state_view.dart';
import '../../core/widgets/section_header.dart';
import '../../models/portal_models.dart';
import 'portal_controllers.dart';
import 'widgets/portal_widgets.dart';

class PortalDashboardScreen extends ConsumerWidget {
  const PortalDashboardScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final dashboard = ref.watch(portalDashboardProvider);

    return Scaffold(
      appBar: AppBar(
        title: const Text('بوابة الطالب'),
        actions: [
          IconButton(
            tooltip: 'الإشعارات',
            icon: const Icon(Icons.notifications_none_rounded),
            onPressed: () => context.push('/portal/notifications'),
          ),
          IconButton(
            tooltip: 'الملف الشخصي',
            icon: const Icon(Icons.person_outline_rounded),
            onPressed: () => context.push('/portal/profile'),
          ),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: () =>
            ref.read(portalDashboardProvider.notifier).refresh(),
        child: AsyncStateView<PortalDashboard>(
          value: dashboard,
          onRetry: () => ref.read(portalDashboardProvider.notifier).refresh(),
          builder: (data) => _DashboardContent(data: data),
        ),
      ),
    );
  }
}

class _DashboardContent extends StatelessWidget {
  const _DashboardContent({required this.data});

  final PortalDashboard data;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final profile = data.profile;

    return ListView(
      physics: const AlwaysScrollableScrollPhysics(),
      padding: const EdgeInsets.only(bottom: 28),
      children: [
        Container(
          margin: const EdgeInsets.all(16),
          padding: const EdgeInsets.all(18),
          decoration: BoxDecoration(
            borderRadius: BorderRadius.circular(20),
            gradient: LinearGradient(
              begin: Alignment.topRight,
              end: Alignment.bottomLeft,
              colors: [
                theme.colorScheme.primary,
                theme.colorScheme.primary.withValues(alpha: 0.75),
              ],
            ),
          ),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                'أهلاً، ${profile.displayName}',
                style: theme.textTheme.titleLarge?.copyWith(
                  color: Colors.white,
                  fontWeight: FontWeight.w800,
                ),
              ),
              const SizedBox(height: 4),
              Text(
                profile.studentNumber.isEmpty
                    ? 'بوابة الطالب'
                    : 'الرقم الجامعي: ${profile.studentNumber}',
                style: theme.textTheme.bodySmall?.copyWith(
                  color: Colors.white.withValues(alpha: 0.9),
                ),
              ),
            ],
          ),
        ),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: LayoutBuilder(
            builder: (context, constraints) {
              const gap = 10.0;
              final width = (constraints.maxWidth - gap) / 2;
              final stats = data.stats;
              return Wrap(
                spacing: gap,
                runSpacing: gap,
                children: [
                  SizedBox(
                    width: width,
                    child: PortalStatTile(
                      label: 'دورات نشطة',
                      value: Formatters.number(stats.activeCourses),
                      icon: Icons.menu_book_outlined,
                    ),
                  ),
                  SizedBox(
                    width: width,
                    child: PortalStatTile(
                      label: 'دورات مكتملة',
                      value: Formatters.number(stats.completedCourses),
                      icon: Icons.task_alt_rounded,
                      accent: const Color(0xFF15803D),
                    ),
                  ),
                  SizedBox(
                    width: width,
                    child: PortalStatTile(
                      label: 'شهادات',
                      value: Formatters.number(stats.certificates),
                      icon: Icons.workspace_premium_outlined,
                      accent: theme.colorScheme.secondary,
                    ),
                  ),
                  SizedBox(
                    width: width,
                    child: PortalStatTile(
                      label: 'مستحق',
                      value: Formatters.money(stats.outstanding),
                      icon: Icons.account_balance_wallet_outlined,
                      accent: const Color(0xFFB91C1C),
                    ),
                  ),
                ],
              );
            },
          ),
        ),
        if (data.nextSession != null) ...[
          const SectionHeader(title: 'جلستك القادمة'),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Card(
              child: Padding(
                padding: const EdgeInsets.all(14),
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    Text(
                      data.nextSession!.courseName,
                      style: theme.textTheme.titleSmall?.copyWith(
                        fontWeight: FontWeight.w800,
                      ),
                    ),
                    const SizedBox(height: 6),
                    Wrap(
                      spacing: 12,
                      runSpacing: 6,
                      children: [
                        _Meta(
                          icon: Icons.event_outlined,
                          label: Formatters.date(data.nextSession!.startDate),
                        ),
                        if (data.nextSession!.batchCode != null)
                          _Meta(
                            icon: Icons.confirmation_number_outlined,
                            label: data.nextSession!.batchCode!,
                          ),
                        if (data.nextSession!.deliveryLabel != null)
                          _Meta(
                            icon: Icons.local_shipping_outlined,
                            label: data.nextSession!.deliveryLabel!,
                          ),
                      ],
                    ),
                  ],
                ),
              ),
            ),
          ),
        ],
        SectionHeader(
          title: 'دوراتي',
          actionLabel: 'عرض الكل',
          onAction: () => context.push('/portal/courses'),
        ),
        if (data.courses.isEmpty)
          const Padding(
            padding: EdgeInsets.symmetric(horizontal: 16),
            child: _Note(message: 'لم تلتحق بأي دورة حتى الآن.'),
          )
        else
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Column(
              children: [
                for (var i = 0; i < data.courses.length && i < 3; i++) ...[
                  if (i > 0) const SizedBox(height: 10),
                  PortalCourseTile(course: data.courses[i]),
                ],
              ],
            ),
          ),
        SectionHeader(
          title: 'الإشعارات',
          actionLabel: data.unreadNotifications > 0
              ? '${data.unreadNotifications} جديد'
              : 'عرض الكل',
          onAction: () => context.push('/portal/notifications'),
        ),
        if (data.notifications.isEmpty)
          const Padding(
            padding: EdgeInsets.symmetric(horizontal: 16),
            child: _Note(message: 'لا توجد إشعارات جديدة.'),
          )
        else
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Column(
              children: [
                for (
                  var i = 0;
                  i < data.notifications.length && i < 3;
                  i++
                ) ...[
                  if (i > 0) const SizedBox(height: 10),
                  PortalNotificationTile(
                    notification: data.notifications[i],
                  ),
                ],
              ],
            ),
          ),
        if (data.recommendedCourses.isNotEmpty) ...[
          const SectionHeader(title: 'مقترح لك'),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Column(
              children: [
                for (final course in data.recommendedCourses) ...[
                  Card(
                    child: ListTile(
                      leading: Icon(
                        Icons.auto_awesome_outlined,
                        color: theme.colorScheme.secondary,
                      ),
                      title: Text(course.courseName),
                      subtitle: Text(
                        [
                          if (course.categoryName != null) course.categoryName!,
                          if (course.startDate != null)
                            Formatters.shortDate(course.startDate),
                          if (course.deliveryLabel != null)
                            course.deliveryLabel!,
                        ].join(' • '),
                      ),
                      trailing: Text(
                        Formatters.money(course.price),
                        style: theme.textTheme.labelMedium?.copyWith(
                          fontWeight: FontWeight.w800,
                        ),
                      ),
                    ),
                  ),
                  const SizedBox(height: 8),
                ],
              ],
            ),
          ),
        ],
        const SectionHeader(title: 'المزيد'),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: Wrap(
            spacing: 10,
            runSpacing: 10,
            children: [
              _Shortcut(
                icon: Icons.workspace_premium_outlined,
                label: 'شهاداتي',
                onTap: () => context.push('/portal/certificates'),
              ),
              _Shortcut(
                icon: Icons.payments_outlined,
                label: 'مدفوعاتي',
                onTap: () => context.push('/portal/payments'),
              ),
              _Shortcut(
                icon: Icons.person_outline_rounded,
                label: 'ملفي',
                onTap: () => context.push('/portal/profile'),
              ),
              _Shortcut(
                icon: Icons.verified_outlined,
                label: 'تحقق من شهادة',
                onTap: () => context.push('/verify'),
              ),
            ],
          ),
        ),
      ],
    );
  }
}

class _Shortcut extends StatelessWidget {
  const _Shortcut({
    required this.icon,
    required this.label,
    required this.onTap,
  });

  final IconData icon;
  final String label;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return SizedBox(
      width: 148,
      child: Card(
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 14),
            child: Column(
              children: [
                Icon(icon, color: theme.colorScheme.primary),
                const SizedBox(height: 6),
                Text(
                  label,
                  style: theme.textTheme.labelMedium?.copyWith(
                    fontWeight: FontWeight.w700,
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _Meta extends StatelessWidget {
  const _Meta({required this.icon, required this.label});

  final IconData icon;
  final String label;

  @override
  Widget build(BuildContext context) {
    return Row(
      mainAxisSize: MainAxisSize.min,
      children: [
        Icon(icon, size: 14, color: const Color(0xFF94A3B8)),
        const SizedBox(width: 4),
        Text(
          label,
          style: Theme.of(context).textTheme.labelSmall?.copyWith(
            color: const Color(0xFF475569),
          ),
        ),
      ],
    );
  }
}

class _Note extends StatelessWidget {
  const _Note({required this.message});

  final String message;

  @override
  Widget build(BuildContext context) {
    return Container(
      width: double.infinity,
      padding: const EdgeInsets.all(14),
      decoration: BoxDecoration(
        color: const Color(0xFFF1F5F9),
        borderRadius: BorderRadius.circular(14),
      ),
      child: Text(
        message,
        style: Theme.of(context).textTheme.bodySmall?.copyWith(
          color: const Color(0xFF475569),
        ),
      ),
    );
  }
}
