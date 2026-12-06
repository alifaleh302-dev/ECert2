# AGENTS.md — دليل الوكلاء لمستودع ECert

هذا الملف ذاكرة تشغيلية للوكيل. اقرأه قبل أي تعديل، وحدّثه فقط عند تغيّر
حقيقة معمارية أو أمر تشغيل أو قاعدة عمل. لا تنسخ README هنا.

## 1. نظرة عامة

- **ECert** نظام إدارة مراكز تدريب عربي بالكامل (RTL).
- **ASP.NET Core MVC** على **.NET 10** (`net10.0`)، مع **EF Core 9** و**Pomelo.EntityFrameworkCore.MySql**.
- **MySQL 8 / MariaDB** هي قاعدة البيانات الوحيدة المدعومة.
- الواجهة: Razor Views + Bootstrap 5 RTL + Bootstrap Icons. الاتجاه `dir="rtl"` افتراضي.
- المصادقة: كوكي إداري منفصل، وكوكي طالب منفصل (`StudentPortal`). لا كلمات مرور لبوابة الطالب؛ الدخول برمز OTP.
- الإدارة المالية مبنية على دفاتر (Ledgers) قابلة للتوفيق، لا على حقول أرصدة قابلة للتعديل.
- الشهادات والسندات لها تحقّق عام موقّع (HMAC) وQR/باركود.

## 2. أوامر البناء والتشغيل والاختبار

نفّذ من جذر المستودع:

```bash
# استعادة الحزم
dotnet restore ECert.slnx

# البناء
dotnet build ECert.slnx

# التشغيل المحلي (ينشئ المخطط والبيانات الأساسية عند أول إقلاع)
dotnet run --project ECert/ECert.csproj

# الاختبارات (تتطلب MySQL/MariaDB محلية)
dotnet test ECert.slnx
```

- المشروع الرئيسي: `ECert/ECert.csproj`.
- مشروع الاختبارات: `ECert.Tests/ECert.Tests.csproj`.
- ملف الحل: `ECert.slnx`.
- صحّة التطبيق: `GET /health`.
- استخدم EF Core Migrations لتغييرات النموذج. لا تعدّل migration مطبّقاً؛ أضف migration جديداً.

### متغيرات البيئة (أسماء فقط — لا تضع قيماً أو أسراراً هنا)

- `ConnectionStrings__MySqlConnection` أو `DATABASE_URL` — اتصال قاعدة البيانات.
- `CERT_HMAC_SECRET` — سر توقيع الشهادات/السندات. لا تغيّره بعد الإصدار.
- `PUBLIC_BASE_URL` — العنوان العام لروابط التحقق وQR.
- `ECERT_BOOTSTRAP_PASSWORD` — كلمة مرور حساب البذرة الأولية (تطوير فقط).
- `ECERT_RESET_ADMIN_PASSWORD` — إعادة تعيين مؤقتة لكلمة مرور `admin`.
- `TURNSTILE_SITE_KEY` / `TURNSTILE_SECRET_KEY` — Cloudflare Turnstile.
- `ASPNETCORE_ENVIRONMENT` — `Development` أو `Production`.
- `ASPNETCORE_HTTP_PORTS` / `PORT` — منفذ الاستماع.
- `Waha__Enabled` / `Waha__BaseUrl` / `Waha__ApiKey` / `Waha__Session` — قناة واتساب.
- `Institution__Name` — اسم المركز على السندات.
- اختبارات: `ECERT_TEST_MYSQL_SERVER`، `ECERT_TEST_MYSQL_PORT`، `ECERT_TEST_MYSQL_USER`، `ECERT_TEST_MYSQL_PASSWORD`.

## 3. خريطة المعمارية والمجلدات

```text
ECert/
├── Program.cs                 # DI، Middleware، إقلاع المخطط، ترتيب خدمات الترقية
├── Controllers/               # وحدات MVC الإدارية والعامة
│   └── Api/                   # واجهات JSON (منها بوابة الطالب)
├── Models/                    # كيانات EF + ثوابت الحالات (EnrollmentWorkflow.cs)
│   └── ViewModels/            # نماذج العرض
├── Data/
│   ├── ECertDbContext.cs      # DbSets والإعدادات والعلاقات
│   └── DbSeeder.cs            # البيانات الأساسية (SuperAdmin، فئات، دورات، ...)
├── Services/                  # منطق العمل، الأمان، المالية، الشهادات، ترقيات المخطط
│   └── Excel/                 # قراءة/كتابة/تطبيع أعمدة Excel العربية
├── Views/                     # Razor RTL
├── wwwroot/                   # CSS/JS/الصور/المكتبات/uploads وقت التشغيل
└── appsettings*.json          # إعدادات غير سرية؛ الأسرار عبر متغيرات البيئة

ECert.Tests/                   # اختبارات تكامل حقيقية عبر WebApplicationFactory
├── AppFixture.cs              # Fixture مشترك + AppCollection + خريطة الأقسام
└── Infrastructure/            # TestAppFactory، AppClient، CapturingStudentMessageSender
```

### المسؤوليات

- **Controllers**: استقبال HTTP، التحقق من الصلاحيات، استدعاء Services، إرجاع Views/JSON. لا تضع منطق دورة الحياة فيها.
- **Services**: منطق العمل والمعاملات. `EnrollmentWorkflowService` هو مالك دورة القبول، و`BatchCapacityService` هو المصدر الوحيد لحساب المقاعد.
- **Models**: الكيانات وثوابت الحالات. `EnrollmentWorkflow.cs` يحتوي `BatchStatuses` و`ApplicationStages` و`EnrollmentStatuses` و`PaymentPolicies`.
- **Data**: `ECertDbContext` يعرّف المخطط. `DbSeeder` يزرع البيانات الأساسية دون الكتابة فوق الموجود.
- **Views**: العرض فقط. إخفاء زر في الواجهة ليس حماية؛ الخادم يجب أن يرفض دائماً.

## 4. إقلاع المخطط وترتيب الترقيات

`Program.cs` هو نقطة الحقيقة لترتيب بدء التشغيل:

1. `Database.MigrateAsync()` لقاعدة فارغة، فيطبّق `Data/Migrations/InitialCreate`.
2. للقواعد القديمة التي لا تملك `__EFMigrationsHistory`: تُشغّل خدمات `*SchemaMigrationService` ثم تُسجّل خط الأساس `InitialCreate` وتطبّق أي migrations لاحقة.
3. إنشاء/التأكد من جدول `DataProtectionKeys`.
4. `DbSeeder.Seed` ثم `DbSeeder.SeedHomepageCms`.
5. فهارس ما بعد البذر: `InvoiceNumberIndexSchemaMigrationService` و`PerformanceIndexSchemaMigrationService`.

