# ECert Mobile API — عقد الإصدار الأول

هذا المستند هو العقد بين تطبيق الموبايل وخدمة ECert. التطبيق يعتمد على JSON فقط،
ولا يعتمد على Razor أو الكوكيز. الكوكيز تبقى مدعومة للويب أثناء فترة الانتقال.

## 1. المصادقة

### 1.1 تسجيل الدخول

`POST /api/portal/auth/login`

```json
{ "identifier": "77xxxxxxx", "password": "********" }
```

الاستجابة الناجحة:

```json
{
  "success": true,
  "message": "تم تسجيل الدخول.",
  "data": {
    "requiresPasswordSetup": false,
    "accessToken": "opaque-access-token",
    "accessTokenExpiresAt": "2026-12-05T15:30:00Z",
    "refreshToken": "rotating-refresh-token",
    "refreshTokenExpiresAt": "2027-02-03T14:30:00Z",
    "profile": { }
  }
}
```

- `accessToken` يُرسل في كل طلب محمي:
  `Authorization: Bearer <accessToken>`.
- مدة الوصول **30 دقيقة**، ورمز التجديد **60 يوماً**.
- رمز الوصول عديم الحالة (Data Protection) ويُرفض تلقائياً إذا تغيّر
  `PasswordUpdatedAt` أو تغيّرت حالة الحساب أو تم دمج الطالب.
- رمز التجديد يُدوّر عند كل استخدام، ويُلغى عند تسجيل الخروج أو تغيير كلمة المرور.

### 1.2 بقية مسارات الدخول

| المسار | الغرض |
|---|---|
| `POST /api/portal/auth/request-code` | إرسال OTP إلى الهاتف/البريد |
| `POST /api/portal/auth/verify-code` | التحقق من OTP ثم إصدار الرموز |
| `POST /api/portal/auth/set-password` | تعيين كلمة المرور لأول مرة |
| `POST /api/portal/auth/refresh` | تدوير رمز التجديد وإصدار access token |
| `POST /api/portal/auth/logout` | إلغاء رموز التجديد |

مسارات الدخول عامة ولا تحتاج رمزاً (ما عدا `logout` الذي يُستحسن أن يحمل رمز
التجديد). مسارات البوابة المحمية في القسم التالي تقبل الكوكي أو Bearer،
والعميل الجوال يستخدم `Authorization` فقط.

### 1.3 مسارات البوابة المحمية

تبقى كما هي تحت `/api/portal/*`، وتقبل الآن **الكوكي أو Bearer**:

`me`, `dashboard`, `courses`, `courses/{id}`, `certificates`, `payments`,
`invoices`, `applications`, `notifications`, `news`, `events`,
`recommendations`, `offline-snapshot`, ومسارات تغيير البريد.

### 1.4 التسجيل في دورة من التطبيق

التسجيل متاح **للطالب المسجّل فقط** (Bearer)، وليس للزائر. الهوية تُقرأ من
جلسة الطالب ولا تُقبل من جسم الطلب؛ الحقول الناقصة فقط هي التي يملأها التطبيق.

`GET /api/portal/registration/{courseId}`

يعيد نموذج التسجيل مع الدفعات المفتوحة وأعلام الحقول الناقصة:

```json
{
  "success": true,
  "data": {
    "courseId": 12,
    "courseName": "القيادة الإدارية",
    "basePrice": 1080,
    "certificateFee": { "name": "رسوم الشهادة", "amount": 100 },
    "batches": [
      {
        "batchId": 7,
        "batchCode": "WEB-2026-01",
        "name": "الدفعة الأولى",
        "startDate": "2026-12-20T00:00:00Z",
        "seatsRemaining": 14,
        "waitlistOnly": false,
        "price": 1080
      }
    ],
    "studentNumber": "STU-100",
    "phone": "+967700000000",
    "email": "student@example.com",
    "emailVerified": true,
    "needsArabicName": false,
    "needsEnglishName": false,
    "needsGender": true,
    "needsAcademicCompletion": false,
    "universities": [],
    "colleges": [],
    "specializations": [],
    "levels": [],
    "totalWithCertificate": 1180
  }
}
```

`POST /api/portal/applications`

```json
{
  "courseId": 12,
  "batchId": 7,
  "wantsCertificate": true,
  "heardFrom": "فيسبوك",
  "acceptTerms": true,
  "gender": "Male"
}
```

