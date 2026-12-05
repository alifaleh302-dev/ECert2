import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/api/api_exception.dart';
import '../../core/providers.dart';
import '../../core/utils/formatters.dart';
import '../../core/widgets/async_state_view.dart';
import '../../models/registration_models.dart';

final registrationFormProvider = FutureProvider.family<RegistrationForm, int>((
  ref,
  courseId,
) {
  return ref.watch(portalRepositoryProvider).registrationForm(courseId);
});

class EnrollmentScreen extends ConsumerWidget {
  const EnrollmentScreen({super.key, required this.courseId});

  final int courseId;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final form = ref.watch(registrationFormProvider(courseId));
    return Scaffold(
      appBar: AppBar(title: const Text('التسجيل في الدورة')),
      body: AsyncStateView<RegistrationForm>(
        value: form,
        onRetry: () async => ref.invalidate(registrationFormProvider(courseId)),
        builder: (data) => _EnrollmentForm(form: data),
      ),
    );
  }
}

class _EnrollmentForm extends ConsumerStatefulWidget {
  const _EnrollmentForm({required this.form});

  final RegistrationForm form;

  @override
  ConsumerState<_EnrollmentForm> createState() => _EnrollmentFormState();
}

class _EnrollmentFormState extends ConsumerState<_EnrollmentForm> {
  late final TextEditingController _arabicName;
  late final TextEditingController _englishName;
  late final TextEditingController _heardFrom;

  int? _batchId;
  String? _gender;
  int? _universityId;
  int? _collegeId;
  int? _specializationId;
  String? _level;
  bool _wantsCertificate = false;
  bool _acceptTerms = false;
  bool _busy = false;
  String? _error;

  RegistrationForm get _form => widget.form;

  @override
  void initState() {
    super.initState();
    _arabicName = TextEditingController(text: _form.fullNameArabic ?? '');
    _englishName = TextEditingController(text: _form.fullNameEnglish ?? '');
    _heardFrom = TextEditingController(text: _form.heardFrom ?? '');
    _batchId = _form.initialBatch?.batchId;
    _gender = _form.gender;
    _universityId = _form.universityId;
    _collegeId = _form.collegeId;
    _specializationId = _form.academicSpecializationId;
    _level = _form.academicLevel;
    _wantsCertificate = _form.wantsCertificate;
  }

  @override
  void dispose() {
    _arabicName.dispose();
    _englishName.dispose();
    _heardFrom.dispose();
    super.dispose();
  }

  RegistrationBatch? get _selectedBatch {
    final selected = _batchId;
    if (selected == null) return null;
    for (final batch in _form.batches) {
      if (batch.batchId == selected) return batch;
    }
    return null;
  }

  double get _basePrice => _selectedBatch?.price ?? _form.basePrice;

  List<RegistrationAcademicOption> get _collegeOptions {
    final universityId = _universityId;
    if (universityId == null) return _form.colleges;
    return _form.colleges
        .where((option) => option.parentId == universityId)
        .toList(growable: false);
  }

  List<RegistrationAcademicOption> get _specializationOptions {
    final collegeId = _collegeId;
    if (collegeId == null) return const [];
    return _form.specializations
        .where((option) => option.parentId == collegeId)
        .toList(growable: false);
  }

  List<RegistrationAcademicOption> get _levelOptions {
    final specializationId = _specializationId;
    if (specializationId == null) return const [];
    return _form.levels
        .where((option) => option.parentId == specializationId)
        .toList(growable: false);
  }

