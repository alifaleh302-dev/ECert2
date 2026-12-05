# ECert Mobile (Flutter)

تطبيق الطالب لـ ECert: عربي أولاً، RTL بالكامل، Material 3، Android وiOS.
يستهلك واجهة JSON الموثقة في [`docs/MOBILE-API.md`](../docs/MOBILE-API.md)
وفق خطة [`docs/MOBILE-APP.md`](../docs/MOBILE-APP.md). لا يعتمد التطبيق على
Razor أو الكوكيز، ولا يغيّر أي شيء في الواجهة الويب.

## التشغيل

```bash
cd mobile
flutter pub get

# Android emulator: 10.0.2.2 هو localhost الخاص بالجهاز المضيف.
flutter run

# عنوان API مخصص (جهاز حقيقي أو خادم آخر)
flutter run --dart-define=API_BASE_URL=https://api.example.com

# iOS simulator يستخدم localhost بدلاً من 10.0.2.2
flutter run --dart-define=API_BASE_URL=http://localhost:5000
```

- الافتراضي: `http://10.0.2.2:5000` (مناسب لمحاكي Android فقط).
- مهلة الطلبات: 20 ثانية. حجم الصفحة: 20.
- نسخة الإنتاج يجب أن تستخدم HTTPS.
- الاتصال النصي (HTTP) مسموح فقط لـ `10.0.2.2` و`localhost` و`127.0.0.1`
  عبر `android/app/src/main/res/xml/network_security_config.xml`،
  واستثناءات ATS في `ios/Runner/Info.plist`.

## البناء والفحص

```bash
flutter analyze
flutter test
```

> بيئة هذا المستودع لا تحتوي على Android SDK، لذلك لم يُبنَ APK هنا.
> على جهاز به Android SDK: `flutter build apk --release`.
> على macOS مع Xcode: `flutter build ios --release`.

## البنية

```
lib/
  main.dart                 تشغيل التطبيق + تهيئة تنسيق التواريخ العربية
  app.dart                  MaterialApp.router، RTL، الثيم، التعريب
  routing/app_router.dart   go_router + حماية مسارات البوابة
  widgets/app_shell.dart    BottomNavigation: الرئيسية/الدورات/البوابة/المزيد
  core/
    config/                 AppConfig (API_BASE_URL، المهلة، اسم التطبيق)
    api/                    ApiClient، غلاف ApiResponse، ApiException عربية
    storage/                تخزين آمن للرموز + كاش SharedPreferences
    theme/                  ألوان من /public/home مع بدائل آمنة + الثيم
    utils/                  JSON helpers، Formatters، media URLs
    widgets/                Loading/Empty/Error/Offline/AsyncStateView
  models/                   site, course, content, portal, auth, home
  data/                     Home/Portal/Auth repositories فوق ApiClient
  features/
    home/                   الرئيسية + hero/stats/categories/courses/news/contact
    courses/                القائمة + البحث + الفلترة + التفاصيل والدفعات
    auth/                   OTP، كلمة المرور، تعيين كلمة المرور الأولى
    portal/                 اللوحة، الدورات، الشهادات، المدفوعات، الإشعارات، الملف
    verify/                 التحقق العام من شهادة
    settings/               عنوان API، عن التطبيق، مسح الكاش، الجلسة
test/
  unit/                     تحليل JSON، خرائط الأخطاء، سلوك تجديد الرمز
  widget/                   بطاقة الدورة، حالات فارغ/خطأ/تحميل، إقلاع التطبيق
```

### الحالة (Riverpod 3)

- `authControllerProvider`: جلسة، استعادة الرموز، خروج، رد فعل على 401.
- `homeControllerProvider`: تحميل الرئيسية + كاش آخر نسخة ناجحة + وضع offline.
- `coursesControllerProvider` + `courseFilterProvider`: بحث/فئة/ترقيم صفحات.
- `portal*Provider`: بيانات البوابة مع Pull-to-refresh.
- `appPaletteProvider`: ألوان الثيم المستلمة من الخادم.

## المصادقة

- OTP عبر `/api/portal/auth/request-code` ثم `verify-code`.
- كلمة المرور عبر `login`، مع تحويل تلقائي إلى OTP عند
  `requiresPasswordSetup`.
- تعيين كلمة المرور الأولى عبر `set-password` باستخدام
  `passwordSetupToken` (8 أحرف على الأقل، حرف ورقم).
- الرموز تُحفظ في `flutter_secure_storage` فقط، ولا تُحفظ كلمة المرور.
- `Authorization: Bearer` على كل طلب محمي.
- عند `401`: تجديد واحد لرمز التجديد (single-flight) ثم إعادة الطلب مرة واحدة.
  إذا فشل التجديد أو بقي الرد 401 تُمسح الجلسة ويُعاد المستخدم للدخول.

## الخط العربي

خط **Tajawal** مضمّن محلياً في `assets/fonts/` (Regular/Medium/Bold/ExtraBold)
مع ترخيص SIL OFL في `assets/fonts/OFL.txt`. لا يعتمد التطبيق على Google Fonts
أو تنزيل خطوط وقت التشغيل.

## التعامل مع الأخطاء والحالات

- كل استجابة تُفكّ من غلاف `{ success, message, data }`.
- `ApiException` يحمل نوعاً (network/timeout/unauthorized/forbidden/notFound/
  unavailable/rateLimited/server/business) ورسالة عربية جاهزة للعرض.
- `404/405/501` بدون غلاف تعني أن المسار غير منشور بعد → تظهر شاشة
  **«غير متاح بعد»** بدل اختراع بيانات.
- الرئيسية تحتفظ بآخر payload ناجح في `SharedPreferences` وتعرضه مع شريط
  «لا يوجد اتصال» عند فشل الشبكة.
- كل شاشة بيانات فيها Loading / Empty / Error / Retry وPull-to-refresh.

## الفجوات المعروفة

- التسجيل في الدورات من التطبيق غير منفّذ (زر معطّل مع توضيح)، بانتظار
  واجهة التسجيل العامة في العقد.
- مسح QR بالكاميرا غير منفّذ؛ يمكن لصق رابط التحقق الموقّع كاملاً، أو فتح
  التحقق من قائمة شهادات الطالب (يحمل التطبيق `sig` تلقائياً). الرقم وحده
  يعيد `400` لأن الخادم لا يقبل التحقق غير الموقّع.
- تعليم الإشعارات كمقروءة، ودفع الإشعارات (Push) غير منفّذين بعد.
- الثيم يُحدَّث عند فتح الرئيسية (أول تبويب افتراضي)؛ فتح رابط عميق مباشرة
  إلى تبويب آخر قد يُبقي ألوان البدائل حتى تُفتح الرئيسية.
- لا يوجد بناء APK/iOS في هذه البيئة (لا Android SDK ولا Xcode).
