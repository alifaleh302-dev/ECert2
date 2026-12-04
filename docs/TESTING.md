# دليل الاختبارات في ECert

هذا الدليل يشرح كيفية تجهيز بيئة الاختبار وتشغيلها بأمان. الاختبارات ليست وحدات معزولة
بـ Mocks؛ بل تشغّل التطبيق الحقيقي (`Program`, الـ Middleware, الـ Controllers) على قاعدة
MySQL حقيقية تُنشأ وتُحذف لكل تشغيل.

> المرجع المعماري الكامل هو `AGENTS.md` (الأقسام 2، 11، 14، 15، 17). هذا الملف يكمّله
> ولا يكرّره.

---

## 1. المتطلبات المسبقة

- **.NET SDK 10** (`net10.0`). إذا لم يكن `dotnet` في `PATH` فاستخدم مساره الكامل، مثل
  `/workspace/.dotnet/dotnet` أو `$HOME/.dotnet/dotnet`.
- **MySQL 8** أو MariaDB. الاختبارات تتصل بخادم حقيقي وتحتاج مستخدماً يملك صلاحية إنشاء
  وحذف قواعد باسم `ecert_test_%`.
- **bash** لتشغيل السكربتات.
- **Docker** اختياري: يُستخدم فقط إذا لم يكن هناك خادم MySQL جاهز.

حزم الاختبار المستخدمة:

| الحزمة | الإصدار |
|--------|---------|
| `Microsoft.NET.Test.Sdk` | 18.12.0 |
| `xunit` | 2.9.3 |
| `xunit.runner.visualstudio` | 3.1.5 (يدعم xunit v2) |
| `coverlet.collector` | 10.1.1 |
| `coverlet.msbuild` | 10.1.1 |

---

## 2. تجهيز قاعدة البيانات

### 2.1 باستخدام Docker (موصى به للتطوير)

```bash
./scripts/dev-db.sh
```

- إذا وُجد خادم MySQL يستجيب بالفعل على `127.0.0.1:3306` بنفس بيانات الدخول، **يُعاد
  استخدامه** ولا يُشغَّل حاوية جديدة.
- وإلا يُنشئ/يعيد تشغيل حاوية اسمها `ecert-mysql` من الصورة `mysql:8.0` بمنفذ `3306`.
- في الحالتين يُنشئ قاعدة `ecert` إن لم تكن موجودة. السكربت **idempotent** ويمكن تشغيله
  أكثر من مرة بأمان.

### 2.2 انتظار جاهزية الخادم

```bash
./scripts/wait-for-db.sh
```

ينتظر حتى ينجح `mysqladmin ping` (المهلة الافتراضية 120 ثانية، ويمكن تغييرها بـ
`DB_WAIT_TIMEOUT`). يعمل من أي مجلد.

### 2.3 باستخدام خادم MySQL موجود

لا حاجة لـ Docker. وجّه الاختبارات إلى خادمك عبر متغيرات البيئة في القسم التالي، وتأكد
من أن المستخدم يملك صلاحية إنشاء/حذف قواعد `ecert_test_%`.

---

## 3. متغيرات البيئة

| المتغير | الافتراضي | الغرض |
|---------|-----------|-------|
| `ECERT_TEST_MYSQL_SERVER` | `127.0.0.1` | عنوان خادم MySQL |
| `ECERT_TEST_MYSQL_PORT` | `3306` | المنفذ |
| `ECERT_TEST_MYSQL_USER` | `ecert` | المستخدم |
| `ECERT_TEST_MYSQL_PASSWORD` | `ecertpass` | كلمة المرور |
| `ECERT_TEST_LOCK` | `/workspace/.test.lock` | ملف القفل المشترك بين التشغيلات |
| `DOTNET` | `dotnet` | مسار تنفيذ .NET |
| `ECERT_COVERAGE_DIR` | `./artifacts/coverage` | مجلد تقرير التغطية |
| `ECERT_COVERAGE_THRESHOLD` | `0` | حد أدنى لنسبة تغطية الأسطر (٪) |
| `ECERT_COVERAGE_STRICT` | `0` | `1` = أفشل التشغيل إذا نزلت التغطية عن الحد |

