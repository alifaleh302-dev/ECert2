import 'package:ecert_mobile/core/api/api_exception.dart';
import 'package:ecert_mobile/core/theme/app_palette.dart';
import 'package:ecert_mobile/core/theme/app_theme.dart';
import 'package:ecert_mobile/core/widgets/app_error_views.dart';
import 'package:ecert_mobile/core/widgets/async_state_view.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';

Widget _wrap(Widget child) {
  return MaterialApp(
    theme: AppTheme.build(AppThemeColors.fallback),
    home: Directionality(
      textDirection: TextDirection.rtl,
      child: Scaffold(body: child),
    ),
  );
}

void main() {
  group('EmptyView', () {
    testWidgets('renders Arabic empty state', (tester) async {
      await tester.pumpWidget(
        _wrap(
          const EmptyView(
            title: 'لا توجد دورات مطابقة',
            message: 'جرّب تغيير كلمة البحث أو اختيار فئة أخرى.',
            icon: Icons.search_off_rounded,
          ),
        ),
      );

      expect(find.text('لا توجد دورات مطابقة'), findsOneWidget);
      expect(
        find.text('جرّب تغيير كلمة البحث أو اختيار فئة أخرى.'),
        findsOneWidget,
      );
      expect(find.byIcon(Icons.search_off_rounded), findsOneWidget);
    });
  });

  group('ErrorView', () {
    testWidgets('shows the Arabic message and retries', (tester) async {
      var retries = 0;
      await tester.pumpWidget(
        _wrap(
          ErrorView(
            message: 'تعذر الاتصال بالخادم. تحقق من الإنترنت ثم أعد المحاولة.',
            onRetry: () async => retries++,
          ),
        ),
      );

      expect(
        find.text('تعذر الاتصال بالخادم. تحقق من الإنترنت ثم أعد المحاولة.'),
        findsOneWidget,
      );

      await tester.tap(find.text('إعادة المحاولة'));
      await tester.pump();

      expect(retries, 1);
    });

    testWidgets('renders the not-available state for unimplemented endpoints', (
      tester,
    ) async {
      await tester.pumpWidget(
        _wrap(
          const ErrorStateView(
            error: ApiException(
              kind: ApiErrorKind.unavailable,
              message: 'غير متاح بعد',
            ),
          ),
        ),
      );

      expect(find.text('غير متاح بعد'), findsNWidgets(2));
      expect(find.byIcon(Icons.hourglass_top_rounded), findsOneWidget);
    });
  });

  group('AsyncStateView', () {
    testWidgets('renders data through the builder', (tester) async {
      await tester.pumpWidget(
        _wrap(
          AsyncStateView<String>(
            value: const AsyncValue.data('مرحبا'),
            builder: (data) => Center(child: Text(data)),
          ),
        ),
      );

      expect(find.text('مرحبا'), findsOneWidget);
    });

    testWidgets('renders the empty builder when data is empty', (tester) async {
      await tester.pumpWidget(
        _wrap(
          AsyncStateView<List<String>>(
            value: const AsyncValue.data([]),
            isEmpty: (items) => items.isEmpty,
            emptyBuilder: (context) => const EmptyView(
              title: 'لا توجد بيانات',
            ),
            builder: (items) => const SizedBox.shrink(),
          ),
        ),
      );

      expect(find.text('لا توجد بيانات'), findsOneWidget);
    });

    testWidgets('renders loading state', (tester) async {
      await tester.pumpWidget(
        _wrap(
          AsyncStateView<String>(
            value: const AsyncValue.loading(),
            builder: (data) => Text(data),
          ),
        ),
      );

      expect(find.byType(CircularProgressIndicator), findsOneWidget);
    });

    testWidgets('renders error state with retry action', (tester) async {
      var retries = 0;
      await tester.pumpWidget(
        _wrap(
          AsyncStateView<String>(
            value: AsyncValue.error(
              const ApiException(
                kind: ApiErrorKind.server,
                message: 'حدث خطأ في الخادم. أعد المحاولة لاحقاً.',
              ),
              StackTrace.empty,
            ),
            onRetry: () async => retries++,
            builder: (data) => Text(data),
          ),
        ),
      );

      expect(
        find.text('حدث خطأ في الخادم. أعد المحاولة لاحقاً.'),
        findsOneWidget,
      );

      await tester.tap(find.text('إعادة المحاولة'));
      await tester.pump();

      expect(retries, 1);
    });
  });
}
