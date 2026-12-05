# خطة تحسين منصة ECert — البرنامج الهندسي

> هذا المستند يوثّق نطاق التحسينات، أولوياتها، قراراتها المعمارية، وطريقة تنفيذها
> على موجات متوازية. المرجع الأعلى للثوابت يبقى `AGENTS.md`.

## 1. خط الأساس (Baseline)

| البند | القيمة |
|---|---|
| الفرع | `main` عند `f4d9869` |
| البناء | `dotnet build ECert.slnx` — 0 أخطاء، 34 تحذيراً |
| الاختبارات | `dotnet test ECert.slnx` — **506/506 ناجح** |
| قاعدة البيانات | MySQL 8، مستخدم اختبار `ecert` |
| الحزم | لا حزم مصابة (NuGet audit) |

## 2. الأولويات المعتمدة

1. **الأمان** — تحقق إعدادات الإقلاع، رؤوس الأمان، عقد أخطاء API، OpenAPI.
2. **الأداء** — ترقيم صفحات من جهة الخادم، `AsNoTracking`/`AsSplitQuery`، إزالة السقوف الصامتة.
3. **المعمارية** — خط أساس EF Core Migrations، إصدار مخطط، وتفكيك تدريجي للوحدات الضخمة.
4. **جودة التسليم** — CI، فحوصات الجودة، توثيق المساهمة.

## 3. الموجات والملكية

### الموجة 1 (متوازية)

| الوكيل | النطاق | المخرجات |
|---|---|---|
| `agent/ci` | `.github/**`، `global.json`، `Directory.Build.props`، `.editorconfig`، `.gitattributes`، `SECURITY.md`، `CONTRIBUTING.md`، شارة README | CI + CodeQL + Dependency Review + Dependabot |
| `agent/sec` | `Program.cs`، `appsettings*.json`، `Controllers/Api/**`، `Filters/**`، `Services/Options/**`، `ECert.csproj` | تحقق إعدادات، رؤوس أمان، ProblemDetails/OpenAPI، حماية CSRF للـAPI |
| `agent/perf` | قوائم الطلبات/الدفعات/المحتوى/الاستردادات/الصندوق/التدقيق/الأقساط/المصروفات | `PagedResult<T>` + `_Pagination` + استعلامات مُحسّنة |
| `agent/test` | `ECert.Tests/Infrastructure/**`، `ECert.Tests.csproj`، سكربتات، اختبارات تزامن | Test SDK 18، تغطية، سكربتات تشغيل، اختبارات سباقات |

**قاعدة التعارض:** لكل وكيل ملكية ملفات صريحة. الملفات المشتركة (`Program.cs`، `*.csproj`،
`AGENTS.md`) يملكها وكيل واحد في الموجة. الدمج والتحقق النهائي مسؤولية الوكيل الرئيسي.

**قاعدة الاختبارات:** تشغيل المجموعة الكاملة يتم حصرياً تحت
`flock /workspace/.test.lock`، لأن الاختبارات تتشارك خادم MySQL.

### الموجة 2 — المنجز

- **تسلسل الأرقام:** `NumberSequenceService` يخصّص أرقام الطلب/التسجيل/الطالب من صف عدّاد
  واحد `(Name, Year)` داخل معاملة `READ COMMITTED`، مع بذر كسول من أعلى رقم موجود. أُزيلت
  مولّدات `max+1` من مسارات الترحيل أيضاً، فلا تتجاوز الأرقام المُولّدة العدّاد.
- **الفهارس:** فهارس مركّبة تطابق `WHERE`/`ORDER BY` لشاشات الترقيم (الطلبات، الطلاب،
  الدفعات، المالية، المحتوى، التدقيق)، مع تضييق أعمدة الحالة النصية إلى `VARCHAR` قبل الفهرسة.
- **CSP:** `script-src` بغير `'unsafe-inline'`؛ nonce لكل استجابة، وتحويل كل معالجات الأحداث
  الداخلية إلى مستمعات `data-*` في `wwwroot/js/csp-handlers.js`.
