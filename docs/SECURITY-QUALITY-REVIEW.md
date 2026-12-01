# مراجعة أمنية ومراجعة جودة قبل الرفع

**المستودع:** `/workspace/project/ECert` — الفرع `main`، والتغييرات غير مُودَعة (ملفات جديدة + معدَّلة).
**نوع المراجعة:** قراءة فقط (بدون بناء أو اختبار أو تعديل كود). كل نتيجة مرفقة بدليل `ملف:سطر`.
**التاريخ:** 2026-12-01

**نطاق المراجعة:** `Controllers/ApplicationsController.cs`، `BatchesManageController.cs`، `StudentsController.cs`، `EnrollmentsController.cs`، `StudentPortalController.cs`، `StudentAuthController.cs`، `Controllers/Api/StudentPortalApiController.cs`، `Controllers/Api/StudentPortalAuthApiController.cs`، `Services/EnrollmentWorkflowService.cs`، `BatchCapacityService.cs`، `StudentLoginService.cs`، `StudentOtpService.cs`، `StudentAuth.cs`، `StudentPortalService.cs`، `StudentDirectoryService.cs`، `StudentMergeService.cs`، `StudentMessageSender.cs`، `PhoneNumbers.cs`، `SeatHoldSweeperService.cs`، `EnrollmentSchemaMigrationService.cs`، `StudentPortalSchemaMigrationService.cs`، `RegistrationInvoiceService.cs`، `AdminPermissions.cs`، `CourseScopeQueries.cs`، `Program.cs`، `PaymentsController.cs`، `RegistrationController.cs`، `PublicCoursesController.cs`، `Data/ECertDbContext.cs`، واجهات `Views/{Applications,BatchesManage,Enrollments,Students,StudentPortal,StudentAuth,Shared,Registration,PublicCourses}`، وإعدادات النشر، واختبارات `ECert.Tests`.

---

## 1) الملخص التنفيذي

أُضيفت طبقة جديدة كاملة (طلاب ← دفعات ← طلبات التحاق ← قيود ← بوابة طالب بكلمة مرور لمرة واحدة)، والبنية الأمنية الأساسية سليمة إلى حد كبير: كل Controller إداري محمي بـ`[Authorize]` + فحص صلاحية صريح، وكل نموذج POST جديد يحمل رمز مضاد للتزوير، وبوابة الطالب على مخطط كوكيز منفصل عن الموظفين، والاستعلامات مُقيَّدة بنطاق المستخدم في القوائم المالية والإدارية، وكل استعلام SQL خام إما ثابت أو مُعامَل (لا حقن).
لكن توجد **ثغرتان تستوجبان الإصلاح قبل الرفع**: (أ) نموذج التسجيل العام يكتب بريد المستخدم على سجل الطالب القائم دون تحقّق، وبما أن البريد وسيلة دخول للبوابة فهذا مسار استيلاء على حساب طالب، (ب) دليل الطلاب `Students/Index` لا يُرشَّح بنطاق الدورات فيكشف بيانات طلاب خارج نطاق الموظف.
كما توجد مشكلات جودة متوسطة في منطق المقاعد والدفع (سباقات تزامن، تجاوز سعر الدفعة، أرقام متسلسلة غير آمنة تحت التزامن) لا تظهر في الاستخدام المتسلسل العادي.
**الحكم: جاهز بشرط إصلاحات** — إلزامي: SEC-01 و SEC-02، ويُستحسن بشدة إصلاح SEC-03 و SEC-04 قبل النشر.

---

## 2) جدول أهم النتائج (High / Medium)

