import 'package:ecert_mobile/core/theme/app_palette.dart';
import 'package:ecert_mobile/core/theme/app_theme.dart';
import 'package:ecert_mobile/features/home/widgets/home_course_card.dart';
import 'package:ecert_mobile/models/course_models.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';

Widget _wrap(Widget child) {
  return MaterialApp(
    theme: AppTheme.build(AppThemeColors.fallback),
    home: Directionality(
      textDirection: TextDirection.rtl,
      child: Scaffold(body: Center(child: child)),
    ),
  );
}

void main() {
  group('HomeCourseCard', () {
    testWidgets('renders Arabic title, category, price and seats', (
      tester,
    ) async {
      var taps = 0;
      final course = CourseCard(
        id: 7,
        title: 'تطوير تطبيقات Flutter',
        categoryName: 'الحاسوب',
        price: 1500,
        finalPrice: 1200,
        seatsAvailable: 3,
        nextStartDate: DateTime.utc(2026, 1, 10),
      );

      await tester.pumpWidget(
        _wrap(HomeCourseCard(course: course, onTap: () => taps++)),
      );

      expect(find.text('تطوير تطبيقات Flutter'), findsOneWidget);
      expect(find.text('الحاسوب'), findsOneWidget);
      expect(find.text('1,200 ر.ي'), findsOneWidget);
      expect(find.text('3 مقاعد متاحة'), findsOneWidget);
      expect(find.text('يبدأ 2026/01/10'), findsOneWidget);
      expect(find.text('مجاناً'), findsNothing);

      await tester.tap(find.byType(InkWell));
      await tester.pump();

      expect(taps, 1);
    });

    testWidgets('shows the free badge and fallback seats label', (
      tester,
    ) async {
      final course = CourseCard(
        id: 8,
        title: 'ورشة تعريفية',
        isFree: true,
        seatsAvailable: null,
      );

      await tester.pumpWidget(_wrap(HomeCourseCard(course: course)));

      expect(find.text('مجاناً'), findsNWidgets(2));
      expect(find.text('المقاعد غير محددة'), findsOneWidget);
      expect(find.text('السعر عند الطلب'), findsNothing);
    });
  });
}