مثال:

```bash
export ECERT_TEST_MYSQL_SERVER=127.0.0.1
export ECERT_TEST_MYSQL_PORT=3306
export ECERT_TEST_MYSQL_USER=ecert
export ECERT_TEST_MYSQL_PASSWORD=ecertpass
```

> لا تضع أسراراً حقيقية في أي ملف داخل المستودع. استخدم متغيرات البيئة فقط.

---

## 4. قاعدة التنفيذ التسلسلي (مهمة جداً)

**لا تشغّل أكثر من مجموعة اختبارات في الوقت نفسه.** كل تشغيل ينشئ قواعد `ecert_test_<hex>`
على خادم MySQL مشترك، والتشغيل المتوازي يسبب تداخلاً وفشلاً غير حتمي.

لذلك:

- استخدم دائماً `./scripts/test.sh` الذي يلفّ التشغيل بـ `flock` على الملف
  `/workspace/.test.lock`.
- إذا شغّلت `dotnet test` يدوياً، فلفّه بالقفل:

```bash
flock /workspace/.test.lock -c 'dotnet test ECert.slnx'
```

- لا تطلق عمليتي `dotnet test` في وقت واحد، ولا تشغّل مجموعات قاعدة البيانات جنباً إلى جنب.
- لا تحذف قاعدة اختبار يدوياً أثناء التشغيل؛ الـ `AppFixture` يتولى التنظيف.

---

## 5. أوامر التشغيل

### 5.1 البناء

```bash
dotnet build ECert.slnx
```

يجب أن ينتهي بـ `0 Error(s)`.

### 5.2 المجموعة الكاملة (تسلسلياً)

```bash
./scripts/test.sh
```

السكربت:

1. يصدّر متغيرات `ECERT_TEST_MYSQL_*` (قابلة للتجاوز).
2. يبني `ECert.slnx`.
3. ينتظر القفل ثم يشغّل `dotnet test ECert.slnx --no-build` وحده.
4. يمرّر أي وسائط إضافية إلى `dotnet test`.

أمثلة:

```bash
# مجموعة فرعية
./scripts/test.sh --filter "FullyQualifiedName~Concurrency"

# مع تفاصيل أكثر
./scripts/test.sh --logger "console;verbosity=detailed"
```

### 5.3 تشغيل يدوي مع القفل

```bash
export ECERT_TEST_MYSQL_SERVER=127.0.0.1
export ECERT_TEST_MYSQL_PORT=3306
export ECERT_TEST_MYSQL_USER=ecert
export ECERT_TEST_MYSQL_PASSWORD=ecertpass

flock /workspace/.test.lock -c 'dotnet test ECert.slnx'
```

---

## 6. التغطية (Coverage)

```bash
./scripts/test-coverage.sh
```

- يجمع التغطية عبر `coverlet.collector` (`XPlat Code Coverage`).
- يكتب التقرير تحت `./artifacts/coverage` (يمكن تغييره بـ `ECERT_COVERAGE_DIR`).
- يطبع ملخص نسبة تغطية الأسطر من ملف `coverage.cobertura.xml`.
- الحد الافتراضي `0`، و**لا يفشل البناء** عند النزول عنه. لتفعيل الفشل:

```bash
ECERT_COVERAGE_THRESHOLD=60 ECERT_COVERAGE_STRICT=1 ./scripts/test-coverage.sh
```

يُشغَّل أيضاً تحت `flock` لأنه ينشئ قواعد اختبار حقيقية.

---

<a id="concurrency"></a>

## 7. اختبارات التزامن (`ECert.Tests/ConcurrencyTests.cs`)

تستخدم الخدمات الحقيقية على MySQL حقيقي، وكل مشارك في السباق يعمل على scope مستقل
(`DbContext` مستقل). لضمان الحتمية، بعض الاختبارات تحجز صف الدفعة خارجياً بـ
`SELECT ... FOR UPDATE` حتى يأخذ كل مشارك قراءته الأولية قبل تحرير القفل؛ وهذا يحاكي
التداخل الذي قد يحدث على خادم بطيء أو محمّل.

### 7.1 ثوابت مُثبتة (اختبارات ناجحة)