- أرسل فقط الحقول التي أشار إليها النموذج بـ`needs*` (الاسم/الجنس/البيانات
  الأكاديمية). أي قيمة لهوية موجودة مسبقاً تُتجاهل لصالح القيمة المحفوظة.
- `acceptTerms` إلزامي.
- الاستجابة الناجحة:

```json
{
  "success": true,
  "message": "تم إرسال طلب التسجيل.",
  "data": {
    "applicationId": 77,
    "applicationNumber": "APP-77",
    "courseName": "القيادة الإدارية",
    "batchCode": "WEB-2026-01",
    "stage": "Submitted",
    "stageLabel": "تم الإرسال",
    "waitlisted": false
  }
}
```

- `400` لخطأ تحقق (رسالة عربية واحدة أو أكثر مفصولة بسطر جديد).
- `404` إذا كانت الدورة غير موجودة أو غير معلنة للتسجيل.
- `409` إذا كان للطالب طلب/التحاق نشط في الدورة نفسها.

### 1.5 إشعارات الجهاز (Firebase Cloud Messaging)

يسجّل التطبيق معرّف تثبيت Firebase (Installation ID) بعد نجاح الدخول، ويحذفه عند
تسجيل الخروج. الخادم يرسل إشعارات Firebase Cloud Messaging لكل الأجهزة النشطة
للطالب، مرة واحدة لكل حدث حتى لو تعددت قنوات التسليم.

`POST /api/portal/push-devices`

```json
{
  "token": "firebase-installation-id",
  "platform": "android",
  "deviceName": "android",
  "appVersion": "1.0.0"
}
```

- يتطلب Bearer، والهوية من الجلسة لا من الجسم.
- `platform` يقبل `android` أو `ios` فقط.
- المعرّف فريد لكل تثبيت؛ إذا سجّل طالب آخر الجهاز نفسه يُنقل السجل إليه حتى
  يتوقف الحساب السابق عن استقبال إشعارات ذلك الجهاز.
- الاستجابة: `{ "success": true, "data": { "deviceId": 12 } }`.

`DELETE /api/portal/push-devices`

```json
{ "token": "firebase-installation-id" }
```

- يحذف السجل الخاص بالطالب الحالي فقط، والطلب idempotent.

إعدادات الخادم: `Firebase:ServiceAccountJson` أو
`FIREBASE_SERVICE_ACCOUNT_JSON`، و`Firebase:ServiceAccountJsonPath` أو
`FIREBASE_SERVICE_ACCOUNT_JSON_PATH`، و`Firebase:ProjectId` أو
`FIREBASE_PROJECT_ID`. بدونها يبقى مسار الإشعارات الداخلية يعمل ولا يُرسل Push.

## 2. المحتوى العام

كل المسارات التالية `AllowAnonymous` وتعيد غلاف `ApiResponse<T>` نفسه.

| المسار | الوصف |
|---|---|
| `GET /api/v1/public/home` | بيانات الصفحة الرئيسية كاملة |
| `GET /api/v1/public/categories` | الفئات النشطة مع عدد الدورات |
| `GET /api/v1/public/courses?search=&categoryId=&page=1&pageSize=20` | كتالوج الدورات |
| `GET /api/v1/public/courses/{id}` | تفاصيل دورة ودفعاتها |
| `GET /api/v1/public/posts?type=&search=&page=1&pageSize=20` | الأخبار والمقالات |
| `GET /api/v1/public/posts/{slug}` | مقال واحد |
| `GET /api/v1/public/certificates/{publicId}?sig=...` | التحقق العام من شهادة برابط موقّع |

### 2.1 استجابة الصفحة الرئيسية

