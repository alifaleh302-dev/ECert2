import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/api/api_exception.dart';
import '../../models/auth_models.dart';
import 'auth_controller.dart';

enum _LoginMode { otp, password }

class LoginScreen extends ConsumerStatefulWidget {
  const LoginScreen({super.key, this.from});

  final String? from;

  @override
  ConsumerState<LoginScreen> createState() => _LoginScreenState();
}

class _LoginScreenState extends ConsumerState<LoginScreen> {
  final TextEditingController _identifier = TextEditingController();
  final TextEditingController _password = TextEditingController();
  final TextEditingController _code = TextEditingController();
  final TextEditingController _newPassword = TextEditingController();
  final TextEditingController _confirmPassword = TextEditingController();

  _LoginMode _mode = _LoginMode.otp;
  OtpChallenge? _challenge;
  String? _setupToken;
  bool _busy = false;
  bool _obscure = true;
  String? _error;

  String get _target {
    final from = widget.from;
    if (from != null &&
        from.startsWith('/') &&
        !from.startsWith('//') &&
        !from.startsWith('/login')) {
      return from;
    }
    return '/portal';
  }

  @override
  void dispose() {
    _identifier.dispose();
    _password.dispose();
    _code.dispose();
    _newPassword.dispose();
    _confirmPassword.dispose();
    super.dispose();
  }

  Future<void> _run(Future<void> Function() action) async {
    if (_busy) return;
    setState(() {
      _busy = true;
      _error = null;
    });
    try {
      await action();
    } on ApiException catch (error) {
      if (mounted) setState(() => _error = error.message);
    } catch (_) {
      if (mounted) setState(() => _error = 'حدث خطأ غير متوقع. أعد المحاولة.');
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  Future<void> _requestCode() {
    final identifier = _identifier.text.trim();
    if (identifier.isEmpty) {
      setState(() => _error = 'أدخل رقم الهاتف أو البريد الإلكتروني.');
      return Future<void>.value();
    }
    return _run(() async {
      final challenge = await ref
          .read(authControllerProvider.notifier)
          .requestCode(identifier);
      if (!mounted) return;
      setState(() {
        _challenge = challenge;
        _code.clear();
      });
    });
  }

  Future<void> _verifyCode() {
    final challenge = _challenge;
    if (challenge == null) return Future<void>.value();
    final code = _code.text.trim();
    if (code.length < 4) {
      setState(() => _error = 'أدخل رمز التحقق المرسل إليك.');
      return Future<void>.value();
    }
    return _run(() async {
      final result = await ref
          .read(authControllerProvider.notifier)
          .verifyCode(token: challenge.token, code: code);
      if (!mounted) return;
      if (result.requiresPasswordSetup) {
        final token = result.passwordSetupToken;
        if (token == null) {
          setState(() => _error = 'انتهت صلاحية التحقق. أعد طلب رمز جديد.');
          return;
        }
        setState(() => _setupToken = token);
        return;
      }
      if (result.tokens == null) {
        setState(() => _error = 'لم يكتمل تسجيل الدخول. أعد المحاولة.');
        return;
      }
      context.go(_target);
    });
  }

  Future<void> _passwordLogin() {
    final identifier = _identifier.text.trim();
    final password = _password.text;
    if (identifier.isEmpty || password.isEmpty) {
      setState(() => _error = 'أدخل رقم الهاتف أو البريد وكلمة المرور.');
      return Future<void>.value();
    }
    return _run(() async {
      final result = await ref
          .read(authControllerProvider.notifier)
          .signInWithPassword(identifier: identifier, password: password);
      if (!mounted) return;
      if (result.requiresPasswordSetup) {
        setState(() {
          _mode = _LoginMode.otp;
          _error = 'هذا الحساب يحتاج تفعيلاً برمز التحقق أولاً.';
        });
        return;
      }
      if (result.tokens == null) {
        setState(() => _error = 'لم يكتمل تسجيل الدخول. أعد المحاولة.');
        return;
      }
      context.go(_target);
    });
  }

  Future<void> _completeSetup() {
    final token = _setupToken;
    if (token == null) return Future<void>.value();
    final password = _newPassword.text;
    final confirm = _confirmPassword.text;
    final policyError = _validatePassword(password, confirm);
    if (policyError != null) {
      setState(() => _error = policyError);
      return Future<void>.value();
    }
    return _run(() async {
      final result = await ref
          .read(authControllerProvider.notifier)
          .completePasswordSetup(
            token: token,
            password: password,
            confirmPassword: confirm,
          );
      if (!mounted) return;
      if (result.tokens == null) {
        setState(() => _error = 'تعذر إكمال تعيين كلمة المرور. أعد المحاولة.');
        return;
      }
      context.go(_target);
    });
  }

  String? _validatePassword(String password, String confirm) {
    if (password.length < 8) {
      return 'كلمة المرور يجب أن تكون 8 أحرف على الأقل.';
    }
    final hasLetter = RegExp('[A-Za-z]').hasMatch(password);
    final hasDigit = RegExp('[0-9]').hasMatch(password);
    if (!hasLetter || !hasDigit) {
      return 'كلمة المرور يجب أن تحتوي على حرف ورقم على الأقل.';
    }
    if (password != confirm) return 'كلمتا المرور غير متطابقتين.';
    return null;
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final isSetup = _setupToken != null;

    return Scaffold(
      appBar: AppBar(title: const Text('بوابة الطالب')),
      body: ListView(
        padding: const EdgeInsets.fromLTRB(20, 24, 20, 32),
        children: [
          Container(
            padding: const EdgeInsets.all(20),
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
                const Icon(
                  Icons.lock_person_outlined,
                  color: Colors.white,
                  size: 34,
                ),
                const SizedBox(height: 10),
                Text(
                  isSetup ? 'تعيين كلمة المرور' : 'تسجيل الدخول',
                  style: theme.textTheme.titleLarge?.copyWith(
                    color: Colors.white,
                    fontWeight: FontWeight.w800,
                  ),
                ),
                const SizedBox(height: 4),
                Text(
                  isSetup ? 'اختر كلمة مرور لحسابك لإكمال الدخول.' : 'استخدم رمز التحقق أو كلمة المرور للوصول إلى دوراتك وشهاداتك.',
                  style: theme.textTheme.bodySmall?.copyWith(
                    color: Colors.white.withValues(alpha: 0.9),
                    height: 1.6,
                  ),
                ),
              ],
            ),
          ),
          const SizedBox(height: 18),
          if (!isSetup)
            SegmentedButton<_LoginMode>(
              segments: const [
                ButtonSegment(
                  value: _LoginMode.otp,
                  label: Text('رمز التحقق'),
                  icon: Icon(Icons.sms_outlined),
                ),
                ButtonSegment(
                  value: _LoginMode.password,
                  label: Text('كلمة المرور'),
                  icon: Icon(Icons.password_rounded),
                ),
              ],
              selected: {_mode},
              onSelectionChanged: (selection) {
                setState(() {
                  _mode = selection.first;
                  _error = null;
                  _challenge = null;
                  _code.clear();
                });
              },
            ),
          const SizedBox(height: 18),
          if (_error != null) ...[
            _ErrorBanner(message: _error!),
            const SizedBox(height: 14),
          ],
          if (isSetup)
            ..._setupFields()
          else if (_mode == _LoginMode.otp)
            ..._otpFields()
          else
            ..._passwordFields(),
          const SizedBox(height: 22),
          Text(
            'باستخدامك البوابة فإنك توافق على سياسة الخصوصية الخاصة بالمركز. '
            'لا تُخزَّن كلمة المرور على الجهاز، وتُحفظ رموز الجلسة في التخزين الآمن فقط.',
            textAlign: TextAlign.center,
            style: theme.textTheme.labelSmall?.copyWith(
              color: const Color(0xFF94A3B8),
              height: 1.7,
            ),
          ),
        ],
      ),
    );
  }

