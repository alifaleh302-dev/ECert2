import 'package:ecert_mobile/app.dart';
import 'package:ecert_mobile/core/api/api_models.dart';
import 'package:ecert_mobile/core/providers.dart';
import 'package:ecert_mobile/core/storage/local_cache.dart';
import 'package:ecert_mobile/core/storage/token_store.dart';
import 'package:ecert_mobile/core/theme/app_palette.dart';
import 'package:ecert_mobile/data/home_repository.dart';
import 'package:ecert_mobile/models/content_models.dart';
import 'package:ecert_mobile/models/course_models.dart';
import 'package:ecert_mobile/models/home_data.dart';
import 'package:ecert_mobile/models/site_models.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';

class _FakeHomeRepository implements HomeRepository {
  @override
  Future<HomeSnapshot> fetchHome() async {
    final data = HomeData(
      site: const SiteInfo(name: 'مركز ECert', tagline: 'تدريب معتمد'),
      theme: AppThemeColors.fallback,
      hero: const HomeHero(slides: [HeroSlide(title: 'ابدأ رحلتك التدريبية')]),
      stats: const HomeStats(courses: 5, certificates: 10),
      categories: const [
        CourseCategory(id: 1, name: 'الحاسوب', courseCount: 2),
      ],
      featuredCourses: const [
        CourseCard(
          id: 1,
          title: 'دورة تجريبية',
          isFree: true,
          seatsAvailable: 2,
        ),
      ],
    );
    return HomeSnapshot(data: data, raw: const <String, dynamic>{});
  }

  @override
  Future<List<CourseCategory>> fetchCategories() async => const [];

  @override
  Future<Paged<CourseCard>> fetchCourses({
    String? search,
    int? categoryId,
    int page = 1,
    int pageSize = 20,
  }) async => const Paged<CourseCard>(items: []);

  @override
  Future<CourseDetail> fetchCourse(int id) async => throw UnimplementedError();

  @override
  Future<CertificateVerification> verifyCertificate(
    String publicId, {
    String? signature,
  }) async => throw UnimplementedError();
}

Widget _app() {
  return ProviderScope(
    overrides: [
      homeRepositoryProvider.overrideWithValue(_FakeHomeRepository()),
      localCacheProvider.overrideWithValue(MemoryCache()),
      tokenStoreProvider.overrideWithValue(MemoryTokenStore()),
    ],
    child: const EcertApp(),
  );
}

void main() {
  testWidgets('boots the Arabic shell and renders the home payload', (
    tester,
  ) async {
    await tester.pumpWidget(_app());
    await tester.pumpAndSettle();

    expect(find.byType(NavigationBar), findsOneWidget);
    expect(find.text('الرئيسية'), findsOneWidget);
    expect(find.text('البوابة'), findsOneWidget);
    expect(find.text('المزيد'), findsOneWidget);
    expect(find.text('ابدأ رحلتك التدريبية'), findsOneWidget);
    expect(find.text('مركز ECert'), findsWidgets);
  });

  testWidgets('guards the portal branch behind a valid session', (
    tester,
  ) async {
    await tester.pumpWidget(_app());
    await tester.pumpAndSettle();

    await tester.tap(find.text('البوابة'));
    await tester.pumpAndSettle();

    expect(find.text('تسجيل الدخول'), findsOneWidget);
    expect(find.text('رمز التحقق'), findsOneWidget);
    expect(find.text('كلمة المرور'), findsOneWidget);
  });
}