قواعد إلزامية عند إضافة عمود أو جدول:

- لأي تغيير في `ECertDbContext` أو الكيانات: أضف EF Core migration جديدة ولا تعدّل `InitialCreate` المطبّقة.
- خدمات `*SchemaMigrationService` باقية فقط للقواعد التي سبقت خط الأساس وللـbackfills؛ لا تستخدمها بدل migration لكيانات جديدة.
- شغّل migration إنشاء الأعمدة **قبل** أي استعلام يحمّل الكيان الذي يقرأ كل أعمدته. EF يختار كل الأعمدة، وخطأ الترتيب يظهر كـ `Unknown column ... in 'field list'`.
- الفهارس الفريدة تُضاف بعد البذر وبعد تنظيف/تضييق الأعمدة النصية.
- `SchemaUpgradeOrderTests` يحرس هذا الترتيب؛ لا تكسره.

### التخزين المؤقت للصفحات العامة

- `OutputCache` مسموح فقط لصفحات عامة بلا تخصيص: الرئيسية، قوائم الدورات/المحتوى، وتفاصيلها.
- الصفحات المخزّنة يجب ألا تحتوي سكربتات inline بغير nonce؛ استخدم ملفات JS خارجية.
  سياسة `public-page` تستثني أي طلب يحمل كوكي طالب/إدارة/TempData.
- أضف وسماً (`public-home`, `public-courses`, `public-posts`) لكل صفحة، ولا تعتمد على مدة الانتهاء وحدها.
- `PublicCacheInvalidationInterceptor` يبطل الوسوم بعد أي كتابة EF ناجحة. أي كيان جديد يؤثر في صفحة عامة يجب إضافته إلى `ResolveTags`.
- لا تخزّن صفحات البوابة أو الإدارة أو أي استجابة تعتمد على جلسة المستخدم.

## 5. دورة حياة الدفعة (Batch)

الحالات في `BatchStatuses`:

`Draft → Published → Open → InProgress → Completed` وأي حالة غير نهائية يمكن أن تنتقل إلى `Cancelled`.

الانتقالات المسموحة فقط:

- `Draft → Published`
- `Draft → Cancelled`
- `Published → Open`
- `Published → Draft` (استثناء مقصود، وفقط إذا لم توجد طلبات أو قيود)
- `Published → Cancelled`
- `Open → InProgress`
- `Open → Cancelled`
- `InProgress → Completed`
- `InProgress → Cancelled`

- `Completed` و`Cancelled` نهائيتان؛ لا إعادة فتح ولا رجوع.
- `BatchStatuses.CanTransition` هو الحاكم، و`BatchesManageController.ChangeStatus` يطبّقه.
- `CourseBatch.IsAcceptingApplications` يتطلب `Published` أو `Open`، وداخل نافذة التسجيل، وغير ملغاة.
- السعة `Capacity = 0` تعني غير محدودة. `IsFull` و`RemainingSeats` للعرض فقط؛ القرار من `BatchCapacityService`.

## 6. دورة حياة الطلب (Application)

الحالات في `ApplicationStages`:

`Draft`, `Submitted`, `UnderReview`, `Waitlisted`, `Approved`, `Enrolled`, `Rejected`, `Withdrawn`, `Expired`, `Cancelled`.

المسار الأساسي:

`Submitted → UnderReview → Approved | Rejected | Waitlisted → Enrolled`

- `SubmitAsync` ينشئ/يعيد استخدام `Student` ثم ينشئ طلباً. إذا كانت الدفعة ممتلئة يبدأ الطلب `Waitlisted`.
- يمنع وجود طلب نشط مكرر لنفس الطالب ونفس الدفعة (المراحل: Submitted/UnderReview/Waitlisted/Approved/Enrolled).
- `StartReviewAsync` مسموح من `Submitted` فقط.
- `WaitlistAsync` مسموح من `Submitted` أو `UnderReview`.
- `RejectAsync` مسموح من `Submitted` أو `UnderReview` أو `Waitlisted`، وممنوع إذا تحوّل الطلب إلى قيد (`EnrollmentId != null`).
- `ApproveAsync` ينشئ `Registration` بحالة `PendingPayment` وفاتورة، ويضبط `SeatHeldUntil` حسب `CourseBatch.SeatHoldHours`.
- `ReopenAsync` مسموح للطلبات `Rejected` أو `Expired` أو `Cancelled` فقط، ويعيدها إلى `UnderReview`، وممنوع داخل دفعة `Cancelled` أو `Completed`.
- `ExpireOverdueHoldsAsync` ينتهي الطلبات المقبولة غير المدفوعة بعد انتهاء المهلة، ويحوّل القيد إلى `Cancelled`، ويلغي الفاتورة غير المدفوعة، ويرقّي قائمة الانتظار.

## 7. دورة حياة القيد (Enrollment / Registration)

الحالات في `EnrollmentStatuses`:

`PendingPayment`, `Accepted`, `Suspended`, `Completed`, `Withdrawn`, `Cancelled`, `Rejected`, `Archived`.

- `OccupiesSeat` = `PendingPayment` أو `Accepted` أو `Suspended`.
- `PendingPayment`: مقعد محجوز وفاتورة صادرة، لكن التسجيل غير مؤكد.
- `Accepted`: مقعد مؤكد نهائياً.
- التفعيل يتم عبر `TryActivateForInvoiceAsync` بعد الدفع:
  - سياسة `AnyPayment`: أول دفعة تكفي.
  - سياسة `FullPayment`: يجب أن يصبح `RemainingAmount <= 0`.
  - عند التفعيل: القيد `Accepted` والطلب `Enrolled`.
- `CompleteBatchAsync` يحوّل القيود `Accepted` إلى `Completed` ويغلق الدفعة.
- `WithdrawAsync` يسحب القيد والطلب المرتبط، ويحرر المقعد، ويلغي الفاتورة غير المدفوعة، ويرقّي قائمة الانتظار.

## 8. السعة وقائمة الانتظار

