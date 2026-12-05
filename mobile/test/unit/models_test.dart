import 'dart:convert';

import 'package:ecert_mobile/core/api/api_exception.dart';
import 'package:ecert_mobile/core/theme/app_palette.dart';
import 'package:ecert_mobile/models/auth_models.dart';
import 'package:ecert_mobile/models/content_models.dart';
import 'package:ecert_mobile/models/course_models.dart';
import 'package:ecert_mobile/models/home_data.dart';
import 'package:ecert_mobile/models/portal_models.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';

Map<String, dynamic> decode(String raw) =>
    jsonDecode(raw) as Map<String, dynamic>;

void main() {
  group('HomeData', () {
    test('parses site, theme, hero, stats, categories, courses and news', () {
      final data = HomeData.fromJson(
        decode('''
        {
          "site": {
            "name": "مركز ECert",
            "tagline": "تدريب معتمد",
            "phone": "+967 123 456",
            "email": "info@ecert.test"
          },
          "theme": {
            "primaryColor": "#1D4ED8",
            "secondaryColor": "#F59E0B",
            "navbarColor": "#0F172A"
          },
          "hero": {
            "slides": [
              {
                "title": "ابدأ رحلتك التدريبية",
                "description": "دورات معتمدة",
                "imageUrl": "/media/hero.jpg",
                "button1Text": "سجّل الآن",
                "button1Url": "/courses"
              }
            ],
            "animatedTexts": ["دورات جديدة", "شهادات معتمدة"]
          },
          "stats": {
            "courses": 12,
            "instructors": 4,
            "trainees": 320,
            "certificates": 90,
            "cards": [
              {"label": "الدورات", "value": 12, "iconClass": "bi-book", "color": "#2563EB"}
            ]
          },
          "socialLinks": [
            {"platform": "فيسبوك", "url": "https://facebook.com/ecert"}
          ],
          "categories": [
            {"id": 3, "name": "الحاسوب", "courseCount": 5}
          ],
          "featuredCourses": [
            {
              "id": 7,
              "title": "تطوير تطبيقات Flutter",
              "titleEnglish": "Flutter Development",
              "categoryName": "الحاسوب",
              "price": 1500,
              "finalPrice": 1200,
              "isFree": false,
              "seatsAvailable": 3,
              "nextStartDate": "2026-01-10T00:00:00Z",
              "durationText": "6 أسابيع",
              "hasAcceptingBatch": true
            }
          ],
          "latestNews": [
            {
              "id": 2,
              "title": "فتح التسجيل",
              "summary": "بدأ التسجيل في الدورة الجديدة",
              "publishedAt": "2026-02-01T10:00:00Z"
            }
          ],
          "instructors": [
            {"id": 1, "name": "أحمد علي", "title": "مدرب معتمد"}
          ]
        }
        '''),
      );

      expect(data.site.name, 'مركز ECert');
      expect(data.site.tagline, 'تدريب معتمد');
      expect(data.theme.primary, const Color(0xFF1D4ED8));
      expect(data.theme.secondary, const Color(0xFFF59E0B));
      expect(data.theme.navbar, const Color(0xFF0F172A));
      expect(data.hero.slides, hasLength(1));
      expect(data.hero.slides.single.title, 'ابدأ رحلتك التدريبية');
      expect(data.hero.animatedTexts, hasLength(2));
      expect(data.stats.courses, 12);
      expect(data.stats.displayCards.single.label, 'الدورات');
      expect(data.socialLinks.single.platform, 'فيسبوك');
      expect(data.categories.single.courseCount, 5);

      final course = data.featuredCourses.single;
      expect(course.id, 7);
      expect(course.effectivePrice, 1200);
      expect(course.priceLabel, '1,200 ر.ي');
      expect(course.seatsLabel, '3 مقاعد متاحة');
      expect(course.hasAcceptingBatch, isTrue);

      expect(data.latestNews.single.title, 'فتح التسجيل');
      expect(data.latestNews.single.publishedAt?.year, 2026);
      expect(data.instructors.single.name, 'أحمد علي');
      expect(data.hasContent, isTrue);
    });

    test('uses safe fallbacks when optional blocks are missing', () {
      final data = HomeData.fromJson(const <String, dynamic>{});

      expect(data.site.name, 'ECert');
      expect(data.theme.primary, AppThemeColors.fallback.primary);
      expect(data.theme.secondary, AppThemeColors.fallback.secondary);
      expect(data.hero.isEmpty, isTrue);
      expect(data.stats.courses, 0);
      expect(data.stats.displayCards, hasLength(4));
      expect(data.categories, isEmpty);
      expect(data.featuredCourses, isEmpty);
      expect(data.hasContent, isFalse);
    });
  });

  group('CourseDetail', () {
    test('parses batches, partners and certificate fee', () {
      final detail = CourseDetail.fromJson(
        decode('''
        {
          "id": 9,
          "title": "أساسيات الأمن السيبراني",
          "description": "وصف تفصيلي",
          "objectives": "أهداف الدورة",
          "content": "محتوى الدورة",
          "certificateFee": {"name": "رسوم الشهادة", "amount": 250},
          "partners": [{"name": "شركة التقنية"}],
          "batches": [
            {
              "id": 5,
              "code": "B-2026-1",
              "startDate": "2026-03-01T00:00:00Z",
              "endDate": "2026-04-01T00:00:00Z",
              "deliveryMode": "Online",
              "capacity": 20,
              "remainingSeats": 0,
              "price": 300,
              "isAcceptingApplications": true,
              "isFull": true
            }
          ]
        }
        '''),
      );

      expect(detail.card.id, 9);
      expect(detail.description, 'وصف تفصيلي');
      expect(detail.objectives, 'أهداف الدورة');
      expect(detail.certificateFee?.amount, 250);
      expect(detail.partners.single.name, 'شركة التقنية');

      final batch = detail.batches.single;
      expect(batch.displayName, 'B-2026-1');
      expect(batch.deliveryLabel, 'عن بُعد');
      expect(batch.seatsLabel, 'الدفعة مكتملة');
      expect(batch.price, 300);
    });
  });

  group('PortalDashboard', () {
    test('parses profile, stats, courses, notifications and suggestions', () {
      final dashboard = PortalDashboard.fromJson(
        decode('''
        {
          "profile": {
            "studentId": 44,
            "studentNumber": "S-100",
            "fullName": "سارة محمد",
            "email": "sara@example.test",
            "emailVerified": true
          },
          "stats": {
            "activeCourses": 2,
            "completedCourses": 3,
            "certificates": 1,
            "outstanding": 500,
            "paid": 1500
          },
          "courses": [
            {
              "registrationId": 8,
              "courseId": 12,
              "courseName": "إدارة المشاريع",
              "status": "Active",
              "statusLabel": "نشطة",
              "paid": 500,
              "due": 250
            }
          ],
          "notifications": [
            {
              "notificationId": 3,
              "key": "n-3",
              "title": "تذكير بالدفع",
              "message": "يرجى سداد المتبقي",
              "isImportant": true,
              "isRead": false
            }
          ],
          "unreadNotifications": 1,
          "nextSession": {
            "courseName": "إدارة المشاريع",
            "batchCode": "B-9",
            "startDate": "2026-05-01T00:00:00Z"
          },
          "recommendedCourses": [
            {
              "courseId": 21,
              "courseName": "التسويق الرقمي",
              "price": 700,
              "categoryName": "الأعمال"
            }
          ]
        }
        '''),
      );

      expect(dashboard.profile.displayName, 'سارة محمد');
      expect(dashboard.profile.emailVerified, isTrue);
      expect(dashboard.stats.activeCourses, 2);
      expect(dashboard.stats.outstanding, 500);
      expect(dashboard.courses.single.statusText, 'نشطة');
      expect(dashboard.notifications.single.isRead, isFalse);
      expect(dashboard.unreadNotifications, 1);
      expect(dashboard.nextSession?.batchCode, 'B-9');
      expect(dashboard.recommendedCourses.single.price, 700);
    });
  });

  group('Auth models', () {
    test('parses OTP challenge and password-setup login result', () {
      final challenge = OtpChallenge.fromJson(
        decode('''
        {
          "token": "otp-token",
          "maskedDestination": "7*******9",
          "channel": "WhatsApp",
          "purpose": "Login",
          "expiresInSeconds": 120
        }
        '''),
      );
      expect(challenge.token, 'otp-token');
      expect(challenge.maskedDestination, '7*******9');
      expect(challenge.channelLabel, 'واتساب');
      expect(challenge.expiresInSeconds, 120);

      final result = AuthLoginResult.fromJson(
        decode('''
        {
          "requiresPasswordSetup": true,
          "passwordSetupToken": "setup-token"
        }
        '''),
      );
      expect(result.requiresPasswordSetup, isTrue);
      expect(result.passwordSetupToken, 'setup-token');
      expect(result.tokens, isNull);
      expect(result.isAuthenticated, isFalse);
    });

    test('parses access/refresh tokens and profile on login', () {
      final result = AuthLoginResult.fromJson(
        decode('''
        {
          "accessToken": "access-1",
          "refreshToken": "refresh-1",
          "accessTokenExpiresAt": "2026-01-01T00:00:00Z",
          "profile": {"studentId": 1, "studentNumber": "S-1", "fullName": "طالب"}
        }
        '''),
      );
      expect(result.tokens?.accessToken, 'access-1');
      expect(result.tokens?.refreshToken, 'refresh-1');
      expect(result.tokens?.accessTokenExpiresAt?.toUtc().year, 2026);
      expect(result.profile?.displayName, 'طالب');
      expect(result.isAuthenticated, isTrue);
    });
  });

  group('CertificateVerification', () {
    test('parses a valid certificate response', () {
      final result = CertificateVerification.fromJson(
        decode('''
        {
          "valid": true,
          "publicId": "EC-2026-0001",
          "studentName": "سارة محمد",
          "courseName": "إدارة المشاريع",
          "issuedAt": "2026-04-01T00:00:00Z",
          "status": "Valid",
          "verificationUrl": "https://ecert.test/verify/EC-2026-0001"
        }
        '''),
      );

      expect(result.valid, isTrue);
      expect(result.publicId, 'EC-2026-0001');
      expect(result.studentName, 'سارة محمد');
      expect(result.statusLabel, 'سارية');
      expect(result.issuedAt?.year, 2026);
    });
  });

  group('ApiException', () {
    test('maps envelope errors to the server message', () {
      final error = ApiException.fromResponse(400, <String, dynamic>{
        'success': false,
        'message': 'رقم الهاتف غير صحيح',
      });
      expect(error.kind, ApiErrorKind.business);
      expect(error.message, 'رقم الهاتف غير صحيح');
    });

    test('maps HTTP status codes to typed Arabic errors', () {
      expect(
        ApiException.fromResponse(401, null).kind,
        ApiErrorKind.unauthorized,
      );
      expect(ApiException.fromResponse(403, null).kind, ApiErrorKind.forbidden);
      expect(
        ApiException.fromResponse(429, null).kind,
        ApiErrorKind.rateLimited,
      );
      expect(ApiException.fromResponse(500, null).kind, ApiErrorKind.server);

      final missingEnvelope = ApiException.fromResponse(404, null);
      expect(missingEnvelope.kind, ApiErrorKind.unavailable);
      expect(missingEnvelope.message, 'غير متاح بعد');

      final missingWithEnvelope = ApiException.fromResponse(404, {
        'success': false,
        'message': 'الدورة غير موجودة',
      });
      expect(missingWithEnvelope.kind, ApiErrorKind.notFound);
      expect(missingWithEnvelope.message, 'الدورة غير موجودة');
    });

    test('network errors are retryable and carry an Arabic message', () {
      const error = ApiException(
        kind: ApiErrorKind.network,
        message: 'تعذر الاتصال',
      );
      expect(error.isNetwork, isTrue);
      expect(error.isUnauthorized, isFalse);
    });
  });
}