  Future<void> _submit() async {
    if (_busy) return;
    final error = _validate();
    if (error != null) {
      setState(() => _error = error);
      return;
    }

    setState(() {
      _busy = true;
      _error = null;
    });

    final heardFrom = _heardFrom.text.trim();
    final request = RegistrationRequest(
      courseId: _form.courseId,
      batchId: _batchId,
      wantsCertificate: _wantsCertificate,
      heardFrom: heardFrom.isEmpty ? null : heardFrom,
      acceptTerms: _acceptTerms,
      fullNameArabic: _arabicName.text.trim(),
      fullNameEnglish: _englishName.text.trim(),
      gender: _gender,
      universityId: _universityId,
      collegeId: _collegeId,
      academicSpecializationId: _specializationId,
      academicLevel: _level,
    );

    try {
      final receipt = await ref.read(portalRepositoryProvider).apply(request);
      if (!mounted) return;
      await _showSuccess(receipt);
      if (!mounted) return;
      if (context.canPop()) {
        context.pop();
      } else {
        context.go('/courses/${_form.courseId}');
      }
    } on ApiException catch (exception) {
      if (mounted) setState(() => _error = exception.message);
    } catch (_) {
      if (mounted) {
        setState(
          () => _error = 'تعذر إرسال الطلب. تحقق من البيانات وأعد المحاولة.',
        );
      }
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  String? _validate() {
    if (_form.hasBatches && _batchId == null) {
      return 'اختر الدفعة التي تريد التسجيل فيها.';
    }
    if (_form.needsArabicName && _arabicName.text.trim().isEmpty) {
      return 'أدخل الاسم بالعربية.';
    }
    if (_form.needsEnglishName && _englishName.text.trim().isEmpty) {
      return 'أدخل الاسم بالإنجليزية.';
    }
    if (_form.needsGender && _gender == null) {
      return 'اختر الجنس.';
    }
    if (_form.needsAcademicCompletion) {
      if (_universityId == null) return 'اختر الجامعة.';
      if (_collegeId == null) return 'اختر الكلية.';
      if (_specializationId == null) return 'اختر التخصص.';
      if (_level == null || _level!.isEmpty) return 'اختر المستوى الدراسي.';
    }
    if (!_acceptTerms) {
      return 'يجب الموافقة على شروط التسجيل للمتابعة.';
    }
    return null;
  }

  Future<void> _showSuccess(ApplicationReceipt receipt) {
    return showDialog<void>(
      context: context,
      barrierDismissible: false,
      builder: (dialogContext) {
        final theme = Theme.of(dialogContext);
        return AlertDialog(
          icon: Icon(
            Icons.check_circle_outline_rounded,
            color: theme.colorScheme.primary,
            size: 42,
          ),
          title: const Text('تم إرسال طلب التسجيل'),
          content: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Text(
                'رقم الطلب: ${receipt.applicationNumber}',
                textAlign: TextAlign.center,
                style: theme.textTheme.titleSmall?.copyWith(
                  fontWeight: FontWeight.w800,
                ),
              ),
              const SizedBox(height: 8),
              Text(receipt.stageLabel, textAlign: TextAlign.center),
              if (receipt.waitlisted) ...[
                const SizedBox(height: 8),
                Text(
                  'سيُضاف طلبك إلى قائمة الانتظار لأن الدفعة مكتملة.',
                  textAlign: TextAlign.center,
                  style: theme.textTheme.bodySmall,
                ),
              ],
            ],
          ),
          actions: [
            FilledButton(
              onPressed: () => Navigator.of(dialogContext).pop(),
              child: const Text('حسناً'),
            ),
          ],
        );
      },
    );
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);