- `BatchCapacityService` هو المصدر الوحيد: `OccupiedSeatsAsync` يعد القيود التي تشغل مقعداً.
- `HasCapacityAsync` يقارن المشغول بالسعة، والسعة صفر = غير محدودة.
- `WaitlistCountAsync` يعد الطلبات بحالة `Waitlisted`.
- الترقية في `PromoteWaitlistCoreAsync`:
  - مرتبة بـ `WaitlistedAt` ثم `SubmittedAt` ثم `ApplicationId`.
  - تستمر ما دامت هناك سعة، بحد أقصى 25 في الدفعة الواحدة.
  - تُستدعى عند الإلغاء/الانسحاب/انتهاء المهلة/النقل، ويدوياً من `PromoteWaitlistAsync`.
- كل قرار مقعد داخل معاملة، مع قفل صف الدفعة عبر `SELECT ... FOR UPDATE` على `CourseBatches` لمنع البيع الزائد.
- `SeatHoldSweeperService` يعمل كل 5 دقائق لتحرير الحجوزات المنتهية.

## 9. هوية الطالب والدمج

- `Student` يمثل الإنسان مرة واحدة، والمفتاح هو الهاتف المطبع عبر `PhoneNumbers.Normalize` (والبريد كبديل عند غياب الهاتف).
- `StudentDirectoryService.FindOrCreateAsync` يعيد استخدام السجل ويحدّث الحقول غير الفارغة فقط، ولا يمسح بيانات موجودة.
- `StudentNumber` بصيغة `STU-YYYY-NNNNN`، ويُطبع على الفواتير والشهادات والبوابة.
- `Student.MergedIntoStudentId` و`Status = Merged` يجعلان السجل القديم alias للقراءة فقط.
- `StudentDirectoryService` يتبع سلسلة الدمج حتى 5 قفزات.
- `StudentMergeService.MergeAsync`:
  - ينقل القيود والطلبات إلى السجل الباقي.
  - يملأ الحقول الناقصة من المكرر.
  - يستهلك رموز OTP غير المستخدمة للمكرر حتى لا تفتح جلسة لهوية متقاعدة.
  - يمنع الدمج إذا كان لكلا الهويتين طلب نشط أو قيد يشغل مقعداً في **نفس الدفعة**.
  - يمنع الدمج في هوية مدموجة أو دمج سجل مدموج مسبقاً.

## 10. بوابة الطالب: كلمة المرور وOTP

- البوابة تستخدم مخطط مصادقة مستقلاً `StudentAuth.Scheme = "StudentPortal"` وكوكي `ecert_student`.
- جلسة الطالب لا تُرضي `[Authorize]` الإداري، والعكس صحيح. الكوكي HttpOnly، SlidingExpiration، وصلاحيته 30 يوماً.
- **الدخول اليومي**: `/portal/login` برقم الواتساب أو البريد + كلمة المرور. الهاش BCrypt فقط في `Students.PasswordHash`.
- **أول دخول / حساب بلا كلمة مرور**: OTP إلزامي ثم تحويل إلزامي إلى `/portal/set-password`. لا يُصدر كوكي البوابة قبل ضبط كلمة المرور.
- مسارات OTP:
  - `/portal/otp` للتفعيل أو الدخول البديل برمز.
  - `/portal/forgot-password` لطلب إعادة التعيين.
  - `/portal/verify` للتحقق ثم التوجيه إلى تعيين/إعادة تعيين كلمة المرور.
- خصائص OTP:
  - 6 أرقام، صلاحية 5 دقائق، HMAC فقط، يُستهلك عند أول استخدام.
  - حد أقصى 5 محاولات، و5 إرسالات لكل نافذة 15 دقيقة.
  - رمز جديد يُبطل السابق، والمعرف غير الموجود يحصل على ticket وهمي.
  - `StudentOtpChallenge.Purpose` يحدد: `Login` أو `Setup` أو `Reset` أو `Change`.
- تغيير كلمة المرور من `/portal/profile` يتطلب كلمة المرور الحالية + OTP قبل الحفظ، ثم يعيد إصدار كوكي الجهاز الحالي ويبطل جلسات الأجهزة الأخرى عبر `PasswordUpdatedAt`.
- `OnValidatePrincipal` يرفض أي كوكي بلا `PasswordStampClaim` مطابق أو لحساب بلا كلمة مرور/غير نشط/مدموج.
- القنوات: `Email` أو `WhatsApp` عبر `IStudentMessageSender`. البريد مُفضل لتغيير كلمة المرور إن وُجد.
- API `/api/portal/auth`: `request-code` و`verify-code` و`login` و`set-password` و`refresh` و`logout`.
  - `refresh` يدوّر الرمز: يبطل القديم ويصدر جديداً، ويُخزن SHA-256 فقط في `StudentRefreshTokens`.
  - صلاحية refresh token 60 يوماً. لا يصدر refresh token قبل ضبط كلمة المرور.
- الطالب لا يرى إلا بياناته: تحقق من `StudentId` في كل استعلام بوابة.

## 11. الثوابت التي يجب عدم كسرها

1. **لا انتقالات عكسية**: `Completed` و`Cancelled` للدفعة نهائيتان. الاستثناء الوحيد `Published → Draft` وبشرط عدم وجود طلبات أو قيود.
2. **إغلاق الدفعة ممنوع** إذا وُجد أي قيد `PendingPayment` أو أي طلب مفتوح (`Submitted`/`UnderReview`/`Waitlisted`/`Approved` بلا قيد أو بقيد `PendingPayment`).
3. **إلغاء الدفعة ممنوع** إذا وُجد قيد يشغل مقعداً أو أي طلب مفتوح.
4. **الإلغاء/الانسحاب يحرر المقعد** ويلغي الفاتورة **فقط** إذا كانت `PaidAmount == 0`. لا تُلغِ فاتورة مدفوعة؛ استخدم مسار الاسترداد/الانسحاب المناسب.
5. **الترقية بعد تحرير المقعد** تحدث في نفس المعاملة، بعد قفل صف الدفعة، وبالترتيب الزمني لقائمة الانتظار.
6. **الدمج ممنوع** عند تعارض طلب نشط أو مقعد مشغول في نفس الدفعة.
7. **الطلب المقبول ليس تسجيلاً نشطاً**: يبقى `Approved` حتى يتحقق شرط الدفع، ثم `Enrolled`.
8. **الطلب المرفوض/المنتهي/الملغى** لا يُرفض مرة أخرى ولا يُقبل مباشرة؛ أعد فتحه أولاً.
9. **النقل بين الدفعات** مسموح داخل نفس الدورة فقط، إلى دفعة ليست `Draft`/`Cancelled`/`Completed`، وبعد فحص السعة وقفل الدفعة الهدف.
10. **كل عملية مقعد داخل معاملة** مع قفل صف الدفعة؛ لا تعتمد على عدّ سابق خارج المعاملة.
11. **نموذج التسجيل العام لا يملك هوية الطالب**: يملأ الحقول الفارغة فقط، ولا يستبدل الاسم أو البريد أو أي حقل هوية قائم؛ ملكية الهاتف لا تثبت ملكية البريد.
12. **سعر الدفعة الفعّال** (`CourseBatch.PriceOverride` أو سعر الدورة) هو ما تُسعَّر به فاتورة القبول؛ لا تعِد حساب السعر من نموذج العميل.
13. **دليل الطلاب محكوم بنطاق الدورات** في القائمة والتفاصيل والتعديل والدمج؛ لا تعرض طالباً لا يشترك مع الموظف في دورة.
14. **إعادة التوجيه بعد POST محلية فقط**: استخدم `Url.IsLocalUrl` قبل أي `returnUrl` قادم من النموذج.

