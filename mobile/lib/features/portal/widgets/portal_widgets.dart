import 'package:material_ui/material_ui.dart';

import '../../../core/utils/formatters.dart';
import '../../../core/utils/media_url.dart';
import '../../../core/widgets/remote_image.dart';
import '../../../models/portal_models.dart';

enum PortalTone { success, warning, danger, neutral }

PortalTone toneForStatus(String? status) {
  final value = (status ?? '').toLowerCase();
  if (value.contains('cancel') ||
      value.contains('reject') ||
      value.contains('withdraw') ||
      value.contains('suspend') ||
      value.contains('expire')) {
    return PortalTone.danger;
  }
  if (value.contains('paid') && !value.contains('unpaid')) {
    return PortalTone.success;
  }
  if (value.contains('accept') ||
      value.contains('complete') ||
      value.contains('valid') ||
      value.contains('active')) {
    return PortalTone.success;
  }
  if (value.contains('pending') ||
      value.contains('wait') ||
      value.contains('partial') ||
      value.contains('review') ||
      value.contains('submitted')) {
    return PortalTone.warning;
  }
  return PortalTone.neutral;
}

class PortalStatusChip extends StatelessWidget {
  const PortalStatusChip({
    super.key,
    required this.label,
    this.tone = PortalTone.neutral,
  });

  final String label;
  final PortalTone tone;

  @override
  Widget build(BuildContext context) {
    final (background, foreground) = switch (tone) {
      PortalTone.success => (
        const Color(0xFFE7F7EE),
        const Color(0xFF15803D),
      ),
      PortalTone.warning => (
        const Color(0xFFFEF3C7),
        const Color(0xFF92400E),
      ),
      PortalTone.danger => (
        const Color(0xFFFEE2E2),
        const Color(0xFFB91C1C),
      ),
      PortalTone.neutral => (
        const Color(0xFFF1F5F9),
        const Color(0xFF475569),
      ),
    };

    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 3),
      decoration: BoxDecoration(
        color: background,
        borderRadius: BorderRadius.circular(20),
      ),
      child: Text(
        label,
        style: Theme.of(context).textTheme.labelSmall?.copyWith(
          color: foreground,
          fontWeight: FontWeight.w700,
        ),
      ),
    );
  }
}

class PortalInfoRow extends StatelessWidget {
  const PortalInfoRow({
    super.key,
    required this.icon,
    required this.label,
    this.value,
  });

  final IconData icon;
  final String label;
  final String? value;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Padding(
      padding: const EdgeInsets.only(bottom: 12),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Icon(icon, size: 18, color: theme.colorScheme.primary),
          const SizedBox(width: 10),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  label,
                  style: theme.textTheme.labelSmall?.copyWith(
                    color: const Color(0xFF94A3B8),
                  ),
                ),
                Text(
                  value == null || value!.isEmpty ? '—' : value!,
                  style: theme.textTheme.bodyMedium?.copyWith(
                    fontWeight: FontWeight.w600,
                  ),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class PortalStatTile extends StatelessWidget {
  const PortalStatTile({
    super.key,
    required this.label,
    required this.value,
    required this.icon,
    this.accent,
  });

  final String label;
  final String value;
  final IconData icon;
  final Color? accent;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final color = accent ?? theme.colorScheme.primary;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 10),
      decoration: BoxDecoration(
        color: Colors.white,
        borderRadius: BorderRadius.circular(14),
        border: Border.all(color: const Color(0xFFE6EAF2)),
      ),
      child: Row(
        children: [
          Icon(icon, size: 20, color: color),
          const SizedBox(width: 8),
          Expanded(
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              mainAxisSize: MainAxisSize.min,
              children: [
                Text(
                  value,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: theme.textTheme.titleSmall?.copyWith(
                    fontWeight: FontWeight.w800,
                  ),
                ),
                Text(
                  label,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: theme.textTheme.labelSmall?.copyWith(
                    color: const Color(0xFF64748B),
                  ),
                ),
              ],
            ),
          ),
        ],
      ),
    );
  }
}

class PortalCourseTile extends StatelessWidget {
  const PortalCourseTile({super.key, required this.course});

