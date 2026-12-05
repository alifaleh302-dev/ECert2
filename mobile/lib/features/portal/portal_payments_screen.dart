import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/utils/formatters.dart';
import '../../core/widgets/app_error_views.dart';
import '../../core/widgets/async_state_view.dart';
import '../../models/portal_models.dart';
import 'portal_controllers.dart';

class PortalPaymentsScreen extends ConsumerWidget {
  const PortalPaymentsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final payments = ref.watch(portalPaymentsProvider);

    return Scaffold(
      appBar: AppBar(title: const Text('مدفوعاتي')),
      body: RefreshIndicator(
        onRefresh: () => ref.read(portalPaymentsProvider.notifier).refresh(),
        child: AsyncStateView<List<PortalPaymentRow>>(
          value: payments,
          onRetry: () => ref.read(portalPaymentsProvider.notifier).refresh(),
          isEmpty: (items) => items.isEmpty,
          emptyBuilder: (context) => ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.only(top: 60),
            children: const [
              EmptyView(
                title: 'لا توجد مدفوعات',
                message: 'ستظهر هنا سندات القبض والمدفوعات المسجلة على حسابك.',
                icon: Icons.payments_outlined,
              ),
            ],
          ),
          builder: (items) => ListView.separated(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.fromLTRB(16, 16, 16, 24),
            itemCount: items.length,
            separatorBuilder: (_, _) => const SizedBox(height: 10),
            itemBuilder: (context, index) =>
                _PaymentCard(payment: items[index]),
          ),
        ),
      ),
    );
  }
}

class _PaymentCard extends StatelessWidget {
  const _PaymentCard({required this.payment});

  final PortalPaymentRow payment;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(14),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Icon(
                  Icons.receipt_long_outlined,
                  color: theme.colorScheme.primary,
                ),
                const SizedBox(width: 8),
                Expanded(
                  child: Text(
                    payment.courseName,
                    style: theme.textTheme.titleSmall?.copyWith(
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                ),
                Text(
                  Formatters.money(payment.amount),
                  style: theme.textTheme.titleSmall?.copyWith(
                    color: theme.colorScheme.primary,
                    fontWeight: FontWeight.w800,
                  ),
                ),
              ],
            ),
            const SizedBox(height: 10),
            Wrap(
              spacing: 14,
              runSpacing: 6,
              children: [
                _Meta(
                  icon: Icons.numbers_rounded,
                  label: 'فاتورة ${payment.invoiceNumber}',
                ),
                _Meta(
                  icon: Icons.payment_outlined,
                  label: payment.methodLabel,
                ),
                if (payment.date != null)
                  _Meta(
                    icon: Icons.event_outlined,
                    label: Formatters.date(payment.date),
                  ),
                if (payment.reference != null)
                  _Meta(
                    icon: Icons.tag_rounded,
                    label: payment.reference!,
                  ),
              ],
            ),
          ],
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