| المعرف | الخطورة | الفئة | الموقع (ملف:سطر) | الوصف | الإصلاح المقترح |
|---|---|---|---|---|---|
| **SEC-01** | **High** | مصادقة / كتابة غير مُصرَّح بها | `ECert/Services/StudentDirectoryService.cs:108-109` + `ECert/Controllers/RegistrationController.cs:159` + `ECert/Services/StudentLoginService.cs:39-41` | التسجيل العام (مجهول، لا تحقّق من ملكية الهاتف) يبحث عن الطالب بالهاتف ثم `ApplyProfile` **يستبدل** `student.Email` بالبريد المُرسَل. ولأن `StudentLoginService.RequestAsync` يسمح بالدخول بالبريد، فمن يعرف رقم هاتف طالب يستطيع كتابة بريده الخاص على سجله، ثم طلب رمز OTP إلى بريده، ثم الدخول إلى بوابة الطالب بهوية الضحية (رؤية القيود والفواتير والمدفوعات والشهادات). نفس المسار يستبدل الاسم (`FullName`/`FullNameArabic`) دون إذن. | لا تكتب أي حقل هوية من نموذج عام على سجل قائم؛ اقتصر التحديث على الحقول الفارغة فقط (`??=`) وبعد تحقّق ملكية الهاتف، أو أنشئ «طلب تحديث بيانات» يُعتمد إدارياً. وأضف تحقّق بريد (OTP) قبل اعتماد بريد جديد كوسيلة دخول، وسجّل العملية في سجل التدقيق. |
| **SEC-02** | **High** | صلاحيات / تسريب بيانات شخصية | `ECert/Controllers/StudentsController.cs:31-46` | `Index` لا يطبّق `User.AllowedCourseIds()` إطلاقاً، بينما `Details`/`Edit`/`Merge` تفعل. النتيجة: موظف مقيَّد بدورة واحدة (لديه `view-students`) يستطيع تصفّح/بحث كل طلاب المركز (الاسم، الهاتف، البريد، عدد القيود) — تجاوز نطاق وتسريب PII. | أضف ترشيح النطاق في `Index` كما في `Details` (مثال: `allowed != null → s.Enrollments.Any(r => allowed.Contains(r.CourseId)) || s.Applications.Any(a => allowed.Contains(a.CourseId))`)، وأضف اختبار نطاق يغطي هذا الـController. |
| **SEC-03** | Medium (مشروط بالتزامن) | سباق / تكامل مالي | `ECert/Services/EnrollmentWorkflowService.cs:129-141` و `:763-783` | `ApproveAsync` يقرأ الطلب **قبل** الحصول على قفل صف الدفعة، ثم لا يُعيد تحميله بعد القفل. طلبان متزامنان (نقرة مزدوجة أو موظفان) لكلٍّ منهما نسخة قديمة `Stage=Submitted`، فيُنشئ الثاني قيداً وفاتورة **إضافيين** لنفس الطلب ويستهلك مقعدين (ويصبح `Application.EnrollmentId` يشير للأخير فقط، فيبقى القيد الأول معلّقاً). | بعد `LoadAndLockBatchAsync` أعد تحميل الكيان (`Entry(application).ReloadAsync()` أو قفل صف `Applications` أيضاً) وأعد فحص المرحلة؛ ويُفضّل قيد فريد على `Applications(StudentId, BatchId)` للطلبات النشطة. |
| **SEC-04** | Medium (مشروط بالتزامن) | سباق / سعة | `EnrollmentWorkflowService.cs:224-279` (لا قفل للدفعة ثم `:274-275`)، `:310-351` (`:346-347`)، `:576-623` (`:618-620`) | تعليق الصنف يدّعي أن «كل قرار مقعد يحدث داخل معاملة تقفل صف الدفعة»، لكن `CancelAsync` و`WithdrawAsync` و`ExpireOverdueHoldsAsync` تستدعي `PromoteWaitlistCoreAsync` بدون `LoadAndLockBatchAsync`. بالتالي ترقية منتظر من مسار الإلغاء قد تتزامن مع قبول/ترقية أخرى وتقرأ نفس عدد المقاعد ⇒ بيع زائد (oversell). إضافة: `ExpireOverdueHoldsAsync` يعمل كاملاً بدون معاملة، فأي فشل وسط الحلقة يترك حالة جزئية. | أضف `LoadAndLockBatchAsync` داخل معاملة قبل أي ترقية في المسارات الثلاثة، ولفّ `ExpireOverdueHoldsAsync` بمعاملة واحدة لكل دفعة. |
| **QUA-01** | Medium | منطق أعمال / أسعار | `ECert/Services/RegistrationInvoiceService.cs:91` + `ECert/Controllers/BatchesManageController.cs:206` + `ECert/Views/BatchesManage/_Form.cshtml:82` | `CourseBatch.PriceOverride` يُحفظ ويُعرض في شاشة الدفعة، لكن لا يُستخدم في أي مكان: الفاتورة تُسعَّر بـ`registration.Course.FinalPrice`، وصفحة الدورة/نموذج التسجيل يعرضان سعر الدورة (`PublicCourses/Details.cshtml:76,81`، `Registration/Register.cshtml:177-178`). أي سعر خاص بالدفعة يُتجاهل بصمت ⇒ فرق بين ما يعرضه/يعتمده المسؤول وما يُحصَّل فعلاً. | استخدم السعر الفعّال للدفعة عند بناء بنود الفاتورة (مرّر `batch.EffectivePrice` أو خزّن `PriceSnapshot` على القيد)، واعرض نفس القيمة في نموذج التسجيل، أو احذف الحقل من الواجهة إن لم يكن مطلوباً. |
| **QUA-02** | Medium | ترحيل بيانات | `ECert/Services/EnrollmentSchemaMigrationService.cs:241` | الطلاب المُرحَّلون من `Registrations` يُخزَّن هاتفهم **كما هو** (`registration.Phone`) بدل الصيغة الموحّدة، رغم أن المفتاح الموحّد استُخدم للتجميع. نتيجتان: (1) `StudentPortalService.FindByPhoneAsync` يبحث بالصيغة الموحّدة `+967...` فلا يجد السجل القديم ⇒ تعذّر الدخول بالهاتف، (2) عند تسجيل لاحق بالصيغة الموحّدة يُنشأ **طالب مكرر** لأن فهرس `Phone` الفريد لا يوحّد الصيغتين. | خزّن `PhoneNumbers.Normalize(...)` (مع الاحتفاظ بالقيمة الأصلية في حقل منفصل إن لزم)، وأضف مهمة تصحيح idempotent للصفوف القديمة، واختبار ترحيل يتحقق من تطبيع الهاتف. |
| **QUA-03** | Medium (مشروط بالتزامن) | تزامن / متانة | `EnrollmentWorkflowService.cs:785-817`، `StudentDirectoryService.cs:126-142`، `EnrollmentSchemaMigrationService.cs:271-297` | توليد الأرقام (`APP-…`، `REG-…`، `STU-…`) يتم بقراءة كل أرقام السنة إلى الذاكرة ثم `Max()+1`، بلا قفل موحّد ولا إعادة محاولة. تسجيلان متزامنان لطالبين جديدين (دفعتان مختلفتان) ينتجان نفس الرقم ⇒ خرق الفهرس الفريد ⇒ استثناء غير معالج (500) للزائر. إضافة: التحميل الكامل للأرقام ينمو خطياً مع عدد السجلات. | استخدم تسلسل قاعدة بيانات أو جدول عدّاد بـ`UPDATE … LAST_INSERT_ID()`، أو لفّ الإدراج بإعادة محاولة عند خرق الفهرس الفريد (كما في `GenerateInvoiceNumberAsync`)، واستعلام `MAX()` على الخادم بدل جلب كل الصفوف. |
| **SEC-05** | Medium | مصادقة / تدقيق | `ECert/Services/StudentPortalService.cs:208-222` + `ECert/Controllers/StudentPortalController.cs:87-113` | تغيير بريد الدخول يتم من داخل جلسة الطالب دون إعادة تحقق (OTP) ودون إشعار للبريد القديم ودون أي سجل تدقيق. من يسرق كوكي جلسة (صلاحية 30 يوماً، `:100-107`) يستطيع تثبيت بريده كوسيلة دخول دائمة. | اطلب رمزاً إلى البريد الجديد (أو القديم) قبل الحفظ، وأرسل إشعاراً للبريد القديم، وسجّل `AuditLog` (Student، Before/After) مع تحديد معدّل للمحاولات. |
| **SEC-06** | Medium | صلاحيات / فصل مسؤوليات | `ECert/Controllers/EnrollmentsController.cs:29-34` | `CanView`/`CanManage` تقبلان صلاحية «إدارة/مشاهدة طلبات الالتحاق» كبديل عن صلاحيات التسجيلات، فأي حامل `manage-applications` يستطيع **سحب قيد**، ونقل طالب بين دفعات، و**إغلاق دفعة** (`CompleteBatch`) — عمليات تخص التسجيلات/الدفعات لا الطلبات. كذلك `Enrollments` غير مُدرَج في `AdminPermissions.SectionAccess` (`Services/AdminPermissions.cs:134-165`). | افصل الصلاحيات: استخدم `manage-registrations` للعمليات على القيود، وأضف صلاحية `manage-enrollments` أو أدرج `Enrollments` في `SectionAccess`، ثم احمِ كل Action بالصلاحية الخاصة به فقط. |
| **SEC-07** | Medium | إعادة توجيه مفتوحة | `ApplicationsController.cs:117,140,163,186,209,221,238`؛ `EnrollmentsController.cs:103,126,141` | `Redirect(returnUrl ?? …)` بدون `Url.IsLocalUrl`، بينما المشروع يملك النمط الصحيح في `RegistrationsController.cs:48-51` و`Services/SafeUrl.cs`. الاستغلال العملي محدود لأن الطلبات POST وتتطلب رمز مضاد للتزوير، لكنه يُستخدم في تصيّد بريدي إن حصل المهاجم على رمز صالح أو استخدم خطأً في المستقبل. | استخدم `SafeReturnUrl`/`LocalRedirect` كما في `RegistrationsController`، أو أزل المعامل واكتفِ بإعادة التوجيه الداخلي. |
| SEC-08 | Medium (يحتاج تحقّقاً بيئياً) | إعدادات الشبكة/الحدود | `ECert/Program.cs:286-296` | `KnownNetworks`/`KnownProxies` مُفرَّغتان مع `ForwardLimit = 1`. في ASP.NET Core فإن تفريغ القائمتين يجعل سلوك الوسيط غير الموثوق (إمّا تجاهل الترويسات كلياً، أو الثقة بالقرين المباشر فقط). النتيجة المحتملة: (أ) إن تجاهلها ⇒ `ClientAddressResolver` يُرجع IP الوسيط للجميع فتتحول حدود المعدل (`student-otp` 10/دقيقة، `public-registration` 3/دقيقة) إلى حصة **عامة** لكل الزوار، (ب) إن وثق بالقرين ⇒ تزوير `X-Forwarded-For` ممكن إذا كان الحاوية قابلة للوصول مباشرة. | ثبّت عناوين الوسيط من الإعدادات (`KnownProxies`/`KnownNetworks`) بدل تفريغها، وتحقق من `RemoteIpAddress` الفعلي في بيئة النشر، وأضف اختبار/فحص دخاني يتحقق من أن حدود المعدل لكل IP. |
| QUA-04 | Medium | واجهة/Controller | `ECert/Views/Enrollments/Index.cshtml:141` | زر «إصدار» شهادة يوجّه إلى `Certificates/Create` وهذا الإجراء **غير موجود** (`CertificatesController` يملك `Issue`/`IssueBulk` فقط، الأسطر 131/176/186) ⇒ رابط ميت (404) في الشاشة الجديدة. | غيّر الوجهة إلى `Certificates/Issue` (مع اختيار الطالب) أو إلى `Registrations/Details`، وأضف اختبار دخاني يتحقق من أن كل رابط في الشاشات الجديدة يُرجع 200. |