- **الرصد:** Serilog (JSON في الإنتاج)، `X-Correlation-ID` آمن، سجل طلبات بلا بيانات حساسة،
  و`/health/ready` منفصل عن `/health`، مع `traceId` في أخطاء API.

### الموجة 3 — المنجز

- **تفكيك الطلبات:** `ApplicationsController` من 1,210 إلى 675 سطراً، مع
  `ApplicationsQueryService` و`ApplicationsImportService` و`ApplicationsExportService`
  و`ApplicationsBulkDecisionService`؛ بقيت المسارات والصلاحيات والتحويلات كما هي.
- **تفكيك بوابة الطالب:** `StudentPortalController` من 930 إلى 554 سطراً، مع
  `StudentProfileService` و`StudentContactChangeService` و`StudentPasswordChangeService`؛
  بقيت رموز OTP والتدقيق وإشعارات الأمان ورسائل التحقق كما هي.
- **تفكيك المحتوى:** `ContentController` من 825 إلى 598 سطراً، مع
  `ContentWorkflowService` و`ContentCategoryService` و`ContentTaxonomyService`؛ بقيت
  انتقالات الحالة وسجلات التدقيق والتحويلات كما هي.
- **SEO:** `sitemap.xml` و`robots.txt` ديناميكيان من المحتوى المنشور، مع JSON-LD لـ
  `EducationalOrganization` و`Course` و`BreadcrumbList`، وحماية `sameAs` من مخططات غير HTTP(S).
- **تفكيك الدورات:** `CoursesManageController` من 808 إلى 260 سطراً، مع
  `CoursesManageQueryService` و`CourseImportService` و`CourseExportService`
  و`CourseCommandService`، وإبقاء الاستيراد/التصدير والتحقق والتدقيق كما هي.
- **تفكيك الشهادات:** `CertificatesController` من 848 إلى 653 سطراً، مع
  `CertificateQueryService` و`CertificateExportService` لقوائم الشهادات وتصدير
  Excel/PDF؛ بقيت مسارات التحقق العام والتوقيع وTurnstile وحدّ المعدل دون تغيير.
- **إزالة التكرار:** `StudentMergeChain` مشترك بين `StudentPortalService` و
  `StudentDirectoryService`، مع الحفاظ على فرق السلوك بين البحث والتسجيل.
- **الإتاحة:** رابط تخطي، `<main>` واحد، تسميات حقول البحث، `<caption>`/`scope` للجداول،
  ومناطق `aria-live` لأخطاء النماذج في صفحات الإدارة والعامة التي شملها التدقيق.
- **الاختبارات:** 547/547 ناجح (506 خط أساس + 41 اختباراً جديداً).

### الموجة 4 — المنجز

- **API للموبايل:** عقد ثابت في `docs/MOBILE-API.md`، مع
  `/api/v1/public/*` للرئيسية والفئات والدورات والأخبار والتحقق من الشهادات.
- **مصادقة Bearer:** `StudentAccessTokenService` و`StudentBearerAuthenticationHandler`
  برموز مشفّرة عبر Data Protection، صلاحية 30 دقيقة، وإعادة فحص حالة الطالب وكلمة
  المرور في كل طلب. بوابة الطالب تقبل الكوكي أو Bearer دون تغيير مسارات الويب.
- **تجديد الجلسة:** تدوير رمز التجديد عند كل استخدام، وإرجاع access token جديد من
  `login` و`verify-code` و`set-password` و`refresh`.
- **تطبيق Flutter:** `mobile/` بواجهة عربية RTL، Riverpod 3، go_router، تخزين آمن
  للرموز، تجديد تلقائي عند 401، كاش رئيسية للعمل دون اتصال، وشاشات الرئيسية
  والدورات والدخول والبوابة والتحقق والإعدادات.
- **الاختبارات:** 556/556 للخلفية (9 اختبارات API جديدة)، و36 اختبار Flutter ناجح،
  و`flutter analyze` و`dotnet format` بلا ملاحظات.

### الموجة 5 — المنجز