## 12. الصلاحيات والأمان

- الصلاحيات أكواد نصية في `AdminPermissions`، وليست أدواراً ثابتة. الدور المدمج الوحيد `SuperAdmin`.
- عند إضافة Controller أو شاشة:
  - أضف الصلاحية إلى `AdminPermissions.Catalog`.
  - أضف القسم إلى `AdminPermissions.SectionAccess`.
  - أي Controller بلا مدخل في `SectionAccess` يصبح **SuperAdmin-only** تلقائياً.
- المستويات: `view-*` قراءة، `manage-*` كتابة، `approve-*` اعتماد. لا تخلط بينها.
- الواجهة تخفي الأزرار غير المصرّح بها، لكن **الخادم يجب أن يرفض** كل طلب غير مصرّح به.
- نطاق الدورات: استخدم `User.CanAccessCourse(...)` و`CourseScopeQueries` قبل أي وصول لكيان مرتبط بدورة، بما في ذلك قوائم الطلاب.
- `Applications` هي مساحة العمل الوحيدة للقبول: قرارات الطلبات والاستيراد والإضافة اليدوية تحتاج `manage-applications`، بينما سحب القيد ونقله وإغلاق الدفعة داخل `Applications/Details` تحتاج `manage-registrations`؛ صلاحيات الطلبات لا تمنح سحب قيد أو نقله أو إغلاق دفعة. `/Registrations` يعيد التوجيه دائماً إلى `/Applications`.
- التسجيل العام لا يحدّث هوية طالب قائم؛ راجع `StudentDirectoryService.ApplyProfile` قبل أي تغيير.
- رمز OTP لا يوضع في عنوان البريد، والرمز المستهلك/المنتهي لا يُعاد وصفه لإعادة الإرسال.
- تقارير الدفعات للقراءة فقط: `/BatchReports` و`/BatchReports/Details/{id}` و`/BatchReports/Export/{id}`، وتستخدم `manage-batches`/`view-batches`.
- حافظ على `[ValidateAntiForgeryToken]` في كل POST، وعلى Rate Limiting للمسارات العامة (`public-registration`، `public-verification`، `student-otp`، `admin-login`).
- `AntiforgeryOptions.HeaderName` مضبوط على `X-CSRF-TOKEN`؛ أي `fetch` يرسل الرمز يجب أن يستخدم هذا الاسم (وليس `RequestVerificationToken`) وإلا يعيد الخادم 400.
- لا تضع أسراراً في `appsettings*.json` أو في الكود أو في هذا الملف.
- لا ترفع `.env` أو `wwwroot/uploads` أو قواعد البيانات أو النسخ الاحتياطية إلى Git.

## 13. واجهة RTL

- كل صفحة عربية `dir="rtl"`، وتستخدم Bootstrap 5 RTL والتخطيطات `_Layout` و`_AdminLayout`.
- لا تفترض اتجاه LTR في CSS أو الأيقونات أو ترتيب الأعمدة أو الحشو.
- استخدم تسميات عربية واضحة، وحافظ على المصطلحات الحالية: دفعة، طلب التحاق، قيد، مقعد، قائمة انتظار.
- النماذج المترابطة (جامعة/كلية/تخصص) تعتمد AJAX؛ لا تغيّر عقود الحقول دون تحديث الاختبارات.

## 14. أنماط الاختبار

- `TestAppFactory : WebApplicationFactory<Program>` يشغّل التطبيق الحقيقي (Program، Middleware، Controllers، MySQL schema) على قاعدة مؤقتة.
- اسم القاعدة `ecert_test_<12 hex>`، وتُنشأ ثم تُحذف عند التخلص. لا Mocks للطبقات الأساسية.
- `AppFixture : IAsyncLifetime` يشغّل نسخة واحدة لكل collection، ويستدعي `EnsureAdminPasswordAsync`.
- جميع اختبارات التكامل ذات قاعدة البيانات تنضم إلى `[Collection(AppCollection.Name)]` لتتشارك fixture واحداً وتتجنب تكرار الإقلاع.
- `AppClient` يدير الكوكيز ورمز antiforgery ويعيد توجيه المتصفح. يضيف `X-Forwarded-For` عشوائياً لتجنب Rate Limit أثناء الاختبار.
- `CapturingStudentMessageSender` يستبدل `IStudentMessageSender` فقط لالتقاط رمز OTP؛ بقية مسار الدخول (التجزئة، الصلاحية، الحدود، الكوكي) حقيقي.
- `WithDbAsync` يفتح scope جديداً للاستعلام المباشر. استخدم `CreateCourseAsync` و`CreateInvoiceAsync` و`SeedPortalStudentAsync` بدل تكرار الإعداد.
- **عزل البيانات**: كل اختبار ينشئ دورة/دفعة خاصة به بأسماء و`Guid` وهواتف فريدة. لا تعتمد على ترتيب الاختبارات أو على صف قابل للتعديل في البيانات المزروعة.
- لا تحذف قاعدة الاختبار يدوياً أثناء التشغيل؛ الـ fixture يتولى التنظيف.

### تشغيل الاختبارات

```bash
export ECERT_TEST_MYSQL_SERVER=127.0.0.1
export ECERT_TEST_MYSQL_PORT=3306
export ECERT_TEST_MYSQL_USER=<user>
export ECERT_TEST_MYSQL_PASSWORD=<password>
dotnet test ECert.slnx
```

