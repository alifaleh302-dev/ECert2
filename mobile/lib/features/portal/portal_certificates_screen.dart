import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/utils/formatters.dart';
import '../../core/widgets/app_error_views.dart';
import '../../core/widgets/async_state_view.dart';
import '../../models/portal_models.dart';
import 'portal_controllers.dart';
import 'widgets/portal_widgets.dart';

class PortalCertificatesScreen extends ConsumerWidget {
  const PortalCertificatesScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final certificates = ref.watch(portalCertificatesProvider);

    return Scaffold(
      appBar: AppBar(title: const Text('شهاداتي')),
      body: RefreshIndicator(
        onRefresh: () =>
            ref.read(portalCertificatesProvider.notifier).refresh(),
        child: AsyncStateView<List<PortalCertificateRow>>(
          value: certificates,
          onRetry: () =>
              ref.read(portalCertificatesProvider.notifier).refresh(),
          isEmpty: (items) => items.isEmpty,
          emptyBuilder: (context) => ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.only(top: 60),
            children: const [
              EmptyView(
                title: 'لا توجد شهادات',
                message: 'ستظهر شهاداتك هنا بعد إتمام الدورات.',
                icon: Icons.workspace_premium_outlined,
              ),
            ],
          ),
          builder: (items) => ListView.separated(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.fromLTRB(16, 16, 16, 24),
            itemCount: items.length,
            separatorBuilder: (_, _) => const SizedBox(height: 10),
            itemBuilder: (context, index) =>
                _CertificateCard(certificate: items[index]),
          ),
        ),
      ),
    );
  }
}

class _CertificateCard extends StatelessWidget {
  const _CertificateCard({required this.certificate});

  final PortalCertificateRow certificate;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final publicId = certificate.publicId;

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Icon(
                  Icons.workspace_premium_rounded,
                  color: theme.colorScheme.secondary,
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    certificate.courseName,
                    style: theme.textTheme.titleSmall?.copyWith(
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                ),
                PortalStatusChip(
                  label: certificate.statusText,
                  tone: certificate.isValid
                      ? PortalTone.success
                      : PortalTone.neutral,
                ),
              ],
            ),
            const SizedBox(height: 10),
            PortalInfoRow(
              icon: Icons.confirmation_number_outlined,
              label: 'رقم الشهادة',
              value: certificate.certificateNumber,
            ),
            PortalInfoRow(
              icon: Icons.event_outlined,
              label: 'تاريخ الإصدار',
              value: Formatters.date(certificate.issueDate),
            ),
            if (publicId != null)
              PortalInfoRow(
                icon: Icons.fingerprint_rounded,
                label: 'الرقم العام',
                value: publicId,
              ),
            if (publicId != null)
              Align(
                alignment: AlignmentDirectional.centerEnd,
                child: OutlinedButton.icon(
                  onPressed: () {
                    final signature = certificate.signature;
                    final query = <String, String>{
                      'publicId': publicId,
                      if (signature != null && signature.isNotEmpty)
                        'sig': signature,
                    };
                    context.push(
                      Uri(path: '/verify', queryParameters: query).toString(),
                    );
                  },
                  icon: const Icon(Icons.verified_outlined),
                  label: const Text('التحقق من الشهادة'),
                ),
              ),
          ],
        ),
      ),
    );
  }
}