- **تسجيل الطالب من التطبيق:** `GET /api/portal/registration/{courseId}` يعيد الدفعات
  المفتوحة وأعلام الحقول الناقصة، و`POST /api/portal/applications` ينشئ الطلب. المسار
  محمي بـBearer للطالب المسجّل فقط، ويعيد استخدام `StudentPortalRegistrationService`
  و`EnrollmentWorkflowService` بدل تكرار منطق التسجيل.
- **الهوية من الجلسة:** لا يُقبل اسم/هاتف/بريد من جسم الطلب؛ تُقرأ من `Student`،
  ولا تُكتب إلا الحقول الناقصة التي يملأها الطالب. الطلب المكرر يعيد `409`.
- **حماية النطاق:** أصبح `StudentPortalRegistrationService` يرفض الدورات غير المعلنة
  للتسجيل في الويب والتطبيق معاً.
- **Flutter:** نماذج وطبقة بيانات للتسجيل، شاشة `enrollment/` مع اختيار الدفعة،
  البيانات المحفوظة، الحقول الناقصة، رسوم الشهادة، الموافقة، وإيصال الطلب.
  زر التسجيل في تفاصيل الدورة يعيد الطالب إلى شاشة التسجيل بعد الدخول.
- **الاختبارات:** 557/557 للخلفية (اختبار API جديد للتسجيل والمصادقة والتكرار)،
  و41 اختبار Flutter ناجح، و`flutter analyze` بلا ملاحظات.

### الموجة 6 — المنجز

- **EF Core Migrations:** خط أساس `InitialCreate` في `ECert/Data/Migrations`، واستخدام
  `Database.MigrateAsync()` للقواعد الفارغة. القواعد القديمة تُرقّى بالخدمات idempotent
  ثم تُسجّل خط الأساس وتطبّق أي migrations لاحقة، فلا تحتاج إعادة إنشاء.
- **OutputCache للصفحات العامة:** سياسة `public-page` تخزّن الصفحة الرئيسية وقوائم
  الدورات/المحتوى وتفاصيلها خمس دقائق، وتستثني أي طلب يحمل كوكي طالب/إدارة/TempData.
  الإبطال بالوسم (`public-home`, `public-courses`, `public-posts`) عبر
  `PublicCacheInvalidationInterceptor` عند أي كتابة EF.
- **CSP مع الكاش:** نُقل سكربت `pwa-standalone` إلى ملف خارجي، وأُزيل nonce من ترويسة
  CSP للصفحات المخزّنة فقط، مع إبقاء nonce للصفحات غير المخزّنة (تسجيل الدخول والإدارة).
- **QR داخل التطبيق:** زر «مسح رمز QR» في شاشة التحقق يفتح كاميرا `mobile_scanner`،
  يستخرج الرقم والتوقيع من رابط QR، ثم يبدأ التحقق. أُضيفت صلاحية الكاميرا لأندرويد وiOS.
- **الاختبارات:** 561/561 للخلفية (3 اختبارات كاش + اختبار CSP + تحديث اختبار الترقية القديمة)،
  و45 اختبار Flutter ناجح (4 لمحلل رابط QR)، و`flutter analyze` بلا ملاحظات.

### الموجة 7 — المنجز

- **تخزين الأجهزة:** جدول `StudentPushDevices` بمعرّف Firebase Installation ID فريد،
  ونقل السجل إلى الحساب الجديد إذا سجّل الجهاز نفسه، وحذفه عند تسجيل الخروج.
- **إرسال Push:** `FirebasePushNotificationSender` عبر Firebase Admin HTTP v1 مع
  `Fids`، وتعليم `InAppNotification.PushSentAt` مرة واحدة لكل حدث، واحترام تفضيل
  قناة `Push` (الأنواع الأمنية لا تُكتم).
- **API:** `POST/DELETE /api/portal/push-devices` بـBearer، مع تحقق من المنصة وطول
  المعرّف، وسياسة `portal-push-devices` (30/دقيقة).
- **Flutter:** `firebase_core` و`firebase_messaging`، تسجيل FID بعد الدخول وحذفه عند
  الخروج، عرض إشعارات المقدمة كـSnackBar، وفتح `data.url` عند النقر. إعدادات Firebase
  تُمرّر بـ`--dart-define`، وأُضيفت قناة أندرويد `ecert_default` وصلاحية
  `POST_NOTIFICATIONS` و`remote-notification` و`aps-environment` لـiOS.