- يجب أن يملك مستخدم الاختبار صلاحية إنشاء وحذف قواعد باسم `ecert_test_%`.
- **لا تشغّل الاختبارات بالتوازي**: لا تُطلق أكثر من عملية `dotnet test` في وقت واحد، ولا تشغّل مجموعات قاعدة البيانات جنباً إلى جنب. الاختبارات تشارك خادم MySQL وتُنشئ قواعد متعددة؛ التوازي يسبب تداخلاً في الموارد وفشلاً غير حتمي.
- شغّل المجموعة كاملة بعد أي تغيير في المخطط أو دورة الحياة أو الصلاحيات. آخر تشغيل موثق: **564 ناجحاً، 0 فاشل، 0 متجاوز**.
- استخدم المسار الكامل لـ`dotnet` إذا لم يكن في `PATH` (مثلاً `$HOME/.dotnet/dotnet`).

## 15. محاذير EF Core مع MySQL

- استخدم `List<int>` مع `Contains` في استعلامات EF؛ بعض overloads الخاصة بالمصفوفات في .NET 10 لا تُترجم إلى SQL.
- EF يختار كل الأعمدة المُعرَّفة في النموذج؛ أي عمود ناقص في قاعدة قديمة يُسقط الاستعلام. رتّب الترقيات كما في القسم 4.
- استخدم `DATETIME(6)` و`utf8mb4` كما في خدمات الترقية الحالية.
- لا تفترض أن migration معدّلة يدوياً ستُطبّق على قاعدة قائمة؛ استخدم migration جديدة أو backfill idempotent.
- احذر من `DateTime.Now` في المقارنات الحساسة للتوقيت؛ الاختبارات تستخدم نوافذ زمنية (`InRange`) لتجنب الهشاشة.
- عند إضافة علاقة، حدّد `DeleteBehavior` صراحةً وتأكد من عدم كسر حذف الدورة/الدفعة.
- لا تضف `HasQueryFilter` عاماً على `Student` أو `Registration` دون مراجعة كل الاستعلامات والاختبارات.
- المعاملات المالية يجب أن تمر عبر خدمات الدفاتر الحالية، لا عبر تحديث حقول الرصيد مباشرة.

### 15.1 حدود ترقية التبعيات

- ابق على **EF Core 9 / Pomelo 9**. لا تقبل `Microsoft.EntityFrameworkCore.Design` أو
  `Microsoft.AspNetCore.DataProtection.EntityFrameworkCore` 10.x قبل توفر Pomelo متوافق مع EF Core 10؛
  الخلط يسبب `NU1608` و`CS1705` وفشل تهيئة قاعدة الاختبار.
- ابق على **.NET 10 LTS**. لا ترفع صورة Docker وحدها إلى `sdk/aspnet:11.0`؛ ترقية .NET 11 تحتاج
  تغيير TFM وSDK وruntime وCI و`global.json` معاً.
- SkiaSharp 2.88.9 يعتمد HarfBuzzSharp 2.8.2.x. لا ترفع
  `HarfBuzzSharp.NativeAssets.Linux` إلى 15.x منفصلاً عن SkiaSharp؛ عدم التطابق يظهر وقت التشغيل
  في تشكيل النصوص العربية لبطاقات المشاركة.
- `MySqlConnector` 3.0.0 متوافق مع Pomelo 9 واجتاز 564 اختباراً؛ ترقياته الرئيسية القادمة تحتاج
  مراجعة ملاحظات الإصدار واختبارات MySQL كاملة.
- ترقيات إجراءات GitHub (`checkout`، `setup-dotnet`، `upload-artifact`، `codeql-action`،
  `dependency-review-action`) آمنة عندما يمر CI؛ أما CodeQL/Dependency Review فمتعطّلان على
  المستودع الخاص لغياب GHAS.

## 16. ملفات مهمة

| الملف | لماذا يهم |
|------|-----------|
| `ECert/Program.cs` | DI، المصادقة، Rate Limiting، ترتيب إقلاع المخطط، OutputCache |
| `ECert/Models/EnrollmentWorkflow.cs` | ثوابت الحالات والانتقالات |
| `ECert/Services/EnrollmentWorkflowService.cs` | دورة القبول والمقاعد وقائمة الانتظار |
| `ECert/Services/BatchCapacityService.cs` | المصدر الوحيد لحساب السعة |
| `ECert/Services/StudentDirectoryService.cs` | هوية الطالب الواحدة ومطابقة الهاتف |
| `ECert/Services/StudentMergeService.cs` | الدمج وقيود التعارض |
| `ECert/Data/Migrations/` | خط أساس EF Core وسجل المخطط |
| `ECert/Services/StudentOtpService.cs` | إصدار/التحقق من OTP وأغراضه |
| `ECert/Services/StudentAuthService.cs` | كلمة المرور، رموز الإعداد، refresh tokens |
| `ECert/Services/StudentAuth.cs` | مخطط كوكي بوابة الطالب وبصمة كلمة المرور |
| `ECert/Services/AdminPermissions.cs` | كتالوج الصلاحيات وخريطة الأقسام |
| `ECert/Services/EnrollmentSchemaMigrationService.cs` | إنشاء وترقية جداول الطلاب/الدفعات/الطلبات |
| `ECert/Data/ECertDbContext.cs` | DbSets والعلاقات |
| `ECert/Controllers/ApplicationsController.cs` | مراجعة الطلبات وقراراتها |
| `ECert/Controllers/BatchesManageController.cs` | إدارة الدفعات وتغيير الحالة |
| `ECert/Controllers/InvoicesController.cs` | الإعفاءات ورسوم الشهادة والروابط المالية |
| `ECert/Controllers/StudentsController.cs` | سجل الطلاب والدمج |
| `ECert/Controllers/BatchReportsController.cs` | تقارير الدفعات وتصدير CSV |
| `ECert/Services/BatchReportService.cs` | قمع الطلبات وملخص الفواتير وروستر الدفعة |
| `ECert/Controllers/StudentAuthController.cs` | دخول البوابة بكلمة المرور وOTP |
| `ECert/Controllers/Api/StudentPortalAuthApiController.cs` | دخول API وrefresh token |
| `ECert/Models/StudentRefreshToken.cs` | refresh tokens المجزأة |
| `ECert/Views/StudentAuth/SetPassword.cshtml` | تعيين/إعادة تعيين كلمة المرور |
| `ECert.Tests/AppFixture.cs` | fixture المشترك وخريطة الأقسام |
| `ECert.Tests/Infrastructure/TestAppFactory.cs` | قاعدة مؤقتة وإعداد الاختبار |
| `ECert.Tests/Infrastructure/AppClient.cs` | عميل HTTP واعٍ للكوكيز وCSRF |
| `ECert.Tests/EnrollmentLifecycleTests.cs` | اختبارات دورة الحياة والثوابت |
| `ECert.Tests/EnrollmentWorkflowTests.cs` | القبول والدفع وقائمة الانتظار |
| `ECert.Tests/StudentPortalTests.cs` | OTP وعزل بيانات الطالب |
| `ECert.Tests/StudentPasswordAuthTests.cs` | التفعيل، كلمة المرور، الاستعادة وrefresh |
| `ECert.Tests/BatchReportsTests.cs` | تقارير الدفعات والتصدير |
| `ECert.Tests/SchemaUpgradeOrderTests.cs` | حارس ترتيب ترقيات المخطط |