  final PortalCourseCard course;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                RemoteImage(
                  url: resolveMediaUrl(course.imageUrl),
                  width: 72,
                  height: 72,
                ),
                const SizedBox(width: 12),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        course.courseName,
                        maxLines: 2,
                        overflow: TextOverflow.ellipsis,
                        style: theme.textTheme.titleSmall?.copyWith(
                          fontWeight: FontWeight.w800,
                          height: 1.35,
                        ),
                      ),
                      const SizedBox(height: 4),
                      Row(
                        children: [
                          PortalStatusChip(
                            label: course.statusText,
                            tone: toneForStatus(course.status),
                          ),
                          if (course.batchCode != null) ...[
                            const SizedBox(width: 6),
                            Flexible(
                              child: Text(
                                course.batchCode!,
                                maxLines: 1,
                                overflow: TextOverflow.ellipsis,
                                style: theme.textTheme.labelSmall?.copyWith(
                                  color: const Color(0xFF64748B),
                                ),
                              ),
                            ),
                          ],
                        ],
                      ),
                    ],
                  ),
                ),
              ],
            ),
            const SizedBox(height: 10),
            Row(
              children: [
                Expanded(
                  child: _Amount(
                    label: 'مدفوع',
                    value: Formatters.money(course.paid),
                  ),
                ),
                Expanded(
                  child: _Amount(
                    label: 'متبقٍ',
                    value: Formatters.money(course.due),
                    highlight: course.due > 0,
                  ),
                ),
                if (course.startDate != null)
                  Expanded(
                    child: _Amount(
                      label: 'البداية',
                      value: Formatters.shortDate(course.startDate),
                    ),
                  ),
              ],
            ),
            if (course.certificateNumber != null) ...[
              const SizedBox(height: 8),
              Row(
                children: [
                  Icon(
                    Icons.workspace_premium_outlined,
                    size: 16,
                    color: theme.colorScheme.secondary,
                  ),
                  const SizedBox(width: 6),
                  Expanded(
                    child: Text(
                      'شهادة رقم ${course.certificateNumber}',
                      style: theme.textTheme.labelSmall?.copyWith(
                        color: const Color(0xFF475569),
                      ),
                    ),
                  ),
                  PortalStatusChip(
                    label: course.certificateValid ? 'سارية' : 'غير سارية',
                    tone: course.certificateValid
                        ? PortalTone.success
                        : PortalTone.neutral,
                  ),
                ],
              ),
            ],
          ],
        ),
      ),
    );
  }
}

class _Amount extends StatelessWidget {
  const _Amount({
    required this.label,
    required this.value,
    this.highlight = false,
  });

  final String label;
  final String value;
  final bool highlight;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          label,
          style: theme.textTheme.labelSmall?.copyWith(
            color: const Color(0xFF94A3B8),
          ),
        ),
        Text(
          value,
          maxLines: 1,
          overflow: TextOverflow.ellipsis,
          style: theme.textTheme.labelMedium?.copyWith(
            fontWeight: FontWeight.w700,
            color: highlight ? const Color(0xFFB91C1C) : null,
          ),
        ),
      ],
    );
  }
}

class PortalNotificationTile extends StatelessWidget {
  const PortalNotificationTile({super.key, required this.notification});

  final PortalNotification notification;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Row(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Container(
              width: 8,
              height: 8,
              margin: const EdgeInsets.only(top: 6),
              decoration: BoxDecoration(
                shape: BoxShape.circle,
                color: notification.isRead
                    ? const Color(0xFFCBD5E1)
                    : theme.colorScheme.primary,
              ),
            ),
            const SizedBox(width: 10),
            Expanded(
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      Expanded(
                        child: Text(
                          notification.title,
                          style: theme.textTheme.titleSmall?.copyWith(
                            fontWeight: FontWeight.w700,
                          ),
                        ),
                      ),
                      if (notification.isImportant)
                        const PortalStatusChip(
                          label: 'مهم',
                          tone: PortalTone.warning,
                        ),
                    ],
                  ),
                  if (notification.message != null) ...[
                    const SizedBox(height: 4),
                    Text(
                      notification.message!,
                      style: theme.textTheme.bodySmall?.copyWith(
                        color: const Color(0xFF475569),
                        height: 1.6,
                      ),
                    ),
                  ],
                  if (notification.publishedAt != null) ...[
                    const SizedBox(height: 6),
                    Text(
                      Formatters.dateTime(notification.publishedAt),
                      style: theme.textTheme.labelSmall?.copyWith(
                        color: const Color(0xFF94A3B8),
                      ),
                    ),
                  ],
                ],
              ),
            ),
          ],
        ),
      ),
    );
  }
}