- **الاختبارات:** 564/564 للخلفية (تسجيل الأجهزة، إرسال Push مرة واحدة، وتحديث اختبار الترقية)،
  و48 اختبار Flutter ناجح (3 لعقد Push)، و`flutter analyze` بلا ملاحظات.

### المتبقي بعد الموجة 7

- **تشغيل Push فعلياً:** يحتاج مفاتيح Firebase/APNs واختباراً على جهاز حقيقي؛
  لا يوجد Android SDK في بيئة التطوير هذه.
- **توسيع الكاش:** قياس نسبة الإصابة في الإنتاج قبل زيادة المدة أو إضافة صفحات أخرى.

## 4. قرارات معمارية

| القرار | السبب |
|---|---|
| البقاء على EF Core 9 + Pomelo 9 | لا يوجد إصدار Pomelo متوافق مع EF Core 10/11 وقت التنفيذ. |
| عدم الترقية إلى xunit v3 الآن | يتطلب تغييرات واسعة في `IAsyncLifetime` وfixtures؛ العائد لا يبرر المخاطرة. |
| ترقيات آمنة فقط | Test SDK 18، QRCoder/BCrypt patch، دون تغيير SkiaSharp (تغييرات API). |
| EF Migrations بدل `EnsureCreated` | خط أساس `InitialCreate` + `MigrateAsync`، مع مسار baseline للقواعد القديمة. |
| عدم إضافة `LICENSE` تلقائياً | قرار قانوني يحتاج صاحب المستودع. |

## 5. معايير القبول لكل وكيل

1. بناء ناجح دون أخطاء.
2. المجموعة الكاملة خضراء (564 اختباراً للخلفية و48 لـFlutter).
3. لا تغيير في العقود العامة (مسارات، صلاحيات، انتقالات الحالة) خارج النطاق.
4. لا أسرار جديدة، ولا ملفات build أو مخرجات في Git.
5. تقرير نهائي: الفرع، SHA، الملفات، الأوامر والنتائج، المخاطر، المتابعات.

## 6. سجل التنفيذ

| التاريخ | الحدث |
|---|---|
| 2026-12-04 | استنساخ المشروع، تثبيت .NET 10.0.404 وMySQL 8، خط أساس أخضر 471/471. |
| 2026-12-04 | اعتماد الأولويات: أمان، أداء، معمارية. |
| 2026-12-04 | إطلاق وكلاء الموجة 1: CI، SEC، PERF (ثم TEST). |
| 2026-12-04 | الموجة 2: تسلسل أرقام موحّد، فهارس ترقيم، CSP بـnonce، ورصد/جاهزية. المجموعة الكاملة 506/506. |
| 2026-12-05 | الموجة 3: تفكيك الطلبات/البوابة/المحتوى/الدورات/الشهادات، توحيد سلسلة الدمج، SEO ديناميكي، وإتاحة. المجموعة الكاملة 547/547، وفحص التنسيق أخضر. |
| 2026-12-05 | الموجة 4: API الموبايل v1، مصادقة Bearer، تدوير التجديد، وتطبيق Flutter عربي RTL. الخلفية 556/556، Flutter 36/36، والتحليل والتنسيق أخضر. |
| 2026-12-05 | الموجة 5: تسجيل الطالب من التطبيق عبر `/api/portal/registration` و`/api/portal/applications`، شاشة Flutter، وحماية الدورات غير المعلنة. الخلفية 557/557، Flutter 41/41، والتحليل أخضر. |
| 2026-12-05 | الموجة 6: EF Core Migrations مع baseline للقواعد القديمة، OutputCache للصفحات العامة مع إبطال بالوسم، ومسح QR داخل التطبيق. الخلفية 561/561، Flutter 45/45، والتحليل أخضر. |
| 2026-12-05 | الموجة 7: إشعارات Push عبر Firebase FID، تسجيل الأجهزة وحذفها، تفضيل قناة Push، وتكامل Flutter. الخلفية 564/564، Flutter 48/48، والتحليل أخضر. |
