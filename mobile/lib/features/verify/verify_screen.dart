import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/api/api_exception.dart';
import '../../core/utils/formatters.dart';
import '../../core/widgets/app_error_views.dart';
import '../../models/content_models.dart';
import 'verify_controller.dart';

class VerifyScreen extends ConsumerStatefulWidget {
  const VerifyScreen({super.key, this.initialPublicId, this.initialSignature});

  final String? initialPublicId;
  final String? initialSignature;

  @override
  ConsumerState<VerifyScreen> createState() => _VerifyScreenState();
}

class _VerifyScreenState extends ConsumerState<VerifyScreen> {
  late final TextEditingController _controller;
  late final TextEditingController _signatureController;

  @override
  void initState() {
    super.initState();
    final initial = _parseInput(widget.initialPublicId ?? '');
    _controller = TextEditingController(text: initial.$1);
    _signatureController = TextEditingController(
      text: widget.initialSignature ?? initial.$2 ?? '',
    );
    if (_controller.text.isNotEmpty) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (!mounted) return;
        ref
            .read(verifyControllerProvider.notifier)
            .verify(
              _controller.text,
              signature: _signatureController.text.trim(),
            );
      });
    }
  }

  @override
  void dispose() {
    _controller.dispose();
    _signatureController.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final state = ref.watch(verifyControllerProvider);
    final theme = Theme.of(context);

    return Scaffold(
      appBar: AppBar(title: const Text('التحقق من شهادة')),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(16, 20, 16, 28),
        children: [
          Text(
            'أدخل الرقم العام مع توقيع التحقق من رابط QR، أو الصق رابط التحقق كاملاً.',
            style: theme.textTheme.bodyMedium?.copyWith(
              color: const Color(0xFF475569),
              height: 1.7,
            ),
          ),
          const SizedBox(height: 16),
          TextField(
            controller: _controller,
            textInputAction: TextInputAction.search,
            onSubmitted: (_) => _verify(),
            decoration: InputDecoration(
              labelText: 'الرقم العام أو رابط التحقق',
              hintText: 'EC-2026-XXXX',
              prefixIcon: const Icon(Icons.fingerprint_rounded),
              suffixIcon: IconButton(
                tooltip: 'تحقق',
                icon: const Icon(Icons.search_rounded),
                onPressed: _verify,
              ),
            ),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _signatureController,
            textInputAction: TextInputAction.done,
            onSubmitted: (_) => _verify(),
            decoration: const InputDecoration(
              labelText: 'توقيع التحقق (sig) — اختياري',
              hintText: 'يُستخرج تلقائياً من رابط QR',
              prefixIcon: Icon(Icons.qr_code_2_rounded),
            ),
          ),
          const SizedBox(height: 12),
          FilledButton.icon(
            onPressed: state.isLoading ? null : _verify,
            icon: state.isLoading
                ? const SizedBox(
                    width: 18,
                    height: 18,
                    child: CircularProgressIndicator(
                      strokeWidth: 2.2,
                      color: Colors.white,
                    ),
                  )
                : const Icon(Icons.verified_outlined),
            label: Text(state.isLoading ? 'جارٍ التحقق…' : 'تحقق الآن'),
          ),
          const SizedBox(height: 10),
          Text(
            'لا يكفي الرقم وحده: رابط QR يحمل التوقيع. يمكنك لصق الرابط كاملاً '
            'في الحقل الأول وسيُستخرج التوقيع تلقائياً.',
            style: theme.textTheme.labelSmall?.copyWith(
              color: const Color(0xFF94A3B8),
              height: 1.7,
            ),
          ),
          const SizedBox(height: 20),
          ..._resultWidgets(state, theme),
        ],
      ),
    );
  }

  List<Widget> _resultWidgets(
    AsyncValue<CertificateVerification?> state,
    ThemeData theme,
  ) {
    if (state.isLoading) return const [];
    if (state.hasError) {
      final error = state.error;
      if (error is ApiException && error.isUnavailable) {
        return [
          Card(
            child: Padding(
              padding: const EdgeInsets.all(18),
              child: Column(
                children: [
                  Icon(
                    Icons.hourglass_top_rounded,
                    color: theme.colorScheme.secondary,
                    size: 40,
                  ),
                  const SizedBox(height: 10),
                  Text(
                    'غير متاح بعد',
                    style: theme.textTheme.titleSmall?.copyWith(
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                  const SizedBox(height: 6),
                  Text(
                    'خدمة التحقق العام من الشهادات لم تُفعّل على هذا الخادم بعد.',
                    textAlign: TextAlign.center,
                    style: theme.textTheme.bodySmall?.copyWith(
                      color: const Color(0xFF64748B),
                      height: 1.7,
                    ),
                  ),
                ],
              ),
            ),
          ),
        ];
      }
      return [
        ErrorView(
          title: 'تعذر التحقق',
          message: error is ApiException
              ? error.message
              : 'حدث خطأ غير متوقع. أعد المحاولة.',
          onRetry: () async => _verify(),
        ),
      ];
    }

    final result = state.value;
    if (result == null) return const [];
    return [_VerificationCard(result: result)];
  }

  void _verify() {
    final parsed = _parseInput(_controller.text);
    final publicId = parsed.$1;
    if (publicId.isEmpty) {
      ScaffoldMessenger.of(context).showSnackBar(
        const SnackBar(content: Text('أدخل الرقم العام للشهادة أولاً.')),
      );
      return;
    }

    final typedSignature = _signatureController.text.trim();
    final signature = typedSignature.isNotEmpty ? typedSignature : parsed.$2;
    _controller.text = publicId;
    if (signature != null && signature.isNotEmpty) {
      _signatureController.text = signature;
    }

    FocusScope.of(context).unfocus();
    ref
        .read(verifyControllerProvider.notifier)
        .verify(publicId, signature: signature);
  }

  /// Accepts a bare public id or a full verification URL, returning
  /// `(publicId, signature)`.
  (String, String?) _parseInput(String raw) {
    final value = raw.trim();
    if (value.isEmpty) return ('', null);

    final uri = Uri.tryParse(value);
    if (uri != null &&
        (uri.scheme == 'http' || uri.scheme == 'https') &&
        uri.pathSegments.isNotEmpty) {
      return (uri.pathSegments.last, uri.queryParameters['sig']);
    }
    return (value, null);
  }
}

class _VerificationCard extends StatelessWidget {
  const _VerificationCard({required this.result});

  final CertificateVerification result;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final valid = result.valid;
    final color = valid ? const Color(0xFF15803D) : const Color(0xFFB91C1C);

    return Card(
      child: Padding(
        padding: const EdgeInsets.all(18),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Icon(
                  valid ? Icons.verified_rounded : Icons.gpp_bad_outlined,
                  color: color,
                  size: 30,
                ),
                const SizedBox(width: 10),
                Expanded(
                  child: Text(
                    valid ? 'شهادة صحيحة' : 'شهادة غير صحيحة',
                    style: theme.textTheme.titleMedium?.copyWith(
                      color: color,
                      fontWeight: FontWeight.w800,
                    ),
                  ),
                ),
              ],
            ),
            const SizedBox(height: 14),
            _Row(label: 'الرقم العام', value: result.publicId),
            _Row(label: 'اسم الطالب', value: result.studentName),
            _Row(label: 'الدورة', value: result.courseName),
            _Row(
              label: 'تاريخ الإصدار',
              value: result.issuedAt == null
                  ? null
                  : Formatters.date(result.issuedAt),
            ),
            _Row(label: 'الحالة', value: result.statusLabel),
            if (result.verificationUrl != null) ...[
              const SizedBox(height: 10),
              SelectableText(
                result.verificationUrl!,
                style: theme.textTheme.labelSmall?.copyWith(
                  color: theme.colorScheme.primary,
                ),
              ),
            ],
            if (!valid) ...[
              const SizedBox(height: 12),
              Text(
                'تحقق من الرقم المدخل أو تواصل مع المركز للتأكد من بيانات الشهادة.',
                style: theme.textTheme.bodySmall?.copyWith(
                  color: const Color(0xFF64748B),
                  height: 1.7,
                ),
              ),
            ],
          ],
        ),
      ),
    );
  }
}

class _Row extends StatelessWidget {
  const _Row({required this.label, required this.value});

  final String label;
  final String? value;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Padding(
      padding: const EdgeInsets.only(bottom: 8),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SizedBox(
            width: 110,
            child: Text(
              label,
              style: theme.textTheme.labelSmall?.copyWith(
                color: const Color(0xFF94A3B8),
              ),
            ),
          ),
          Expanded(
            child: Text(
              value == null || value!.isEmpty ? '—' : value!,
              style: theme.textTheme.bodyMedium?.copyWith(
                fontWeight: FontWeight.w600,
              ),
            ),
          ),
        ],
      ),
    );
  }
}