| السيناريو | الثابت |
|-----------|--------|
| دفعان متزامنان على فاتورة واحدة | لا يتجاوز `PaidAmount` إجمالي الفاتورة، ولا يصبح المتبقي سالباً. آلية الحماية: قفل صف الفاتورة ثم `Reload` **داخل** المعاملة (أول قراءة بعد القفل)، لذا يرى الطلب الثاني الرصيد المحدّث. |
| سحب + ترقية قائمة الانتظار معاً | لا تتجاوز المقاعد المشغولة السعة، ولا توجد ترقية مزدوجة. قفل صف الدفعة يجعل العمليتين متسلسلتين. |
| تقديمات متزامنة إلى **نفس** الدفعة | أرقام الطلبات (`ApplicationNumber`) فريدة. آلية التسلسل: قفل صف الدفعة في `SubmitAsync`، وكل قراءة بعده ترى الطلب السابق (`READ COMMITTED`). |
| موافقتان متزامنتان على طلب واحد | قيد واحد وفاتورة واحدة. `ApproveAsync` يعمل الآن بـ`READ COMMITTED`: بعد قفل صف الدفعة يعيد `ReloadAsync` قراءة المرحلة المحدّثة، فيعود الطلب الثاني مبكراً من `ApproveCoreAsync`. |
| تقديمات متزامنة إلى **دفعات مختلفة** | أرقام الطلبات وأرقام الطلاب فريدة، وكل تقديم ينجح. آلية التسلسل: خدمة `NumberSequenceService` تخصص الرقم من صف عدّاد واحد مقفول داخل المعاملة (انظر 7.3). |

### 7.2 أخطاء أُصلحت في الموجة 1

كانت الاختبارات تكشف خطأين حقيقيين، وأُصلحا بجعل معاملات سير القبول `READ COMMITTED`
(`EnrollmentWorkflowService.BeginWorkflowTransactionAsync`) بدل `REPEATABLE READ`:

1. **البيع الزائد للدفعات المحدودة** — `Concurrent_approvals_cannot_oversell_a_limited_batch`.
   مع سعة 1 وثلاثة اعتمادات متزامنة، كانت اللقطة تُؤخذ قبل قفل الدفعة فيرى كل طلب 0 مقاعد.
   الآن كل قراءة بعد القفل ترى المقاعد المثبتة، فيُحوَّل الطلبان الآخران إلى قائمة الانتظار.
2. **تكرار أرقام القيود** — `Concurrent_approvals_in_the_same_batch_must_get_unique_registration_numbers`.
   كان `NextEnrollmentNumberAsync` يقرأ لقطة قديمة فيولّد `REG-2026-00001` ست مرات.
   الآن يرى كل اعتماد القيد السابق بعد القفل، والأرقام فريدة. أُضيف لاحقاً فهرس فريد
   على `RequestNumber` في الموجة 2 (انظر 7.3).

### 7.3 أُصلح في الموجة 2: تعارض مولّدات الأرقام بين الدفعات

كان `Concurrent_submissions_to_different_batches_never_persist_duplicate_application_numbers`
يكشف تصادم مولّدات `max+1` (`StudentNumber` و`ApplicationNumber`) بين دفعات مختلفة، فيفشل
بعض التقديمات بـ `DbUpdateException` (مفتاح مكرر). أُزيلت المولّدات الثلاثة واستُبدلت بخدمة
`NumberSequenceService` واحدة:

- جدول `NumberSequences` بمفتاح مركّب `(Name, Year)` وعدّاد `NextValue`.
- التخصيص داخل معاملة، بـ`INSERT ... ON DUPLICATE KEY UPDATE NextValue = NextValue + 1`
  ثم `SELECT`، فيحمل الصف قفلاً يمنع تكرار الرقم عبر الدفعات.
- المعاملة المحلية تُفتح بـ`READ COMMITTED` حتى يرى `SELECT` قيمة الصف بعد تحديث متزامن؛
  `REPEATABLE READ` قد يعيد قيمة اللقطة السابقة.
