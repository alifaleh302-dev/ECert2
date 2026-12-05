import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/widgets/app_error_views.dart';
import '../../core/widgets/async_state_view.dart';
import '../../models/portal_models.dart';
import 'portal_controllers.dart';
import 'widgets/portal_widgets.dart';

class PortalCoursesScreen extends ConsumerWidget {
  const PortalCoursesScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final courses = ref.watch(portalCoursesProvider);

    return Scaffold(
      appBar: AppBar(title: const Text('دوراتي')),
      body: RefreshIndicator(
        onRefresh: () => ref.read(portalCoursesProvider.notifier).refresh(),
        child: AsyncStateView<List<PortalCourseCard>>(
          value: courses,
          onRetry: () => ref.read(portalCoursesProvider.notifier).refresh(),
          isEmpty: (items) => items.isEmpty,
          emptyBuilder: (context) => ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.only(top: 60),
            children: const [
              EmptyView(
                title: 'لا توجد دورات',
                message: 'لم تلتحق بأي دورة حتى الآن.',
                icon: Icons.menu_book_outlined,
              ),
            ],
          ),
          builder: (items) => ListView.separated(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.fromLTRB(16, 16, 16, 24),
            itemCount: items.length,
            separatorBuilder: (_, _) => const SizedBox(height: 10),
            itemBuilder: (context, index) =>
                PortalCourseTile(course: items[index]),
          ),
        ),
      ),
    );
  }
}