---

## 3) جدول النتائج المنخفضة (Low) — تحسينات ودفاع في العمق

| المعرف | الفئة | الموقع (ملف:سطر) | الوصف | الإصلاح المقترح |
|---|---|---|---|---|
| SEC-09 | OTP / تزامن | `StudentOtpService.cs:134-145` | عدّاد المحاولات قراءة-تعديل-كتابة بلا تحكم تزامن؛ طلبات متوازية قد تتجاوز `MaxAttempts=5` نظرياً (تأثير محدود: رمز 6 أرقام + نافذة إرسال 5/15 دقيقة). | استخدم `ExecuteUpdate` ذرياً (`SET Attempts = Attempts + 1 WHERE … AND Attempts < 5`). |
| SEC-10 | تسريب رمز | `StudentMessageSender.cs:64` | رمز OTP يوضع في **عنوان** رسالة البريد (`subject = "رمز الدخول… {code}"`) فيظهر في معاينات الإشعارات وشاشات القفل. | انقل الرمز إلى متن الرسالة فقط. |
| SEC-11 | تعداد حسابات | `StudentLoginService.cs:43-61` | التعليق يدّعي تطابق التوقيت، لكن المسار الحقيقي يكتب صفاً ويجري طلب HTTP خارجي (WhatsApp/Resend) بينما المسار الوهمي (`IssueDecoy`) يعود فوراً؛ كما تختلف الرسالة عند فشل القناة («قناة واتساب غير مفعّلة») بين معرِّف معروف ومجهول ⇒ تعداد هواتف الطلاب بالتوقيت/الرسالة. نظري لكنه يخالف نية الكود. | أرسل دائماً رسالة واحدة موحّدة، وأجّل إرسال القناة إلى طابور خلفي، وأرجِع نفس النص لكل الحالات. |
| SEC-12 | OTP | `StudentOtpService.cs:94-110` | `DescribeAsync` (مسار «إعادة الإرسال») لا يتحقق من `ConsumedAt`/`ExpiresAt`، فيمكن إعادة استخدام رمز منتهٍ/مستهلك لتوليد رمز جديد (محدود بنافذة 5/15 دقيقة). | افحص `ConsumedAt == null && ExpiresAt > now` في `DescribeAsync`. |
| SEC-13 | أسرار/إعداد | `StudentOtpService.cs:39-47` | مفتاح HMAC لرمز OTP يُقرأ من `CERT_HMAC_SECRET`، وإن غاب يُشتق من سلسلة اتصال قاعدة البيانات ثم من ثابت نصي داخل الكود. عملياً لا يتحقق البديل الأخير (سلسلة الاتصال مضبوطة دائماً في Docker/Compose)، لكن المفتاح غير موثّق في `.env.example` ويُعاد استخدام سر قاعدة البيانات. | وثّق المتغيّر، وافشل عند الإقلاع إن غاب في الإنتاج (`Production`)، وافصل المفتاح عن سر القاعدة. |
| SEC-14 | ترويسة Host | `ECert/Controllers/PaymentsController.cs:43-48` + `ECert/appsettings.json` (`AllowedHosts: *`) | عند غياب `CertificateSecurity:PublicBaseUrl` يُبنى رابط تحقّق السند من `Request.Scheme/Host` ⇒ تلوّث ترويسة Host يجعل رمز QR للسند المطبوع يشير لنطاق المهاجم. | اضبط `AllowedHosts` بالنطاقات المعروفة واجعل `PublicBaseUrl` إلزامياً في الإنتاج. |
| SEC-15 | كوكيز | `ECert/Program.cs` (لا إعداد لمزوّد TempData) | رمز OTP في المرحلة الوسيطة يُخزَّن في كوكي TempData الافتراضي (HttpOnly لكنه غير `Secure` افتراضياً). يخفّفه HSTS + إعادة التوجيه إلى HTTPS (`Program.cs:403-411`). | اضبط `CookieTempDataProviderOptions.Cookie.SecurePolicy = Always` في غير التطوير. |
| SEC-16 | CSRF/API | `Controllers/Api/StudentPortalAuthApiController.cs:32-34,50-52,72-74`؛ `StudentPortalApiController.cs:104-106` | كل POST في واجهة الـAPI يتجاهل مضاد التزوير، والحاجز الوحيد هو `SameSite=Lax` للكوكي (`Program.cs:203`). يسمح نظرياً بـ«CSRF تسجيل دخول» (تسجيل ضحية في حساب المهاجم) و«CSRF خروج». | اقبل كتابة الـAPI بترويسة مخصّصة (مثل `X-Portal-Request`) أو رمز مضاد للتزوير في الترويسة، أو افصل توكن Bearer للجوال. |
| SEC-17 | Mass assignment | `BatchesManageController.cs:123-151` | `Create(CourseBatch batch)` يربط الكيان كاملاً ويحفظه، فيمكن إنشاء دفعة مباشرة بحالة `Open`/`Completed` أو `Cancelled` متجاوزاً `BatchStatuses.CanTransition`، وكذلك ضبط `CreatedAt`. يلزم صلاحية `manage-batches` (موظف موثوق) لذا الأثر محدود. | استخدم ViewModel صريحاً، وافرض `Status = Draft` عند الإنشاء، ومرّر الحالة عبر `ChangeStatus` فقط. |
| QUA-05 | نطاق/دقة | `DashboardController.cs:30` | `TotalTrainees = _db.Students.CountAsync()` بدون `InScope(User)` ويشمل الطلاب المدموجين، بخلاف بقية عدّادات اللوحة. | استخدم `_db.Students.Where(s => s.Status != StudentStatuses.Merged)` مع ترشيح النطاق (عبر طلاب لهم قيود في دورات مسموحة). |
| QUA-06 | أداء/حتمية | `StudentPortalService.cs:31` و`:211-212` | `s.Email.ToLower() == key` يمنع استخدام الفهرس (`IX_Students_Email` غير فريد) ويسبب مسحاً كاملاً؛ وعند تكرار البريد (غير ممنوع على مستوى القاعدة) يُرجع `FirstOrDefault` بلا ترتيب ⇒ هوية غير حتمية عند الدخول بالبريد. | طبّع البريد عند الكتابة (عمود موحّد أو `utf8mb4_0900_ai_ci`)، واجعل `Email` فريداً، واستخدم مقارنة مباشرة (`==`) لتعمل مع الفهرس. |
| QUA-07 | نمو الجداول | `StudentPortalSchemaMigrationService.cs:20-37` | جدول `StudentOtpChallenges` لا يُنظَّف أبداً (لا حذف للمنتهي) ⇒ نمو غير محدود وتراكم PII (الهاتف/البريد/IP). | أضف حذفاً دورياً في `SeatHoldSweeperService` (مثلاً أقدم من 7 أيام). |
| QUA-08 | كود ميت/تكرار | `ApplicationsController.cs:16-22` (حقل `_audit` غير مستخدم)؛ `StudentsController.cs:227` (`returnUrl` غير مستخدم)؛ `StudentPortalService.cs:167-177` (وصول `Registration.Course` دون `Include` فيسقط دائماً على البديل)؛ `StudentDirectoryService.cs:56-62` (شرط `s.Phone == string.Empty` ميت عملياً)؛ تكرار `FollowMergeAsync` في خدمتين، وتكرار منتقي الدفعات/الدورات في `ApplicationsController:263-279` و`EnrollmentsController:144-160` و`BatchesManageController:412-419` | تشويش وصيانة مزدوجة وتناقض محتمل مستقبلاً. | احذف الأعضاء غير المستخدمة، ووحّد منتقي الدفعات/الدورات و`FollowMergeAsync` في خدمة واحدة. |
| QUA-09 | اتساق | `PaymentsController.cs:95,112,224,306` | استخدام سلاسل نصية سحرية `"manage-payments"` بدل `AdminPermissions.ManagePayments` المستخدم في بقية الملف (`:61,88`). | استخدم الثابت. |
| QUA-10 | استعلامات غير محدودة | `BatchesManageController.cs:63-65`، `ApplicationsController.cs:62-65` (`Take(500)` بلا ترقيم صفحات) | تحميل كل الدفعات/حتى 500 طلب في صفحة واحدة؛ كما أن `BatchesManage/Details` يجمع Enrollments+Applications+Students في استعلام واحد (تضخّم ديكارتي محتمل). | أضف ترقيماً/`Take` مع واجهة صفحات، وفكّك الاستعلامات الثقيلة إلى استعلامات منفصلة. |