- عند أول استخدام يُبذر العدّاد من أعلى رقم موجود لذلك البادئة، فلا يتصادم مع البيانات القديمة.
- ترحيلات البيانات القديمة (`EnrollmentSchemaMigrationService`) تستخدم الخدمة نفسها، فلا
  تنشئ رقماً خارج العدّاد وتسبب تصادماً لاحقاً.
- أُضيف فهرس فريد `UX_Registrations_RequestNumber` كشبكة أمان (يُنشأ فقط عند خلو العمود من
  التكرار، بعد تضييقه إلى `VARCHAR(40)` عند الحاجة).

الاختبار الآن يؤكد **نجاح كل التقديمات** ووجود `count` طلباً بأرقام فريدة، لا مجرد عدم حفظ
تكرار.

---

## 8. استكشاف الأخطاء

| العرض | السبب المحتمل | الحل |
|-------|---------------|------|
| `Connection refused` عند بدء الاختبارات | لا يوجد MySQL على المنفذ | `./scripts/dev-db.sh` ثم `./scripts/wait-for-db.sh` |
| `Access denied for user` | بيانات دخول خاطئة | صحّح `ECERT_TEST_MYSQL_USER/PASSWORD` |
| `Can't create database` | المستخدم لا يملك الصلاحية | امنح المستخدم صلاحية إنشاء/حذف قواعد `ecert_test_%` |
| فشل غير حتمي / تداخل | تشغيلان متوازيان | استخدم `./scripts/test.sh` أو `flock` |
| الانتظار طويلاً عند البدء | تشغيل آخر يملك القفل | انتظر انتهاءه؛ لا تحذف ملف القفل أثناء التشغيل |
| بقاء قواعد `ecert_test_*` | تشغيل أُوقف بالقوة | احذفها يدوياً بعد التأكد من عدم وجود تشغيل نشط |
| `VSTEST_ARTIFACTS_DIRECTORY ... outdated Microsoft.NET.Test.Sdk` | رسالة معلوماتية من منصة الاختبار عند غياب المتغير | غير ضارة؛ السكربتات تضبطه تلقائياً. يدوياً: `export VSTEST_ARTIFACTS_DIRECTORY=/tmp/vstest-artifacts` |
| `dotnet: command not found` | .NET ليس في `PATH` | `export PATH=/workspace/.dotnet:$PATH` أو مرّر `DOTNET=/path/to/dotnet` |
| `No antiforgery token found` | صفحة تغيّرت أو تحوّل إلى تسجيل الدخول | تحقق من صلاحيات الحساب ومن بقاء نموذج الصفحة |
| `429 Too Many Requests` | حد المعدل على المسارات العامة | الاختبارات تضيف `X-Forwarded-For` عشوائياً؛ لا تعطّل الحد |

---

## 9. عزل البيانات

- كل اختبار ينشئ دورة/دفعة/طالباً بأسماء وهواتف فريدة (`Guid`)، ولا يعتمد على ترتيب
  الاختبارات أو على صف قابل للتعديل في البيانات المزروعة.
- `AppFixture` يشغّل نسخة تطبيق واحدة لكل collection على قاعدة مؤقتة، ويحذفها عند
  التخلص. جميع اختبارات التكامل تنضم إلى `[Collection(AppCollection.Name)]`.
- `WithDbAsync` يفتح scope جديداً للاستعلام المباشر. استخدم `CreateCourseAsync`،
  `CreateInvoiceAsync`، و`SeedPortalStudentAsync` بدل تكرار الإعداد.

---

## 10. المراجع

- `AGENTS.md` — القسم 2 (الأوامر)، القسم 11 (الثوابت)، القسم 14 (أنماط الاختبار)،
  القسم 15 (محاذير EF Core مع MySQL)، القسم 17 (سياسة Git والتسليم).
- `ECert.Tests/AppFixture.cs` — fixture المشترك وخريطة الأقسام.
- `ECert.Tests/Infrastructure/TestAppFactory.cs` — قاعدة مؤقتة وإعداد الاختبار.
- `ECert.Tests/Infrastructure/AppClient.cs` — عميل HTTP واعٍ للكوكيز وCSRF.
- `ECert.Tests/ConcurrencyTests.cs` — اختبارات التزامن والأخطاء الموثقة.