    return ListView(
      padding: const EdgeInsets.fromLTRB(16, 16, 16, 28),
      children: [
        _CourseHeader(form: _form),
        const SizedBox(height: 14),
        if (!_form.hasBatches)
          Card(
            color: theme.colorScheme.errorContainer,
            child: Padding(
              padding: const EdgeInsets.all(14),
              child: Row(
                children: [
                  Icon(
                    Icons.event_busy_outlined,
                    color: theme.colorScheme.onErrorContainer,
                  ),
                  const SizedBox(width: 10),
                  Expanded(
                    child: Text(
                      'لا توجد دفعة مفتوحة للتسجيل في هذه الدورة حالياً. حاول لاحقاً أو تواصل مع المركز.',
                      style: theme.textTheme.bodySmall?.copyWith(
                        color: theme.colorScheme.onErrorContainer,
                        height: 1.6,
                      ),
                    ),
                  ),
                ],
              ),
            ),
          )
        else
          _BatchCard(
            batches: _form.batches,
            selected: _batchId,
            onChanged: (value) => setState(() => _batchId = value),
          ),
        if (_form.needsIdentity) ...[
          const SizedBox(height: 14),
          _MissingIdentityCard(
            form: _form,
            arabicName: _arabicName,
            englishName: _englishName,
            gender: _gender,
            onGenderChanged: (value) => setState(() => _gender = value),
            universityId: _universityId,
            collegeId: _collegeId,
            specializationId: _specializationId,
            level: _level,
            colleges: _collegeOptions,
            specializations: _specializationOptions,
            levels: _levelOptions,
            onUniversityChanged: (value) {
              setState(() {
                _universityId = value;
                _collegeId = null;
                _specializationId = null;
                _level = null;
              });
            },
            onCollegeChanged: (value) {
              setState(() {
                _collegeId = value;
                _specializationId = null;
                _level = null;
              });
            },
            onSpecializationChanged: (value) {
              setState(() {
                _specializationId = value;
                _level = null;
              });
            },
            onLevelChanged: (value) => setState(() => _level = value),
          ),
        ],
        const SizedBox(height: 14),
        _FeesCard(
          form: _form,
          basePrice: _basePrice,
          wantsCertificate: _wantsCertificate,
          onCertificateChanged: (value) {
            setState(() => _wantsCertificate = value);
          },
        ),
        const SizedBox(height: 14),
        Card(
          child: Padding(
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.stretch,
              children: [
                TextField(
                  controller: _heardFrom,
                  maxLength: 80,
                  textInputAction: TextInputAction.done,
                  decoration: const InputDecoration(
                    labelText: 'كيف عرفت عنا؟ (اختياري)',
                    prefixIcon: Icon(Icons.campaign_outlined),
                  ),
                ),
                const SizedBox(height: 4),
                CheckboxListTile(
                  value: _acceptTerms,
                  onChanged: (value) {
                    setState(() => _acceptTerms = value ?? false);
                  },
                  controlAffinity: ListTileControlAffinity.leading,
                  contentPadding: EdgeInsets.zero,
                  title: Text(
                    'أوافق على شروط التسجيل وعلى التواصل معي عبر رقم الواتساب المسجّل في حسابي.',
                    style: theme.textTheme.bodySmall?.copyWith(height: 1.6),
                  ),
                ),
                if (_error != null) ...[
                  const SizedBox(height: 8),
                  _ErrorBanner(message: _error!),
                ],
                const SizedBox(height: 14),
                FilledButton.icon(
                  onPressed: _busy || !_form.hasBatches ? null : _submit,
                  icon: _busy
                      ? const SizedBox(
                          width: 18,
                          height: 18,
                          child: CircularProgressIndicator(
                            strokeWidth: 2.2,
                            color: Colors.white,
                          ),
                        )
                      : const Icon(Icons.send_outlined),
                  label: Text(_busy ? 'جارٍ الإرسال...' : 'إرسال طلب التسجيل'),
                ),
              ],
            ),
          ),
        ),
      ],
    );
  }
}

class _CourseHeader extends StatelessWidget {
  const _CourseHeader({required this.form});

