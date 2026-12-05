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

### الموجة 2 — المتبقي

- **EF Core Migrations:** استبدال `EnsureCreated` بخط أساس `InitialCreate` + `Database.MigrateAsync()`.
- **التخزين المؤقت:** سياسات `OutputCache` للصفحات العامة مع إبطال بالوسم عند تعديل المحتوى.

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

### المتبقي بعد الموجة 4

- استكمال الموجة 2: EF Core Migrations و`OutputCache` للصفحات العامة (يحتاج الأول
  خط أساس للقواعد القائمة، ويحتاج الثاني معالجة nonce حتى لا تُخزّن صفحات المصادقة).
- **تسجيل الدورات من التطبيق:** يحتاج عقد `POST /api/v1/public/applications` مع
  Turnstile للجوال أو بديل OTP، وإعادة استخدام `EnrollmentWorkflowService`.
- **التحقق من الشهادات:** يتم حالياً برابط QR الموقّع أو من قائمة شهادات الطالب؛
  مسح QR بالكاميرا داخل التطبيق لم يُنفّذ بعد.
- **الإشعارات:** Push وتسجيل الأجهزة وتعليم الإشعارات كمقروءة من التطبيق.

## 4. قرارات معمارية

| القرار | السبب |
|---|---|
| البقاء على EF Core 9 + Pomelo 9 | لا يوجد إصدار Pomelo متوافق مع EF Core 10/11 وقت التنفيذ. |
| عدم الترقية إلى xunit v3 الآن | يتطلب تغييرات واسعة في `IAsyncLifetime` وfixtures؛ العائد لا يبرر المخاطرة. |
| ترقيات آمنة فقط | Test SDK 18، QRCoder/BCrypt patch، دون تغيير SkiaSharp (تغييرات API). |
| EF Migrations بدل `EnsureCreated` | لا توجد قاعدة إنتاج؛ الآن أفضل وقت لتثبيت خط أساس قابل للتطور. |
| عدم إضافة `LICENSE` تلقائياً | قرار قانوني يحتاج صاحب المستودع. |

## 5. معايير القبول لكل وكيل

1. بناء ناجح دون أخطاء.
2. المجموعة الكاملة خضراء (506 اختباراً).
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