## 17. سياسة Git والتسليم

- **لا ترفع إلى GitHub ولا تفتح PR قبل نجاح 100% من الاختبارات.**
- لا تدفع مباشرة إلى `main` أو `master`. استخدم فرعاً وPR عند الطلب فقط.
- لا تنشئ commit/branch/push من تلقاء نفسك إن لم يُطلب ذلك صراحةً.
- لا تعِد تشغيل أو تسترجع تغييرات موجودة في شجرة عمل متسخة؛ احترم تعديلات الآخرين.
- لا تُعدّل ملفات غير مطلوبة، ولا تُضف ملفات توثيق أو مخرجات build إلى Git.
- عند تعديل السلوك، حدّث الاختبار المقابل وأضف حالة تغطي القاعدة الجديدة.
- قبل التسليم تحقق من:
  - `dotnet build ECert.slnx` ينجح.
  - `dotnet test ECert.slnx` ينجح بالكامل.
  - لا أسرار جديدة في الملفات.
  - لا تغييرات غير مقصودة خارج النطاق.

## 18. تحديث الهوية والملف الشخصي (آخر مراجعة)

- البريد لا يُعتمد للدخول أو الاستعادة إلا بعد `EmailVerifiedAt`؛ تغييره من البوابة يتم عبر OTP إلى العنوان الجديد، ولا يُحفظ قبل التحقق.
- تغيير الجوال يتم عبر OTP إلى الرقم الحالي، أو طلب إدارة عند فقدانه؛ لا يُحفظ قبل التحقق/الموافقة.
- بعد إصدار أول شهادة، تغيير الاسم يصبح طلباً إدارياً في `StudentProfileChangeRequests`، ويُعتمد من `StudentsController.ApproveProfileChange`.
- بيانات الطلب (الاسم/الجوال/الجنس/البريد وقت التقديم) محفوظة في `Applications` ولا تتأثر بتعديل ملف الطالب لاحقاً.
- فريدية البريد: عمود `Students.EmailKey` مولّد + فهرس `UX_Students_EmailKey`، مع استثناء السجلات `Merged`.
- الدمج يحرّر بريد/جوال السجل المدموج (`Phone = MERGED-<id>`) قبل نقل البريد إلى الكيان الباقي.
- واجهات البريد في API تتطلب رأس `X-CSRF-TOKEN`، وسياسة `student-email-change` (5/دقيقة) على طلبات البريد.
- اختبارات التحقق: `dotnet test ECert.Tests/ECert.Tests.csproj` (المجموعة الكاملة) + بناء `ECert.slnx` ناجح.

## 19. بوابة الطالب: الإشعارات والأحداث ووضع Offline

- **فصل الملكية:** إشعارات الطالب الشخصية في `/portal/notifications` (وجرس الشريط العلوي)، والأخبار/الإعلانات العامة في `/portal/events` مع الدورات المقترحة.
- **قراءة الإشعارات:** `StudentNotificationRead` مفتاحه `StudentId + NotificationKey`، والمفتاح مشتق من نوع الإشعار وكيانه/نصه لتجميع قنوات التسليم. الجدول يُنشأ في `StudentPortalSchemaMigrationService`.
- **الترتيب:** الإشعارات الشخصية المهمة أولاً، ثم الأخبار المطابقة لفئة/اسم دورة الطالب، ثم الإعلانات المهمة، ثم الباقي. الفلترة والبحث والترتيب تعمل محلياً في المتصفح.
- **Offline:** لقطة `/api/portal/offline-snapshot` تُحفظ في IndexedDB، وصفحات البوابة تُخزن في `ecert-portal-v2`. تسجيل الخروج أو انتهاء الجلسة يمسح الكاش واللقطة، والملف الشخصي يُرسل بـ`Cache-Control: no-store` ولا يُخزن.
- **أصول البوابة:** Bootstrap RTL والخط `IBM Plex Sans Arabic` مستضافان محلياً (`/lib/bootstrap`, `/fonts`) لتظهر البوابة بنفس الشكل دون إنترنت ودون CDN.
- **الجلسة:** كوكي الطالب 30 يوماً مع `SlidingExpiration`؛ `/portal/login` يعيد التوجيه للبوابة إذا كانت الجلسة صالحة، وعند فشل الشبكة يعرض الصفحة الرئيسية المخزنة إن وُجدت.
- **اختبارات الحماية:** `ECert.Tests/StudentPortalOfflineTests.cs` يغطي اللقطة، الفصل بين الإشعارات والأخبار، تعليم كمقروء، صفحات الأحداث، والملف الشخصي.
- **تسجيل الموبايل:** `ECert.Tests/MobileApiTests.cs` يغطي رفض الزائر، نموذج التسجيل، إنشاء الطلب، ورفض التكرار بـ409.

## 20. خط أساس الجودة والأداء (الموجة 1)

- **CI:** `.github/workflows/ci.yml` يبني ويشغّل المجموعة الكاملة على MySQL 8 (خدمة حاوية)،
  و`codeql.yml` للتحليل الأمني، و`dependency-review.yml` للحزم، وDependabot أسبوعياً.
- **إعدادات الإنتاج إلزامية:** `CERT_HMAC_SECRET` (32 حرفاً+)، `PUBLIC_BASE_URL` (https مطلق)،
  و`AllowedHosts` (ليست `*`). التطبيق يرفض الإقلاع في `Production` عند غيابها.
- **رؤوس الأمان** تُطبّق في كل البيئات من `Program.cs` (CSP، HSTS في الإنتاج، Permissions-Policy،
  COOP/CORP). لا تُضِف CSP ثانية في middleware لاحق؛ فهي ستطمس الأولى.
