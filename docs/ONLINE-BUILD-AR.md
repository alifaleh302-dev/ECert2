# البناء عبر الإنترنت (GitHub Actions)

هذا المستودع يحتوي على مسار عمل يدوي لبناء تطبيق Android من مجلد `mobile/`
دون الحاجة إلى Android SDK على جهازك. المسار يستخدم Java 21 لأن Android Lint في AGP 9 يحتاجه.

## التشغيل

1. افتح صفحة المسار:
   <https://github.com/alifaleh302-dev/ECert2/actions/workflows/build-android.yml>
2. اضغط **Run workflow**.
3. أدخل:
   - `api_base_url`: عنوان الـAPI العام الذي سيصل إليه الهاتف، مثل
     `https://api.example.com`. لا تستخدم `10.0.2.2` إلا للمحاكي.
   - `artifact_type`: `apk` أو `aab` أو `both`.
   - `flutter_version`: اتركه `3.50.2` إلا إذا احتجت إصداراً آخر.
4. اضغط **Run workflow** وانتظر انتهاء البناء.
5. نزّل الملف من قسم **Artifacts** في صفحة التشغيل:
   - `ecert-apk-<رقم التشغيل>` لملف APK.
   - `ecert-aab-<رقم التشغيل>` لملف AAB.

## التشغيل في المتصفح عبر Appetize

بعد نجاح بناء APK يرفع المسار الملف تلقائياً إلى Appetize باستخدام
`APPETIZE_API_TOKEN`. يظهر رابط التشغيل في ملخص التشغيل:

```text
https://appetize.io/app/<publicKey>
```

أول تشغيل ينشئ تطبيقاً جديداً. لحفظ نفس التطبيق وتحديثه في المرات القادمة،
خذ `publicKey` من ناتج خطوة **Upload to Appetize** وأضفه كمتغير مستودع باسم
`APPETIZE_PUBLIC_KEY` من:

**Settings → Secrets and variables → Actions → Variables**

بدون هذا المتغير سيُنشئ كل بناء تطبيقاً جديداً في Appetize.

## إعداد Firebase اختياري

لتفعيل إشعارات Push أضف متغيرات المستودع من:

**Settings → Secrets and variables → Actions → Variables**

- `FIREBASE_API_KEY`
- `FIREBASE_APP_ID`
- `FIREBASE_MESSAGING_SENDER_ID`
- `FIREBASE_PROJECT_ID`
- `FIREBASE_STORAGE_BUCKET` (اختياري)

بدون هذه المتغيرات يُبنى التطبيق وتعمل بقية الميزات، لكن Push لا يُفعّل.

## توقيع APK

المسار الحالي يبني `release` بالتوقيع الافتراضي (debug) الموجود في
`android/app/build.gradle.kts`. هذا مناسب للتجربة والتثبيت المباشر، وليس
للنشر على Google Play. للنشر يجب إنشاء keystore وإضافة إعداد توقيع release
قبل البناء.

## لماذا ليس FlutLab Online؟

FlutLab Online يدعم حتى Flutter 3.41 تقريباً، بينما المشروع يتطلب Flutter
3.47 أو أحدث. لذلك البناء عبر GitHub Actions هو المسار العملي للبناء
عبر الإنترنت مع إصدار Flutter الصحيح.