  List<Widget> _otpFields() {
    final challenge = _challenge;
    if (challenge == null) {
      return [
        TextField(
          controller: _identifier,
          keyboardType: TextInputType.emailAddress,
          textInputAction: TextInputAction.done,
          autofillHints: const [
            AutofillHints.username,
            AutofillHints.telephoneNumber,
          ],
          decoration: const InputDecoration(
            labelText: 'رقم الهاتف أو البريد الإلكتروني',
            prefixIcon: Icon(Icons.person_outline_rounded),
          ),
        ),
        const SizedBox(height: 16),
        FilledButton(
          onPressed: _busy ? null : _requestCode,
          child: _busy
              ? const _ButtonSpinner()
              : const Text('إرسال رمز التحقق'),
        ),
      ];
    }

    final destination = challenge.maskedDestination ?? _identifier.text.trim();
    return [
      Container(
        padding: const EdgeInsets.all(14),
        decoration: BoxDecoration(
          color: const Color(0xFFEFF6FF),
          borderRadius: BorderRadius.circular(14),
        ),
        child: Row(
          children: [
            const Icon(Icons.mark_email_read_outlined, size: 20),
            const SizedBox(width: 8),
            Expanded(
              child: Text(
                'أُرسل رمز التحقق عبر ${challenge.channelLabel} إلى $destination',
                style: Theme.of(context).textTheme.bodySmall
                    ?.copyWith(color: const Color(0xFF1E3A8A), height: 1.6),
              ),
            ),
          ],
        ),
      ),
      const SizedBox(height: 14),
      TextField(
        controller: _code,
        keyboardType: TextInputType.number,
        textInputAction: TextInputAction.done,
        onSubmitted: (_) => _verifyCode(),
        decoration: const InputDecoration(
          labelText: 'رمز التحقق',
          prefixIcon: Icon(Icons.pin_outlined),
        ),
      ),
      const SizedBox(height: 16),
      FilledButton(
        onPressed: _busy ? null : _verifyCode,
        child: _busy ? const _ButtonSpinner() : const Text('تحقق ودخول'),
      ),
      const SizedBox(height: 8),
      Row(
        children: [
          Expanded(
            child: TextButton(
              onPressed: _busy ? null : _requestCode,
              child: const Text('إعادة إرسال الرمز'),
            ),
          ),
          Expanded(
            child: TextButton(
              onPressed: _busy
                  ? null
                  : () => setState(() {
                      _challenge = null;
                      _code.clear();
                      _error = null;
                    }),
              child: const Text('تغيير البيانات'),
            ),
          ),
        ],
      ),
    ];
  }