---

## 4) ما تم التحقق منه ولم يُعثر فيه على مشكلة

- **المصادقة والصلاحيات على كل Controller جديد:** `Applications`, `BatchesManage`, `Students`, `Enrollments` كلها `[Authorize]` + فحص صلاحية صريح لكل Action، وكل Action يتحقق من `User.CanAccessCourse(...)` قبل التعديل (مثال: `ApplicationsController.cs:101-105`, `EnrollmentsController.cs:91`, `BatchesManageController.cs:251`). لا يوجد Action كتابة بلا فحص.
- **فصل جلسة الطالب عن الموظف:** مخطط كوكي مستقل (`Services/StudentAuth.cs:12-13`, `Program.cs:194-232`)، وبوابة الطالب `[Authorize(AuthenticationSchemes = StudentAuth.Scheme)]`؛ ولا يمكن لجلسة طالب فتح لوحة الإدارة ولا العكس (مغطّى باختبار `StudentPortalTests.cs:286`).
- **CSRF على كل POST جديد:** إمّا `[ValidateAntiForgeryToken]` صريح (`ApplicationsController`، `EnrollmentsController`، `StudentsController`، `BatchesManageController`، `StudentPortalController.UpdateEmail`، `StudentAuthController`) أو رمز تلقائي من Form Tag Helper (النماذج ذات `asp-action`، و`_ViewImports` يسجّل Tag Helpers). جميع نماذج الشاشات الجديدة تحمل `@Html.AntiForgeryToken()` صراحةً.
- **IDOR في بوابة الطالب:** كل قراءة تمرّ بـ`StudentPortalService` بهوية الطالب من الكوكي (`StudentPortalService.cs:224-235`)، و`GetCourseAsync` يفلتر بـ`r.StudentId == studentId` قبل مطابقة `registrationId` (`:101-106`) ⇒ لا وصول لسجل طالب آخر بتغيير الرقم في الرابط. نفس المنطق في `GetPaymentsAsync`/`GetInvoicesAsync`/`GetCertificatesAsync`/`GetApplicationsAsync`.
- **OTP (التوليد/التخزين/الانتهاء/الحدود):** رمز 6 أرقام من `RandomNumberGenerator` (`StudentOtpService.cs:70`)، تخزين HMAC فقط (`:76`)، صلاحية 5 دقائق (`:23,77`)، استخدام لمرة واحدة وإبطال الرموز السابقة عند طلب جديد (`:66-68,147`)، سقف 5 محاولات (`:134-145`)، سقف 5 إرسالات/15 دقيقة (`:57-63`)، مقارنة بزمن ثابت (`:138-139`)، ورموز وهمية للمعرّفات المجهولة (`:89-91`) مع حدّ معدل `student-otp` على كل مسارات الدخول (`Program.cs:260-269`, `StudentAuthController.cs:38,83,123`, `StudentPortalAuthApiController.cs:34,52`). لا يُسجَّل الرمز في السجلات.
- **حقن SQL / EF:** لا استعلام SQL واحد يدمج مدخلات مستخدم؛ الاستعلامات الخام إما نصوص ثابتة (خدمات الترحيل، إنشاء جدول DataProtection) أو مُعامَلة (`EnrollmentWorkflowService.cs:769-778`, `PaymentsController.cs:198-210` و`LockInvoiceRowAsync`)، وكل استعلامات EF مبنية على تعبيرات LINQ ⇒ لا حقن.
- **سلامة المدفوعات:** المبلغ يُتحقق منه `> 0` و`<= المتبقي` (`PaymentsController.cs:129-146`)، وقفل صف الفاتورة + إعادة الفحص داخل معاملة يمنع الدفع الزائد المتزامن (`:160-174`)، والإلغاء مقفل بصف الدفعة/الدفع مع حاجز «ملغاة مسبقاً» (idempotent) وإبطال معرّف السند العام (`:302-356`)، وإعادة حساب الرصيد مشتقّة من مجموع الدفعات ناقص المرتجعات (`:297-314`). المبالغ في الفواتير لا تُقرأ من العميل (اختيار الشهادة مجرد علم، والسعر من قاعدة البيانات — `RegistrationController.cs:282-290`).
- **السعة والمقاعد:** مصدر واحد لحساب الإشغال (`BatchCapacityService.cs`)، `FOR UPDATE` على صف الدفعة في مسارات الإرسال/القبول/النقل، ومنع الإغلاق/الإلغاء مع قيود أو طلبات مفتوحة (`EnrollmentWorkflowService.cs:430-445,480-494`).
- **الأسرار في المستودع:** `appsettings*.json` لا تحوي أي قيمة سرية (الحقول فارغة)، `.env` مُستثنى في `.gitignore`، و`.env.example` يحتوي أسماء مفاتيح فقط بلا قيم. لا توجد مفاتيح مكتوبة في الكود عدا الثابت الاحتياطي لـHMAC المذكور في SEC-13.
- **كوكيز/HTTPS/HSTS/الترويسات:** الكوكيز `HttpOnly` + `SameSite=Lax` + `Secure` في غير التطوير (`Program.cs:137-141,202-206`)، `UseHsts` + `UseHttpsRedirection` خارج التطوير مع استثناء `/health` (`:403-411`)، وترويسات `nosniff`/`X-Frame-Options: DENY`/CSP مع `frame-ancestors 'none'`/`Referrer-Policy` (`:432-439`).
- **XSS في Razor:** لا `Html.Raw` في أي شاشة جديدة عدا تسلسل JSON لرمز الدولة/البادئات في `Registration/Register.cshtml:224-227` (بيانات إدارية، خطر نظري فقط)؛ وكل مخرجات أسماء/ملاحظات المستخدمين مُرمَّزة تلقائياً.
- **الترحيل الإضافي:** `EnrollmentSchemaMigrationService` و`StudentPortalSchemaMigrationService` إضافيان/idempotent (`CREATE TABLE IF NOT EXISTS`, فحص الأعمدة/الفهارس قبل الإنشاء)، وترتيب التشغيل صحيح في `Program.cs:379-383` (جداول الدفعات/الطلاب قبل جدول رموز OTP الذي يشير إليها بمفتاح أجنبي)، ويُعالَج الهاتف الفارغ في الترحيل بمفتاح اصطناعي (`:231-234`) فلا يخرق فهرس `Phone` الفريد.
- **دمج الهويات:** فحوص تعارض الدفعات قبل الدمج، وإبطال رموز OTP غير المستهلكة، وكتابة سجل تدقيق (`StudentMergeService.cs:51-85`).
- **التدقيق للعمليات الحساسة:** قبول/رفض/إلغاء/إعادة فتح الطلبات، سحب/نقل القيود، إغلاق الدفعات، تعديل/دمج الطلاب، إنشاء/تعديل/نسخ/تغيير حالة الدفعات، وإنشاء/إلغاء/حذف الدفعات المالية — كلها تُسجَّل (الاستثناء الوحيد: تغيير بريد بوابة الطالب، SEC-05).
- **رفع الملفات:** لا يوجد أي مسار رفع ملفات أو شهادات مرفوعة في الكود الجديد (الشهادات تُولَّد PDF من قوالب) ⇒ لا مخاطر رفع.

