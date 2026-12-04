# سياسة الأمان — Security Policy

## الإصدارات المدعومة — Supported Versions

نحن ندعم أحدث إصدار على فرع `main` فقط. الفروع القديمة لا تتلقى إصلاحات أمنية.

We support only the latest release on the `main` branch. Older branches do not receive security fixes.

| الإصدار / Version | مدعوم / Supported |
|-------------------|:-----------------:|
| `main` (أحدث إصدار) | ✅ |
| فروع أو نسخ أقدم | ❌ |

## الإبلاغ عن ثغرة — Reporting a Vulnerability

**لا تفتح Issue عاماً لثغرة أمنية.** استخدم الإبلاغ الخاص عبر GitHub:

1. افتح تبويب **Security** في المستودع.
2. اختر **Report a vulnerability** (GitHub Private Vulnerability Reporting).
3. قدّم وصفاً للثغرة، وخطوات إعادة الإنتاج، والأثر المتوقع، وأي إصدار/إعداد ذي صلة.

**Do not open a public issue for a security vulnerability.** Use GitHub's private
vulnerability reporting from the repository **Security** tab (**Report a vulnerability**).
Include a description, reproduction steps, expected impact, and any relevant version or
configuration details. Never include real production secrets or personal data in a report.

## النطاق — Scope

يشمل النطاق:

- كود التطبيق في `ECert/` (المصادقة، الصلاحيات، بوابة الطالب، الدفاتر المالية، الشهادات).
- مسارات التحقق العامة وتوقيع HMAC.
- إعدادات النشر في المستودع (Dockerfile، workflows، إعدادات البناء).
- تسريب الأسرار أو الاعتماديات غير الآمنة.

خارج النطاق: هجمات الحرمان من الخدمة على خوادم ليست تحت سيطرتنا، والثغرات في خدمات خارجية
مثل Cloudflare أو مزوّد الاستضافة، والنسخ المعدّلة خارج هذا المستودع.

Out of scope: denial-of-service against infrastructure we do not control, vulnerabilities in
third-party services, and modified copies of this repository hosted elsewhere.

## توقعات الاستجابة — Response Expectations

- إقرار باستلام التقرير خلال **5 أيام عمل**.
- تقييم أولي وتصنيف للخطورة خلال **10 أيام عمل**.
- إصلاح أو خطة تخفيف للإصدارات المدعومة حسب الخطورة، بالتنسيق معك قبل أي إفصاح عام.
- نطلب منك عدم الإفصاح العلني قبل نشر الإصلاح.

We aim to acknowledge reports within **5 business days** and provide an initial triage
within **10 business days**. Please practice coordinated disclosure and do not publish
details before a fix is released.

## شكر — Acknowledgements

نقدّر الإبلاغ المسؤول. سنذكر اسمك في ملاحظات الإصدار إن رغبت في ذلك.

We appreciate responsible disclosure and will credit reporters in release notes when requested.
