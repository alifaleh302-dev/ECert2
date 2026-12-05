import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/utils/formatters.dart';
import '../../core/widgets/async_state_view.dart';
import '../../models/portal_models.dart';
import '../auth/auth_controller.dart';
import 'portal_controllers.dart';
import 'widgets/portal_widgets.dart';

class PortalProfileScreen extends ConsumerWidget {
  const PortalProfileScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final profile = ref.watch(portalProfileProvider);

    return Scaffold(
      appBar: AppBar(title: const Text('ملفي الشخصي')),
      body: RefreshIndicator(
        onRefresh: () => ref.read(portalProfileProvider.notifier).refresh(),
        child: AsyncStateView<PortalProfile>(
          value: profile,
          onRetry: () => ref.read(portalProfileProvider.notifier).refresh(),
          builder: (data) => _ProfileContent(profile: data),
        ),
      ),
    );
  }
}

class _ProfileContent extends ConsumerWidget {
  const _ProfileContent({required this.profile});

  final PortalProfile profile;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final theme = Theme.of(context);
    final initial = profile.displayName.isEmpty
        ? '؟'
        : profile.displayName.characters.first;

    return ListView(
      physics: const AlwaysScrollableScrollPhysics(),
      padding: const EdgeInsets.fromLTRB(16, 16, 16, 28),
      children: [
        Card(
          child: Padding(
            padding: const EdgeInsets.all(18),
            child: Row(
              children: [
                CircleAvatar(
                  radius: 28,
                  backgroundColor: theme.colorScheme.primary.withValues(
                    alpha: 0.12,
                  ),
                  child: Text(
                    initial,
                    style: theme.textTheme.titleLarge?.copyWith(
                      color: theme.colorScheme.primary,
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                ),
                const SizedBox(width: 14),
                Expanded(
                  child: Column(
                    crossAxisAlignment: CrossAxisAlignment.start,
                    children: [
                      Text(
                        profile.displayName,
                        style: theme.textTheme.titleMedium?.copyWith(
                          fontWeight: FontWeight.w800,
                        ),
                      ),
                      if (profile.studentNumber.isNotEmpty)
                        Text(
                          'الرقم الجامعي: ${profile.studentNumber}',
                          style: theme.textTheme.labelSmall?.copyWith(
                            color: const Color(0xFF64748B),
                          ),
                        ),
                    ],
                  ),
                ),
                PortalStatusChip(
                  label: profile.emailVerified
                      ? 'البريد موثّق'
                      : 'البريد غير موثّق',
                  tone: profile.emailVerified
                      ? PortalTone.success
                      : PortalTone.warning,
                ),
              ],
            ),
          ),
        ),
        const SizedBox(height: 12),
        Card(
          child: Padding(
            padding: const EdgeInsets.fromLTRB(14, 14, 14, 2),
            child: Column(
              children: [
                PortalInfoRow(
                  icon: Icons.phone_outlined,
                  label: 'رقم الهاتف',
                  value: profile.phone,
                ),
                PortalInfoRow(
                  icon: Icons.mail_outline_rounded,
                  label: 'البريد الإلكتروني',
                  value: profile.email,
                ),
                PortalInfoRow(
                  icon: Icons.account_balance_outlined,
                  label: 'الجامعة',
                  value: profile.university,
                ),
                PortalInfoRow(
                  icon: Icons.school_outlined,
                  label: 'الكلية',
                  value: profile.college,
                ),
                PortalInfoRow(
                  icon: Icons.biotech_outlined,
                  label: 'التخصص',
                  value: profile.specialization,
                ),
                PortalInfoRow(
                  icon: Icons.stairs_outlined,
                  label: 'المستوى الدراسي',
                  value: profile.academicLevel,
                ),
                PortalInfoRow(
                  icon: Icons.event_available_outlined,
                  label: 'تاريخ الانضمام',
                  value: Formatters.date(profile.joinedAt),
                ),
              ],
            ),
          ),
        ),
        const SizedBox(height: 12),
        Card(
          child: ListTile(
            leading: Icon(
              Icons.verified_outlined,
              color: theme.colorScheme.primary,
            ),
            title: const Text('التحقق من شهادة'),
            subtitle: const Text('تحقق من صحة شهادة برقمها العام.'),
            trailing: const Icon(Icons.chevron_left_rounded),
            onTap: () => context.push('/verify'),
          ),
        ),
        const SizedBox(height: 20),
        OutlinedButton.icon(
          onPressed: () => _confirmLogout(context, ref),
          icon: const Icon(Icons.logout_rounded, color: Color(0xFFB91C1C)),
          label: const Text(
            'تسجيل الخروج',
            style: TextStyle(color: Color(0xFFB91C1C)),
          ),
        ),
        const SizedBox(height: 10),
        Text(
          'تسجيل الخروج يلغي رمز التجديد على الخادم ويمسح النسخ المخبأة على الجهاز.',
          textAlign: TextAlign.center,
          style: theme.textTheme.labelSmall?.copyWith(
            color: const Color(0xFF94A3B8),
            height: 1.7,
          ),
        ),
      ],
    );
  }

  Future<void> _confirmLogout(BuildContext context, WidgetRef ref) async {
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: const Text('تسجيل الخروج'),
        content: const Text('هل تريد إنهاء الجلسة على هذا الجهاز؟'),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(dialogContext).pop(false),
            child: const Text('إلغاء'),
          ),
          FilledButton(
            onPressed: () => Navigator.of(dialogContext).pop(true),
            child: const Text('خروج'),
          ),
        ],
      ),
    );

    if (confirmed != true || !context.mounted) return;
    await ref.read(authControllerProvider.notifier).signOut();
    if (context.mounted) context.go('/');
  }
}