---

## 5) فجوات الاختبار الموصى بها

البنية الاختبارية جيدة (تطبيق حقيقي + MySQL مؤقت، بلا تزييف: `ECert.Tests/Infrastructure/TestAppFactory.cs`)، وتغطي المسارات السعيدة لدورة الحياة والبوابة. الفجوات المؤثرة:

1. **اختبار انحدار لثغرة SEC-01:** تسجيل عام برقم هاتف طالب قائم مع بريد مختلف ⇒ يجب أن يبقى `student.Email` كما هو. (حالياً `StudentPortalTests.cs:268` يختبر تغيير البريد من داخل البوابة فقط، و`EnrollmentWorkflowTests.cs:54` يثبّت إعادة استخدام الطالب بلا فحص البريد.)
2. **اختبارات نطاق الدورات للـControllers الجديدة:** لا شيء في `CourseScopeTests.cs` يغطي `Students/Index`, `Students/Details`, `Applications/*`, `Enrollments/*`, `BatchesManage/*` — بينما التغطية الحالية للفواتير/المدفوعات/التسجيلات فقط. أضف على الأقل: مستخدم مقيَّد لا يرى طالباً خارج نطاقه ولا يفتح طلبه/دفعته.
3. **اختبارات التزامن:** قبول مزدوج لنفس الطلب، دفعتان متزامنتان على نفس الفاتورة، ترقية قائمة انتظار متزامنة مع سحب قيد، وتسجيلان متزامنان (للتحقق من SEC-03/SEC-04/QUA-03).
4. **اختبار سعر الدفعة:** دفعة بـ`PriceOverride` ⇒ يجب أن تكون فاتورة القبول بالنفس السعر (QUA-01).
5. **اختبار ترحيل الهاتف:** تسجيل قديم بهاتف محلي (`07…`) ⇒ يجب أن يجد البوابة بهاتف `+967…` (QUA-02).
6. **اختبارات OTP الإضافية:** إعادة الإرسال برمز مستهلك/منتهٍ، تجاوز الحد ⇒ 429، وتنظيف الرموز المنتهية.
7. **اختبارات الواجهة:** فحص دخاني لكل رابط في الشاشات الجديدة (كان سيكشف `Certificates/Create` الميت، QUA-04)، واختبار وجود رمز مضاد للتزوير في كل نموذج POST جديد.
8. **اختبار إعادة التوجيه:** `returnUrl` خارجي في مسارات القبول/السحب ⇒ يجب أن يُرفض (SEC-07).
9. **اختبار الخلفية:** تشغيل `SeatHoldSweeperService`/`ExpireOverdueHoldsAsync` مرة واحدة على بيانات مستحقة والتأكد من تحرير المقعد والترقية.