  List<Widget> _passwordFields() {
    return [
      TextField(
        controller: _identifier,
        keyboardType: TextInputType.emailAddress,
        textInputAction: TextInputAction.next,
        autofillHints: const [AutofillHints.username],
        decoration: const InputDecoration(
          labelText: 'رقم الهاتف أو البريد الإلكتروني',
          prefixIcon: Icon(Icons.person_outline_rounded),
        ),
      ),
      const SizedBox(height: 14),
      TextField(
        controller: _password,
        obscureText: _obscure,
        textInputAction: TextInputAction.done,
        onSubmitted: (_) => _passwordLogin(),
        autofillHints: const [AutofillHints.password],
        decoration: InputDecoration(
          labelText: 'كلمة المرور',
          prefixIcon: const Icon(Icons.lock_outline_rounded),
          suffixIcon: IconButton(
            tooltip: _obscure ? 'إظهار كلمة المرور' : 'إخفاء كلمة المرور',
            icon: Icon(
              _obscure
                  ? Icons.visibility_outlined
                  : Icons.visibility_off_outlined,
            ),
            onPressed: () => setState(() => _obscure = !_obscure),
          ),
        ),
      ),
      const SizedBox(height: 16),
      FilledButton(
        onPressed: _busy ? null : _passwordLogin,
        child: _busy ? const _ButtonSpinner() : const Text('دخول'),
      ),
      const SizedBox(height: 10),
      Text(
        'إن كانت هذه أول مرة لك، استخدم «رمز التحقق» لتفعيل الحساب وتعيين كلمة المرور.',
        textAlign: TextAlign.center,
        style: Theme.of(context).textTheme.labelSmall
            ?.copyWith(color: const Color(0xFF64748B), height: 1.6),
      ),
    ];
  }

  List<Widget> _setupFields() {
    return [
      TextField(
        controller: _newPassword,
        obscureText: _obscure,
        textInputAction: TextInputAction.next,
        decoration: InputDecoration(
          labelText: 'كلمة المرور الجديدة',
          prefixIcon: const Icon(Icons.lock_outline_rounded),
          suffixIcon: IconButton(
            tooltip: _obscure ? 'إظهار كلمة المرور' : 'إخفاء كلمة المرور',
            icon: Icon(
              _obscure
                  ? Icons.visibility_outlined
                  : Icons.visibility_off_outlined,
            ),
            onPressed: () => setState(() => _obscure = !_obscure),
          ),
        ),
      ),
      const SizedBox(height: 14),
      TextField(
        controller: _confirmPassword,
        obscureText: _obscure,
        textInputAction: TextInputAction.done,
        onSubmitted: (_) => _completeSetup(),
        decoration: const InputDecoration(
          labelText: 'تأكيد كلمة المرور',
          prefixIcon: Icon(Icons.lock_reset_rounded),
        ),
      ),
      const SizedBox(height: 8),
      Text(
        '8 أحرف على الأقل، وتحتوي على حرف ورقم.',
        style: Theme.of(context).textTheme.labelSmall
            ?.copyWith(color: const Color(0xFF64748B)),
      ),
      const SizedBox(height: 16),
      FilledButton(
        onPressed: _busy ? null : _completeSetup,
        child: _busy ? const _ButtonSpinner() : const Text('حفظ ودخول'),
      ),
    ];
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

class _ButtonSpinner extends StatelessWidget {
  const _ButtonSpinner();

  @override
  Widget build(BuildContext context) {
    return const SizedBox(
      width: 20,
      height: 20,
      child: CircularProgressIndicator(strokeWidth: 2.4, color: Colors.white),
    );
  }
}