  final RegistrationForm form;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              form.courseName,
              style: theme.textTheme.titleLarge?.copyWith(
                fontWeight: FontWeight.w800,
                height: 1.35,
              ),
            ),
            if (form.courseNameEnglish != null) ...[
              const SizedBox(height: 4),
              Text(
                form.courseNameEnglish!,
                style: theme.textTheme.bodySmall?.copyWith(
                  color: const Color(0xFF64748B),
                ),
              ),
            ],
            const SizedBox(height: 10),
            Row(
              children: [
                const Icon(
                  Icons.person_pin_outlined,
                  size: 18,
                  color: Color(0xFF64748B),
                ),
                const SizedBox(width: 6),
                Text(
                  'رقم الطالب: ${form.studentNumber}',
                  style: theme.textTheme.bodySmall?.copyWith(
                    color: const Color(0xFF475569),
                  ),
                ),
              ],
            ),
            const SizedBox(height: 4),
            Row(
              children: [
                const Icon(
                  Icons.phone_outlined,
                  size: 18,
                  color: Color(0xFF64748B),
                ),
                const SizedBox(width: 6),
                Text(
                  form.phone,
                  textDirection: TextDirection.ltr,
                  style: theme.textTheme.bodySmall?.copyWith(
                    color: const Color(0xFF475569),
                  ),
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}

class _BatchCard extends StatelessWidget {
  const _BatchCard({
    required this.batches,
    required this.selected,
    required this.onChanged,
  });

  final List<RegistrationBatch> batches;
  final int? selected;
  final ValueChanged<int?> onChanged;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    RegistrationBatch? current;
    for (final batch in batches) {
      if (batch.batchId == selected) {
        current = batch;
        break;
      }
    }
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'الدفعة',
              style: theme.textTheme.titleMedium?.copyWith(
                fontWeight: FontWeight.w800,
              ),
            ),
            const SizedBox(height: 10),
            _DropdownField<int>(
              label: 'اختر الدفعة',
              value: selected,
              hint: 'اختر الدفعة',
              items: [
                for (final batch in batches)
                  DropdownMenuItem(
                    value: batch.batchId,
                    child: Text(
                      '${batch.displayName}${batch.waitlistOnly ? ' (قائمة انتظار)' : ''}',
                      overflow: TextOverflow.ellipsis,
                    ),
                  ),
              ],
              onChanged: onChanged,
            ),
            if (current != null) ...[
              const SizedBox(height: 10),
              Wrap(
                spacing: 12,
                runSpacing: 6,
                children: [
                  _Meta(
                    icon: Icons.event_outlined,
                    label: current.startDate == null
                        ? 'موعد الإعلان لاحقاً'
                        : 'تبدأ ${Formatters.shortDate(current.startDate)}',
                  ),
                  _Meta(
                    icon: Icons.event_seat_outlined,
                    label: current.seatsLabel,
                  ),
                  _Meta(
                    icon: Icons.payments_outlined,
                    label: Formatters.money(current.price),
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

class _MissingIdentityCard extends StatelessWidget {
  const _MissingIdentityCard({
    required this.form,
    required this.arabicName,
    required this.englishName,
    required this.gender,
    required this.onGenderChanged,
    required this.universityId,
    required this.collegeId,
    required this.specializationId,
    required this.level,
    required this.colleges,
    required this.specializations,
    required this.levels,
    required this.onUniversityChanged,
    required this.onCollegeChanged,
    required this.onSpecializationChanged,
    required this.onLevelChanged,
  });

  final RegistrationForm form;
  final TextEditingController arabicName;
  final TextEditingController englishName;
  final String? gender;
  final ValueChanged<String?> onGenderChanged;
  final int? universityId;
  final int? collegeId;
  final int? specializationId;
  final String? level;
  final List<RegistrationAcademicOption> colleges;
  final List<RegistrationAcademicOption> specializations;
  final List<RegistrationAcademicOption> levels;
  final ValueChanged<int?> onUniversityChanged;
  final ValueChanged<int?> onCollegeChanged;
  final ValueChanged<int?> onSpecializationChanged;
  final ValueChanged<String?> onLevelChanged;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.stretch,
          children: [
            Text(
              'أكمل بياناتك',
              style: theme.textTheme.titleMedium?.copyWith(
                fontWeight: FontWeight.w800,
              ),
            ),
            const SizedBox(height: 4),
            Text(
              'الحقول التالية ناقصة في ملفك الشخصي. عبّئها هنا مرة واحدة وستُحفظ في ملفك قبل إرسال الطلب.',
              style: theme.textTheme.bodySmall?.copyWith(
                color: const Color(0xFF64748B),
                height: 1.6,
              ),
            ),
            if (form.needsArabicName) ...[
              const SizedBox(height: 12),
              TextField(
                controller: arabicName,
                maxLength: 100,
                textInputAction: TextInputAction.next,
                decoration: const InputDecoration(
                  labelText: 'الاسم بالعربية',
                  prefixIcon: Icon(Icons.badge_outlined),
                ),
              ),
            ],
            if (form.needsEnglishName) ...[
              const SizedBox(height: 4),
              TextField(
                controller: englishName,
                maxLength: 100,
                textDirection: TextDirection.ltr,
                textInputAction: TextInputAction.next,
                decoration: const InputDecoration(
                  labelText: 'الاسم بالإنجليزية',
                  prefixIcon: Icon(Icons.translate_outlined),
                ),
              ),
            ],
            if (form.needsGender) ...[
              const SizedBox(height: 4),
              _DropdownField<String>(
                label: 'الجنس',
                value: gender,
                hint: 'اختر',
                items: const [
                  DropdownMenuItem(value: 'Male', child: Text('ذكر')),
                  DropdownMenuItem(value: 'Female', child: Text('أنثى')),
                ],
                onChanged: onGenderChanged,
              ),
            ],
            if (form.needsAcademicCompletion) ...[
              const SizedBox(height: 4),
              if (form.needsUniversitySelection)
                _DropdownField<int>(
                  label: 'الجامعة',
                  value: universityId,
                  hint: 'اختر الجامعة',
                  items: [
                    for (final option in form.universities)
                      DropdownMenuItem(
                        value: option.id,
                        child: Text(
                          option.name,
                          overflow: TextOverflow.ellipsis,
                        ),
                      ),
                  ],
                  onChanged: onUniversityChanged,
                )
              else
                _ReadOnlyField(
                  label: 'الجامعة',
                  value: form.universityName ?? 'غير مكتمل',
                ),
              const SizedBox(height: 10),
              if (form.needsCollegeSelection)
                _DropdownField<int>(
                  label: 'الكلية',
                  value: collegeId,
                  hint: 'اختر الكلية',
                  items: [
                    for (final option in colleges)
                      DropdownMenuItem(
                        value: option.id,
                        child: Text(
                          option.name,
                          overflow: TextOverflow.ellipsis,
                        ),
                      ),
                  ],
                  onChanged:
                      universityId == null && form.needsUniversitySelection
                      ? null
                      : onCollegeChanged,
                )
              else
                _ReadOnlyField(
                  label: 'الكلية',
                  value: form.collegeName ?? 'غير مكتمل',
                ),
              const SizedBox(height: 10),
              if (form.needsSpecializationSelection)
                _DropdownField<int>(
                  label: 'التخصص',
                  value: specializationId,
                  hint: 'اختر التخصص',
                  items: [
                    for (final option in specializations)
                      DropdownMenuItem(
                        value: option.id,
                        child: Text(
                          option.name,
                          overflow: TextOverflow.ellipsis,
                        ),
                      ),
                  ],
                  onChanged: collegeId == null ? null : onSpecializationChanged,
                )
              else
                _ReadOnlyField(
                  label: 'التخصص',
                  value: form.specializationName ?? 'غير مكتمل',
                ),
              const SizedBox(height: 10),
              if (form.needsLevelSelection)
                _DropdownField<String>(
                  label: 'المستوى الدراسي',
                  value: level,
                  hint: 'اختر المستوى',
                  items: [
                    for (final option in levels)
                      DropdownMenuItem(
                        value: option.name,
                        child: Text(option.name),
                      ),
                  ],
                  onChanged: specializationId == null ? null : onLevelChanged,
                )
              else
                _ReadOnlyField(
                  label: 'المستوى الدراسي',
                  value: form.academicLevel ?? 'غير مكتمل',
                ),
            ],
          ],
        ),
      ),
    );
  }
}

class _FeesCard extends StatelessWidget {
  const _FeesCard({
    required this.form,
    required this.basePrice,
    required this.wantsCertificate,
    required this.onCertificateChanged,
  });

  final RegistrationForm form;
  final double basePrice;
  final bool wantsCertificate;
  final ValueChanged<bool> onCertificateChanged;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final total =
        basePrice +
        (wantsCertificate
            ? (form.certificateFee?.amount ?? form.certificateAmount)
            : 0);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              'الرسوم',
              style: theme.textTheme.titleMedium?.copyWith(
                fontWeight: FontWeight.w800,
              ),
            ),
            const SizedBox(height: 10),
            _MoneyRow(
              label: 'رسوم الدورة',
              value: basePrice <= 0 ? 'مجانية' : Formatters.money(basePrice),
            ),
            if (form.certificateFee != null) ...[
              const SizedBox(height: 4),
              CheckboxListTile(
                value: wantsCertificate,
                onChanged: (value) => onCertificateChanged(value ?? false),
                controlAffinity: ListTileControlAffinity.leading,
                contentPadding: EdgeInsets.zero,
                title: Text(
                  form.certificateFee!.name,
                  style: theme.textTheme.bodyMedium?.copyWith(
                    fontWeight: FontWeight.w700,
                  ),
                ),
                subtitle: Text(
                  [
                    Formatters.money(form.certificateFee!.amount),
                    if (form.certificateFee!.description != null)
                      form.certificateFee!.description!,
                  ].join(' — '),
                  style: theme.textTheme.bodySmall?.copyWith(
                    color: const Color(0xFF64748B),
                  ),
                ),
              ),
            ],
            const Divider(height: 20),
            _MoneyRow(
              label: 'الإجمالي المتوقع',
              value: Formatters.money(total),
              emphasized: true,
            ),
          ],
        ),
      ),
    );
  }
}