- **CSP للسكربتات:** `script-src` يستخدم nonce لكل استجابة عبر `HttpContext.Items["CspNonce"]`؛
  كل `<script>` داخلي يحمل `nonce="@Context.Items["CspNonce"]"`. لا معالجات أحداث داخلية
  (`onclick`/`onchange`/`onsubmit`/`onerror`)؛ استخدم `wwwroot/js/csp-handlers.js` مع `data-csp-*`
  أو listeners في سكربت الصفحة. `style-src 'unsafe-inline'` يبقى مؤقتاً لأن سمات `style` لا
  تقبل nonce — تحويلها إلى فئات متابعة لاحقة.
- **أخطاء API:** أي استثناء أو 404/405 تحت `/api` يعيد `application/problem+json` (RFC 7807)،
  بينما تبقى صفحات HTML على `/Home/Error`.
- **OpenAPI/Scalar:** متاحان في `Development` فقط (`/openapi/v1.json`، `/scalar`).
- **الترقيم:** أي قائمة إدارية تُرجع `PagedResult<T>` وتستخدم partial `_Pagination`، مع
  `CountAsync` + `Skip/Take` وترتيب ثانوي بالمفتاح. لا سقوف صامتة مثل `Take(500)`.
  صفحة افتراضية 25 وأقصى 100؛ الفلاتر تُحفظ في روابط الصفحات.
- **الاستعلامات:** `AsNoTracking` للقراءة فقط، و`AsSplitQuery` عند 3+ Includes.
- **الاختبارات:** 494 اختباراً في الموجة 1؛ التشغيل الكامل يجب أن يبقى متسلسلاً (خادم MySQL مشترك).

## 21. السجلات والتتبع والجاهزية (الموجة 2)

- **Serilog** هو مزوّد السجلات: `builder.Host.UseSerilog` مع `ReadFrom.Configuration`
  و`Enrich.FromLogContext` وخاصية `Application = "ECert"`.
- **الوجهات:** stdout فقط. الإنتاج يكتب JSON مضغوطاً (`RenderedCompactJsonFormatter`)،
  والتطوير يكتب سطراً مقروءاً. لا File sink ولا OpenTelemetry.
- **المستويات:** في `appsettings.json` تحت `Serilog:MinimumLevel`: الافتراضي `Information`،
  و`Microsoft`/`System`/`Microsoft.EntityFrameworkCore` على `Warning`. لا ترفع
  `Microsoft.EntityFrameworkCore.Database.Command` إلى `Information`؛ فذلك يسجل قيم
  الاستعلامات (ومنها بيانات شخصية).
- **معرّف الارتباط:** middleware مبكر يقرأ `X-Correlation-ID` أو `X-Request-ID` فقط إذا
  طابق `^[A-Za-z0-9._-]{1,64}$`، وإلا يستخدم `Activity.Current.TraceId` أو GUID. يضبط
  `HttpContext.TraceIdentifier`، ويعيد القيمة في رأس `X-Correlation-ID`، ويدفعها إلى
  `LogContext` باسم `CorrelationId`.
- **سجل الطلبات:** `UseSerilogRequestLogging` يسجل `RequestMethod` و`RequestPath`
  و`StatusCode` و`Elapsed` و`CorrelationId` و`UserId` (عند وجود مستخدم موثّق). لا يسجل
  query string ولا body ولا cookies ولا Authorization ولا هاتفاً أو بريداً. يتخطى
  `/health` و`/favicon` والأصول الثابتة.
- **`problem+json`:** يتضمن `traceId` من `TraceIdentifier` لكل أخطاء `/api`.
- **الجاهزية:** `/health` للفحص الحيوي (يبقى كما هو، فحص `database`)، و`/health/ready`
  للجاهزية عبر `AddDbContextCheck<ECertDbContext>("mysql")` موسوم `ready`. يعيد 200 عند
  الصحة و503 عند فشل قاعدة البيانات، مع `status` و`checks` و`traceId`.
- **اختبارات الحماية:** `ECert.Tests/ObservabilityTests.cs` يغطي الجاهزية، تمرير/استبدال
  معرّف الارتباط، ووجود `traceId` في `problem+json`.

## 22. تطبيق الجوال (Flutter)

- الكود في `mobile/`، الحد الأدنى Flutter 3.47 / Dart 3.13 (اختُبر على
  3.50 / 3.14)، واجهة عربية RTL وMaterial 3.
- الحزم الأساسية: `flutter_riverpod` 3، `go_router`، `dio`،
  `flutter_secure_storage`، `shared_preferences`، `cached_network_image`، `intl`،
  `firebase_core`، `firebase_messaging`.
- العقد الملزم: `docs/MOBILE-API.md`. لا تعدّل الـ backend لأجل التطبيق،
  وإذا لم يكن المسار منشوراً تظهر حالة «غير متاح بعد».
- عنوان API افتراضي `http://10.0.2.2:5000` ويُغيَّر بـ
  `--dart-define=API_BASE_URL=...`. الإنتاج HTTPS فقط.
- الرموز في `flutter_secure_storage` فقط، وتجديد واحد عند 401 ثم إعادة الطلب.
- تسجيل الطالب من التطبيق: `GET /api/portal/registration/{courseId}` و
  `POST /api/portal/applications` (Bearer فقط)، ويعيد استخدام
  `StudentPortalRegistrationService`؛ الهوية من جلسة `Student` ولا تُقبل من الجسم.
  شاشة `lib/features/enrollment/` وزرها في تفاصيل الدورة محميان بتوجيه `/login?from=...`.
- أوامر العمل (من `mobile/`): `flutter pub get`, `flutter analyze`, `flutter test`.
  لا يوجد Android SDK في بيئة التطوير هذه، فلا تُدّعِ بناء APK.
- نقاط الدخول: `lib/main.dart`, `lib/app.dart`, `lib/routing/app_router.dart`,
  `lib/core/api/api_client.dart`, و`lib/features/*`.

## 23. الإشعارات الفورية (Push)

- **التخزين:** `StudentPushDevices` يحفظ معرّف تثبيت Firebase (FID) لكل جهاز، فريداً
  على مستوى التثبيت. عند تسجيل الجهاز لحساب آخر يُنقل السجل بدل تكراره. الحذف عند
  تسجيل الخروج من التطبيق.
- **الواجهة:** `POST/DELETE /api/portal/push-devices` (Bearer، بلا CSRF لأن Bearer ليس
  بيانات اعتماد يرسلها المتصفح تلقائياً)، وسياسة `portal-push-devices` (30/دقيقة).
