import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/config/app_config.dart';
import '../../core/providers.dart';
import '../../core/storage/local_cache.dart';
import '../auth/auth_controller.dart';

class SettingsScreen extends ConsumerWidget {
  const SettingsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final auth = ref.watch(authControllerProvider);
    final theme = Theme.of(context);

    return Scaffold(
      appBar: AppBar(title: const Text('المزيد')),
      body: ListView(
        padding: const EdgeInsets.only(bottom: 28),
        children: [
          _SectionLabel(label: 'الحساب'),
          if (auth.isAuthenticated)
            Card(
              margin: const EdgeInsets.symmetric(horizontal: 16),
              child: ListTile(
                leading: const Icon(Icons.person_outline_rounded),
                title: Text(auth.profile?.displayName ?? 'طالب'),
                subtitle: const Text('مسجّل الدخول إلى بوابة الطالب'),
                trailing: const Icon(Icons.chevron_left_rounded),
                onTap: () => context.push('/portal/profile'),
              ),
            )
          else
            Card(
              margin: const EdgeInsets.symmetric(horizontal: 16),
              child: ListTile(
                leading: const Icon(Icons.login_rounded),
                title: const Text('تسجيل الدخول إلى البوابة'),
                subtitle: const Text('لعرض دوراتك وشهاداتك ومدفوعاتك'),
                trailing: const Icon(Icons.chevron_left_rounded),
                onTap: () => context.push('/login'),
              ),
            ),
          _SectionLabel(label: 'الخدمات'),
          Card(
            margin: const EdgeInsets.symmetric(horizontal: 16),
            child: Column(
              children: [
                ListTile(
                  leading: const Icon(Icons.verified_outlined),
                  title: const Text('التحقق من شهادة'),
                  subtitle: const Text('بالرقم العام المطبوع على الشهادة'),
                  trailing: const Icon(Icons.chevron_left_rounded),
                  onTap: () => context.push('/verify'),
                ),
                const Divider(height: 1),
                ListTile(
                  leading: const Icon(Icons.dashboard_outlined),
                  title: const Text('بوابة الطالب'),
                  subtitle: const Text('الدورات والشهادات والمدفوعات'),
                  trailing: const Icon(Icons.chevron_left_rounded),
                  onTap: () => context.go('/portal'),
                ),
              ],
            ),
          ),
          _SectionLabel(label: 'التطبيق'),
          Card(
            margin: const EdgeInsets.symmetric(horizontal: 16),
            child: Column(
              children: [
                const ListTile(
                  leading: Icon(Icons.apps_rounded),
                  title: Text('اسم التطبيق'),
                  trailing: Text(AppConfig.appName),
                ),
                const Divider(height: 1),
                const ListTile(
                  leading: Icon(Icons.numbers_rounded),
                  title: Text('الإصدار'),
                  trailing: Text(AppConfig.appVersion),
                ),
                const Divider(height: 1),
                ListTile(
                  leading: const Icon(Icons.language_rounded),
                  title: const Text('اللغة'),
                  trailing: const Text('العربية (RTL)'),
                  onTap: () {
                    ScaffoldMessenger.of(context).showSnackBar(
                      const SnackBar(
                        content: Text(
                          'التطبيق عربي أولاً، ولا توجد لغة أخرى بعد.',
                        ),
                      ),
                    );
                  },
                ),
              ],
            ),
          ),
          _SectionLabel(label: 'عنوان الخادم'),
          Card(
            margin: const EdgeInsets.symmetric(horizontal: 16),
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text(
                    'عنوان API الحالي',
                    style: theme.textTheme.labelSmall?.copyWith(
                      color: const Color(0xFF94A3B8),
                    ),
                  ),
                  const SizedBox(height: 4),
                  SelectableText(
                    AppConfig.resolvedBaseUrl,
                    style: theme.textTheme.bodyMedium?.copyWith(
                      fontWeight: FontWeight.w700,
                      fontFamily: 'monospace',
                    ),
                  ),
                  const SizedBox(height: 10),
                  Text(
                    'لتغيير العنوان في نسخة التطوير استخدم '
                    '--dart-define=API_BASE_URL=http://10.0.2.2:5000 '
                    'أثناء التشغيل أو البناء. نسخة الإنتاج يجب أن تستخدم HTTPS.',
                    style: theme.textTheme.labelSmall?.copyWith(
                      color: const Color(0xFF64748B),
                      height: 1.7,
                    ),
                  ),
                ],
              ),
            ),
          ),
          _SectionLabel(label: 'الجلسة والبيانات'),
          Card(
            margin: const EdgeInsets.symmetric(horizontal: 16),
            child: Column(
              children: [
                ListTile(
                  leading: const Icon(Icons.cleaning_services_outlined),
                  title: const Text('مسح البيانات المخبأة'),
                  subtitle: const Text('آخر نسخة محفوظة من الصفحة الرئيسية'),
                  onTap: () => _clearCache(context, ref),
                ),
                if (auth.isAuthenticated) ...[
                  const Divider(height: 1),
                  ListTile(
                    leading: const Icon(
                      Icons.logout_rounded,
                      color: Color(0xFFB91C1C),
                    ),
                    title: const Text(
                      'حذف الجلسة وتسجيل الخروج',
                      style: TextStyle(color: Color(0xFFB91C1C)),
                    ),
                    subtitle: const Text('يلغي رمز التجديد على الخادم'),
                    onTap: () => _confirmLogout(context, ref),
                  ),
                ],
              ],
            ),
          ),
          _SectionLabel(label: 'عن ECert'),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 20),
            child: Text(
              'ECert نظام إدارة مراكز تدريب عربي، يدير الدورات والدفعات '
              'والطلبات والشهادات والمدفوعات. هذا التطبيق هو بوابة الطالب '
              'للجوال، ويعتمد واجهة JSON الموثقة في docs/MOBILE-API.md.\n\n'
              'الخصوصية: لا تُخزَّن كلمة المرور على الجهاز، وتُحفظ رموز '
              'الجلسة في التخزين الآمن فقط. تُستخدم النسخة المخبأة من الصفحة '
              'الرئيسية للعرض عند انقطاع الشبكة، وتُمسح عند تسجيل الخروج.',
              style: theme.textTheme.bodySmall?.copyWith(
                color: const Color(0xFF475569),
                height: 1.8,
              ),
            ),
          ),
        ],
      ),
    );
  }

  Future<void> _clearCache(BuildContext context, WidgetRef ref) async {
    await ref.read(localCacheProvider).remove(CacheKeys.home);
    if (!context.mounted) return;
    ScaffoldMessenger.of(
      context,
    ).showSnackBar(const SnackBar(content: Text('تم مسح البيانات المخبأة.')));
  }

  Future<void> _confirmLogout(BuildContext context, WidgetRef ref) async {
    final confirmed = await showDialog<bool>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: const Text('تسجيل الخروج'),
        content: const Text(
          'سيتم إنهاء الجلسة ومسح الرموز والبيانات المخبأة على هذا الجهاز.',
        ),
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
    if (!context.mounted) return;
    ScaffoldMessenger.of(context)
        .showSnackBar(const SnackBar(content: Text('تم تسجيل الخروج.')));
  }
}

class _SectionLabel extends StatelessWidget {
  const _SectionLabel({required this.label});

  final String label;

  @override
  Widget build(BuildContext context) {
    return Padding(
      padding: const EdgeInsets.fromLTRB(20, 20, 20, 8),
      child: Text(
        label,
        style: Theme.of(context).textTheme.labelMedium?.copyWith(
          color: const Color(0xFF64748B),
          fontWeight: FontWeight.w700,
        ),
      ),
    );
  }
}