class _MoneyRow extends StatelessWidget {
  const _MoneyRow({
    required this.label,
    required this.value,
    this.emphasized = false,
  });

  final String label;
  final String value;
  final bool emphasized;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Row(
      children: [
        Expanded(
          child: Text(
            label,
            style: emphasized
                ? theme.textTheme.titleSmall?.copyWith(
                    fontWeight: FontWeight.w800,
                  )
                : theme.textTheme.bodyMedium,
          ),
        ),
        Text(
          value,
          style: emphasized
              ? theme.textTheme.titleMedium?.copyWith(
                  color: theme.colorScheme.primary,
                  fontWeight: FontWeight.w800,
                )
              : theme.textTheme.bodyMedium?.copyWith(
                  fontWeight: FontWeight.w700,
                ),
        ),
      ],
    );
  }
}

class _DropdownField<T> extends StatelessWidget {
  const _DropdownField({
    required this.label,
    required this.value,
    required this.hint,
    required this.items,
    required this.onChanged,
  });

  final String label;
  final T? value;
  final String hint;
  final List<DropdownMenuItem<T>> items;
  final ValueChanged<T?>? onChanged;

  @override
  Widget build(BuildContext context) {
    return InputDecorator(
      decoration: InputDecoration(
        labelText: label,
        border: const OutlineInputBorder(),
        contentPadding: const EdgeInsets.symmetric(horizontal: 12, vertical: 4),
      ),
      child: DropdownButtonHideUnderline(
        child: DropdownButton<T>(
          isExpanded: true,
          value: value,
          hint: Text(hint),
          items: items,
          onChanged: onChanged,
        ),
      ),
    );
  }
}

