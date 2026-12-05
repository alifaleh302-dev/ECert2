import 'package:material_ui/material_ui.dart';
import 'package:flutter/services.dart';

import '../../../models/site_models.dart';

class ContactSection extends StatelessWidget {
  const ContactSection({
    super.key,
    required this.site,
    this.socialLinks = const [],
  });

  final SiteInfo site;
  final List<SocialLink> socialLinks;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final rows = <Widget>[
      if (site.phone != null)
        _ContactRow(
          icon: Icons.phone_outlined,
          label: 'الهاتف',
          value: site.phone!,
        ),
      if (site.email != null)
        _ContactRow(
          icon: Icons.mail_outline_rounded,
          label: 'البريد الإلكتروني',
          value: site.email!,
        ),
      if (site.address != null)
        _ContactRow(
          icon: Icons.location_on_outlined,
          label: 'العنوان',
          value: site.address!,
        ),
      if (site.workingHours != null)
        _ContactRow(
          icon: Icons.schedule_outlined,
          label: 'ساعات العمل',
          value: site.workingHours!,
        ),
    ];

    if (rows.isEmpty && socialLinks.isEmpty) return const SizedBox.shrink();

    return Card(
      margin: const EdgeInsets.symmetric(horizontal: 16),
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'تواصل معنا',
              style: theme.textTheme.titleSmall?.copyWith(
                fontWeight: FontWeight.w800,
              ),
            ),
            const SizedBox(height: 12),
            ...rows,
            if (socialLinks.isNotEmpty) ...[
              const SizedBox(height: 8),
              Wrap(
                spacing: 8,
                runSpacing: 8,
                children: [
                  for (final link in socialLinks)
                    ActionChip(
                      avatar: const Icon(Icons.public_rounded, size: 16),
                      label: Text(link.platform),
                      onPressed: () => _showLink(context, link),
                    ),
                ],
              ),
            ],
          ],
        ),
      ),
    );
  }

  void _showLink(BuildContext context, SocialLink link) {
    showDialog<void>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: Text(link.platform),
        content: SelectableText(
          link.url.isEmpty ? 'لا يوجد رابط.' : link.url,
        ),
        actions: [
          if (link.url.isNotEmpty)
            TextButton(
              onPressed: () async {
                await Clipboard.setData(ClipboardData(text: link.url));
                if (dialogContext.mounted) Navigator.of(dialogContext).pop();
              },
              child: const Text('نسخ الرابط'),
            ),
          TextButton(
            onPressed: () => Navigator.of(dialogContext).pop(),
            child: const Text('إغلاق'),
          ),
        ],
      ),
    );
  }
}

class _ContactRow extends StatelessWidget {
  const _ContactRow({
    required this.icon,
    required this.label,
    required this.value,
  });

  final IconData icon;
  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Padding(
      padding: const EdgeInsets.only(bottom: 10),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Icon(icon, size: 18, color: theme.colorScheme.primary),
          const SizedBox(width: 8),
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
                SelectableText(
                  value,
                  style: theme.textTheme.bodySmall?.copyWith(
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