---

## 6) الخلاصة والتوصية

الأساس الأمني للميزة الجديدة سليم (فصل الجلسات، فحص الصلاحيات لكل Action، مضاد التزوير، تقييد نطاق الاستعلامات، OTP محكم، وعدم وجود حقن SQL أو أسرار في المستودع). المطلوب قبل الرفع هو إغلاق مسار الاستيلاء على حساب الطالب عبر نموذج التسجيل العام (SEC-01)، وإعادة ترشيح دليل الطلاب بالنطاق (SEC-02)، ثم معالجة سباقات القبول/الترقية (SEC-03/SEC-04) وتجاوز سعر الدفعة (QUA-01) في نفس الدورة أو الدورة التالية على الأكثر.

---

## 7) حالة المعالجة بعد المراجعة

تمت معالجة النتائج التالية والتحقق منها ببناء ناجح واختبارات كاملة:

| المعرف | الحالة | التغيير |
|---|---|---|
| SEC-01 | مغلق | `StudentDirectoryService.ApplyProfile` يملأ الحقول الفارغة فقط؛ لا يستبدل بريد/اسم هوية قائمة. اختبار انحدار في `EnrollmentWorkflowTests`. |
| SEC-02 | مغلق | `StudentsController.Index` يرشّح بنطاق الدورات. اختبار نطاق في `CourseScopeTests`. |
| SEC-03 | مغلق | إعادة تحميل الطلب بعد قفل صف الدفعة قبل `ApproveCoreAsync`. |
| SEC-04 | مغلق | قفل صف الدفعة قبل ترقية قائمة الانتظار في الإلغاء/الانسحاب/انتهاء المهلة، ومعاملة واحدة لـ`ExpireOverdueHoldsAsync`. |
| SEC-05 | معالجة جزئية | تسجيل تدقيق لتغيير بريد البوابة؛ ما زال التحقق الثنائي قبل التغيير توصية مستقبلية. |
| SEC-06 | مغلق | `Enrollments` تعتمد صلاحيات التسجيلات فقط، وأضيف القسم إلى `SectionAccess`/`SectionLabels`. |
| SEC-07 | مغلق | كل `returnUrl` في الطلبات/القيود يمر عبر `Url.IsLocalUrl`. |
| SEC-10 | مغلق | رمز OTP أُزيل من عنوان البريد. |
| SEC-12 | مغلق | `DescribeAsync` يرفض الرموز المستهلكة أو المنتهية. |
| QUA-01 | مغلق | فاتورة القبول تستخدم `CourseBatch.PriceOverride` عند وجوده. اختبار سعر في `EnrollmentWorkflowTests`. |
| QUA-02 | مغلق للصفوف الجديدة | الترحيل يخزّن الهاتف بصيغة `PhoneNumbers.Normalize`؛ يلزم سكربت تصحيح للصفوف القديمة في قاعدة قائمة. |
| QUA-04 | مغلق | رابط إصدار الشهادة يشير إلى `Certificates/Issue`. |
| QUA-05 | مغلق | عدّاد المتدربين يستبعد المدموجين ويحترم نطاق الدورات. |