class _ReadOnlyField extends StatelessWidget {
  const _ReadOnlyField({required this.label, required this.value});

  final String label;
  final String value;

  @override
  Widget build(BuildContext context) {
    return InputDecorator(
      decoration: InputDecoration(
        labelText: label,
        border: const OutlineInputBorder(),
        filled: true,
        fillColor: const Color(0xFFF1F5F9),
      ),
      child: Text(value),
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
        Icon(icon, size: 16, color: const Color(0xFF64748B)),
        const SizedBox(width: 4),
        Text(
          label,
          style: Theme.of(context).textTheme.bodySmall
              ?.copyWith(color: const Color(0xFF475569)),
        ),
      ],
    );
  }
}

class _ErrorBanner extends StatelessWidget {
  const _ErrorBanner({required this.message});

  final String message;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Container(
      padding: const EdgeInsets.all(12),
      decoration: BoxDecoration(
        color: theme.colorScheme.errorContainer,
        borderRadius: BorderRadius.circular(12),
      ),
      child: Row(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Icon(
            Icons.error_outline_rounded,
            size: 20,
            color: theme.colorScheme.onErrorContainer,
          ),
          const SizedBox(width: 8),
          Expanded(
            child: Text(
              message,
              style: theme.textTheme.bodySmall?.copyWith(
                color: theme.colorScheme.onErrorContainer,
                height: 1.6,
              ),
            ),
          ),
        ],
      ),
    );
  }
}