```json
{
  "success": true,
  "message": "تمت العملية بنجاح",
  "data": {
    "site": {
      "name": "ECert",
      "tagline": "...",
      "logoUrl": "/images/logo.png",
      "phone": "...",
      "email": "...",
      "address": "...",
      "workingHours": "..."
    },
    "theme": {
      "primaryColor": "#2563eb",
      "secondaryColor": "#f59e0b",
      "buttonColor": "#2563eb",
      "navbarColor": "#0f172a",
      "footerColor": "#111827"
    },
    "hero": {
      "slides": [
        {
          "title": "...",
          "description": "...",
          "imageUrl": "...",
          "button1Text": "...",
          "button1Url": "...",
          "button2Text": null,
          "button2Url": null
        }
      ],
      "animatedTexts": ["..."]
    },
    "stats": {
      "courses": 0,
      "instructors": 0,
      "trainees": 0,
      "certificates": 0,
      "cards": [
        { "label": "...", "iconClass": "bi-star", "color": "#2563eb", "value": 0 }
      ]
    },
    "socialLinks": [
      { "platform": "Facebook", "iconClass": "bi-facebook", "url": "https://..." }
    ],
    "categories": [
      { "id": 1, "name": "...", "description": "...", "iconUrl": "...", "courseCount": 3 }
    ],
    "featuredCourses": [],
    "latestNews": [],
    "instructors": [
      { "id": 1, "name": "...", "title": "...", "imageUrl": "..." }
    ]
  }
}
```

### 2.2 بطاقة الدورة

```json
{
  "id": 12,
  "title": "القيادة الإدارية",
  "titleEnglish": "Administrative Leadership",
  "summary": "...",
  "imageUrl": "/uploads/courses/...",
  "categoryId": 2,
  "categoryName": "...",
  "price": 1200,
  "finalPrice": 1080,
  "isFree": false,
  "status": "OpenForRegistration",
  "nextStartDate": "2026-12-20",
  "durationText": "أسبوعان",
  "location": "الرياض",
  "instructorNames": ["..."],
  "isFeatured": true,
  "seatsAvailable": 14,
  "hasAcceptingBatch": true
}
```

### 2.3 تفاصيل الدورة

تضيف بطاقة الدورة:

```json
{
  "description": "...",
  "objectives": "...",
  "content": "...",
  "partners": [{ "name": "...", "logoUrl": "..." }],
  "certificateFee": { "name": "رسوم الشهادة", "amount": 100, "description": "..." },
  "batches": [
    {
      "id": 7,
      "code": "WEB-2026-01",
      "name": "الدفعة الأولى",
      "startDate": "2026-12-20",
      "endDate": "2027-01-03",
      "schedule": "الأحد والثلاثاء 6-9 م",
      "deliveryMode": "InPerson",
      "deliveryModeLabel": "حضوري",
      "location": "الرياض",
      "capacity": 30,
      "remainingSeats": 14,
      "price": 1080,
      "isAcceptingApplications": true,
      "isFull": false
    }
  ]
}
```

### 2.4 التحقق من شهادة

الرقم العام وحده لا يكفي: يجب أن يُرسل معه توقيع `sig` الموجود في رابط QR،
وإلا يعيد الخادم `400`. هذا يحافظ على نفس ضمانات التحقق في الويب.

```json
{
  "valid": true,
  "publicId": "EC-2026-XXXX",
  "studentName": "...",
  "courseName": "...",
  "issuedAt": "2026-11-01",
  "status": "Valid",
  "verificationUrl": "https://.../Verify/..."
}
```

### 2.5 ترقيم الصفحات

```json
{
  "items": [],
  "page": 1,
  "pageSize": 20,
  "totalCount": 42,
  "totalPages": 3
}
```

- `pageSize` يُقيّد بين 1 و100.
- `totalPages` مشتق من `totalCount` وليس مخزّناً.

## 3. الأخطاء

- `401` لغياب الرمز أو انتهائه.
- `403` لعدم كفاية الصلاحية.
- `404` لعدم وجود المورد.
- `429` عند تجاوز حد المحاولات.
- جسم الخطأ يبقى `{ "success": false, "message": "..." }`.

## 4. قواعد ثابتة للعميل

1. لا يخزّن رمز الوصول أو التجديد في `SharedPreferences` العادي؛ يستخدم
   `flutter_secure_storage`.
2. يجدّد رمز الوصول قبل انتهائه أو عند أول `401`، ثم يعيد الطلب مرة واحدة.
3. يستخدم `Accept-Language: ar` ويعرض الواجهة RTL بالكامل.
4. لا يعتمد على أسماء حقول EF الداخلية؛ يعتمد على حقول هذا المستند فقط.
5. كل التواريخ ISO-8601، والتواريخ اليومية `yyyy-MM-dd`.
6. العملة رقمية مع رمز `ر.ي` أو `YER` حسب إعداد الموقع.
