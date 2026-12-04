# دليل المساهمة — Contributing

اقرأ [`AGENTS.md`](AGENTS.md) أولاً؛ فهو المرجع المعماري وقواعد العمل. يطبّق هذا الدليل على
البشر والوكلاء على حد سواء.

Read [`AGENTS.md`](AGENTS.md) first. It is the architectural reference and the working rules
for humans and agents alike.

## الفروع — Branch Naming

- `feat/<short-topic>` — ميزة جديدة.
- `fix/<short-topic>` — إصلاح خطأ.
- `chore/<short-topic>` — صيانة أو إعدادات.
- `docs/<short-topic>` — توثيق فقط.
- `ci/<short-topic>` — تغييرات CI/CD فقط.

استخدم أحرفاً صغيرة وشرطات، ولا تعمل مباشرة على `main`.

## رسائل الـCommit — Conventional Commits

اتبع صيغة `type(scope): summary`، مثل:

```text
feat(portal): add invoice download button
fix(enrollment): release seat when application expires
ci(workflows): cache NuGet packages
docs(contributing): document branch naming
```

الأنواع الشائعة: `feat`, `fix`, `perf`, `refactor`, `test`, `docs`, `ci`, `chore`, `build`.
اكتب الملخص بصيغة الأمر وبالإنجليزية، وأضف تفاصيل في متن الرسالة عند الحاجة.

## البناء والاختبار — Build and Test

من جذر المستودع:

```bash
dotnet restore ECert.slnx
dotnet build ECert.slnx

export ECERT_TEST_MYSQL_SERVER=127.0.0.1
export ECERT_TEST_MYSQL_PORT=3306
export ECERT_TEST_MYSQL_USER=ecert
export ECERT_TEST_MYSQL_PASSWORD=ecertpass
dotnet test ECert.slnx
```

- يجب أن يملك مستخدم الاختبار صلاحية إنشاء وحذف قواعد باسم `ecert_test_%`.
- لا تشغّل أكثر من مجموعة اختبارات في وقت واحد؛ الاختبارات تشارك خادم MySQL.
- المشروع لا يستخدم EF Migrations؛ لا تشغّل `dotnet ef migrations`.

## قائمة تحقق PR — Pull Request Checklist

- [ ] البناء ينجح: `dotnet build ECert.slnx` بلا أخطاء.
- [ ] مجموعة الاختبارات كاملة تنجح (471/471 في آخر خط أساس موثّق).
- [ ] لم تُكسر ثوابت [`AGENTS.md`](AGENTS.md) §11: انتقالات الدفعات، تحرير المقاعد، قائمة الانتظار، الدمج، والصلاحيات.
- [ ] صلاحيات الخادم مضافة في `AdminPermissions.Catalog` و`SectionAccess` عند إضافة شاشة.
- [ ] كل POST محمي بـ`[ValidateAntiForgeryToken]`، والمسارات العامة تحت Rate Limiting.
- [ ] لا أسرار جديدة في الكود أو `appsettings*.json` أو workflows؛ الأسرار عبر متغيرات البيئة.
- [ ] لا ملفات `.env` أو `wwwroot/uploads` أو قواعد بيانات أو نسخ احتياطية مضافة إلى Git.
- [ ] التغيير محدود النطاق، ولا ملفات توثيق أو مخرجات build غير مطلوبة.
- [ ] تم تحديث الاختبار المقابل عند تغيير السلوك.

## الأمان — Security

لا تُرسل أسراراً في PR أو Issue. أبلغ عن الثغرات عبر
[`SECURITY.md`](SECURITY.md) وتبويب **Security** في GitHub.

Never commit secrets. Report vulnerabilities privately as described in [`SECURITY.md`](SECURITY.md).

## الدمج — Merging

لا دفع مباشر إلى `main`. كل تغيير يمر عبر فرع وPR، مع مراجعة ونجاح بوابات CI:
`CI` (بناء واختبار)، `CodeQL`، و`Dependency Review`.

Direct pushes to `main` are not allowed. Every change goes through a branch and a pull
request that must pass the CI, CodeQL, and dependency-review gates.