**النتيجة النهائية:** `dotnet build` ناجح (0 أخطاء)، و`dotnet test` أخير: **360 ناجحاً، 0 فاشل، 0 متجاوز**.

**توصيات متبقية قبل الإنتاج:** SEC-08 (عناوين الوسيط/ForwardedHeaders حسب بيئة النشر)، SEC-09/SEC-11/SEC-13–SEC-17، QUA-03 (تسلسل الأرقام تحت التزامن)، QUA-06–QUA-10، وسكربت تطبيع هواتف الطلاب القديمة. لا يوجد أي منها حاجزاً أمام الرفع، لكن يُنصح بمعالجتها في الدورة التالية.

---

## 8) إضافة مصادقة كلمة المرور لبوابة الطالب

تم تنفيذ التدفق القياسي دون إزالة OTP:

- `Students.PasswordHash` (BCrypt) و`PasswordUpdatedAt`؛ لا يوجد نص صريح لكلمة المرور.
- OTP مرتبط بالغرض (`Login`/`Setup`/`Reset`/`Change`) ومخزّن في `StudentOtpChallenges.Purpose`.
- أول دخول/حساب بلا كلمة مرور: OTP إلزامي ثم `/portal/set-password`؛ لا كوكي بوابة قبل الضبط.
- الدخول اليومي: `/portal/login` بالمعرّف + كلمة المرور، وكوكي 30 يوماً مع `SlidingExpiration`.
- تغيير كلمة المرور من `/portal/profile` يتطلب كلمة المرور الحالية وOTP، ويعيد إصدار كوكي الجهاز الحالي.
- استعادة كلمة المرور: `/portal/forgot-password` ثم OTP ثم `/portal/reset-password`.
- `/api/portal/auth` يدعم `request-code` و`verify-code` و`login` و`set-password` و`refresh` و`logout`.
- Refresh tokens مخزنة كـ SHA-256 فقط في `StudentRefreshTokens`، وتدور عند كل استخدام (60 يوماً).
- `OnValidatePrincipal` يرفض الكوكيز القديمة/غير المطابقة لبصمة كلمة المرور، و`StudentAuthService` يبطل refresh tokens عند تغيير/إعادة تعيين كلمة المرور.
- اختبارات التدفق: `StudentPasswordAuthTests` (7 حالات) وتحديث `SeedPortalStudentAsync` بكلمة مرور افتراضية مع إمكانية `password: null` لاختبار التفعيل الأول.

**نتيجة التحقق:** `dotnet build` ناجح، و`dotnet test` كامل: **360 ناجحاً، 0 فاشل، 0 متجاوز**.