- **الإرسال:** `NotificationService` يرسل Push مرة واحدة لكل صف Inbox عبر
  `InAppNotification.PushSentAt`، ويحترم تفضيل قناة `Push` (النوع الأمني لا يُكتم).
  `FirebasePushNotificationSender` يستخدم Firebase Admin و`Fids` ويدهس الرموز غير
  الصالحة (`Unregistered`/`InvalidArgument`/`SenderIdMismatch`).
- **التهيئة:** `Firebase:ServiceAccountJson` أو `FIREBASE_SERVICE_ACCOUNT_JSON`،
  أو `Firebase:ServiceAccountJsonPath`/`FIREBASE_SERVICE_ACCOUNT_JSON_PATH`، و
  `Firebase:ProjectId`/`FIREBASE_PROJECT_ID`. بدونها لا يُرسل Push ولا يتعطل Inbox.
- **التطبيق:** `lib/core/push/push_notification_service.dart` يسجّل FID بعد الدخول
  ويحذفه عند الخروج، ويعرض إشعارات المقدمة كـSnackBar ويفتح `data.url` عند النقر.
  إعدادات Firebase تُمرّر بـ`--dart-define` (`FIREBASE_API_KEY`, `FIREBASE_APP_ID`,
  `FIREBASE_MESSAGING_SENDER_ID`, `FIREBASE_PROJECT_ID`) ولا تُحفظ ملفات Firebase
  في المستودع. أندرويد ينشئ قناة `ecert_default` في `MainActivity`، وiOS يفعّل
  `remote-notification` و`aps-environment` عبر `Runner.entitlements`.
- **الاختبارات:** `MobileApiTests` يغطي تسجيل الجهاز ونقله بين حسابين والحذف ورفض
  المنصة غير المدعومة؛ `push_repository_test.dart` يغطي عقد POST/DELETE في Flutter.

## 24. توثيق حساب الطالب وتقييد الإشعارات

- **معنى «موثّق»:** `Student.EmailVerifiedAt != null` أو `Student.PhoneVerifiedAt != null`
  (واحد يكفي). الأدوات في `Models/StudentVerification.cs`.
- **متى يُضبط:** نجاح OTP واتساب/بريد في `StudentOtpService`، أو موظف عبر
  `StudentsController.VerifyAccount`، أو خيار «توثيق الحساب يدوياً» في نموذج المتدرب.
- **البوابة:** تغيير البريد يضبط `EmailVerifiedAt` بعد تأكيد الرمز على البريد الجديد.
  تغيير الواتساب عبر البوابة يُصفّر `PhoneVerifiedAt` لأن الرمز يُرسل للرقم الحالي؛
  موافقة الإدارة على تغيير الرقم تضبطه من جديد.
- **تقييد الإرسال:** `NotificationService.SendAsync` ينشئ Inbox دائماً، لكنه يحفظ
  الصف الخارجي بحالة `AwaitingVerification` ولا يرسل واتساب/بريد/Push حتى التوثيق.
  `ReleaseAwaitingVerificationAsync` يحرّر الصفوف بعد التوثيق.
- **الاستثناءات المقصودة:** رموز OTP نفسها تُرسل قبل التوثيق (هي وسيلة التوثيق)،
  والإرسال اليدوي من `ApplicationsController.SendManualWhatsApp` يتجاوز البوابة
  (`bypassVerification: true`) لأنه إجراء موظف واعٍ.
- **طلبات تعديل البيانات:** الاسم/الجنس/البيانات الجامعية من البوابة تُحفظ في
  `StudentProfileChangeRequests` بنوع `Profile` وتنتظر موافقة الإدارة؛ لا تُطبّق مباشرة.
- **إعادة استخدام الطالب:** `Applications/Create?mode=existing` يبحث بالاسم/الرقم/الهاتف،
  ويعيد استخدام `StudentId` بدل إنشاء هوية جديدة. إن كان للطالب قيد نشط في نفس الدورة
  بدفعة أخرى، يُنفّذ `EnrollmentWorkflowService.TransferAsync` بدل إنشاء قيد ثانٍ.

## 25. تعطيل حساب الطالب وإعادة تفعيله

- **الحالة:** `Student.Status = StudentStatuses.Inactive` («معطّل»). لا تُحذف بيانات
  الطالب أو قيوده أو شهاداته؛ التعطيل يوقف الوصول فقط.
- **الواجهة:** زر «تعطيل الحساب» / «إعادة تفعيل الحساب» في `Students/Details`،
  ويتطلب `ManageStudents` ونفس نطاق الدورات المفروض على الملف.
- **ماذا يُلغى عند التعطيل:** `StudentAccountService.DisableAsync` يغيّر الحالة
  ويلغي كل `StudentRefreshTokens` النشطة، ويحذف `StudentPushDevices`، ويستهلك كل
  `StudentOtpChallenges` غير المستخدمة، ثم يكتب سجل تدقيق `DisableStudentAccount`.
  العملية داخل transaction واحدة.
- **كيف يُرفض الوصول:** `StudentAuthService.IsEligible` و`StudentLoginService` يرفضان
  غير النشط، و`StudentBearerAuthenticationHandler` يعيد قراءة الحالة كل طلب،
  و`OnValidatePrincipal` يرفض كوكي البوابة ويُسجّل الخروج. كما يتحقق
  `StudentOtpService.VerifyAsync` من الأهلية قبل قبول أي رمز.
- **إعادة التفعيل:** تعيد الحالة `Active` فقط؛ لا تُستعاد الجلسات أو الأجهزة،
  فيسجّل الطالب الدخول من جديد.
- **التسجيل العام:** نموذج التسجيل العام قد ينشئ طلباً جديداً لهوية معطّلة، لكنه
  لا يمنح وصولاً للبوابة أو التطبيق؛ الموظف يرى الطلب ويقرر.
- **الاختبارات:** `StudentAccountStatusTests` يغطي التعطيل وإلغاء رموز التجديد
  والأجهزة والرموز، ورفض دخول البوابة، وإعادة التفعيل.

### المتبقي بعد الموجة 7

- **تشغيل Push فعلياً:** يحتاج مفاتيح Firebase/APNs واختباراً على جهاز حقيقي؛
  لا يوجد Android SDK في بيئة التطوير هذه.
- **توسيع الكاش:** قياس نسبة الإصابة في الإنتاج قبل زيادة المدة أو إضافة صفحات أخرى.
