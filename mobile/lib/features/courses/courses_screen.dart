import 'dart:async';

import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/widgets/app_error_views.dart';
import '../../core/widgets/async_state_view.dart';
import 'courses_controller.dart';
import 'widgets/course_list_tile.dart';

class CoursesScreen extends ConsumerStatefulWidget {
  const CoursesScreen({super.key, this.initialCategoryId});

  final int? initialCategoryId;

  @override
  ConsumerState<CoursesScreen> createState() => _CoursesScreenState();
}

class _CoursesScreenState extends ConsumerState<CoursesScreen> {
  final TextEditingController _searchController = TextEditingController();
  Timer? _debounce;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (!mounted) return;
      final id = widget.initialCategoryId;
      if (id != null) {
        ref.read(courseFilterProvider.notifier).setCategory(id);
      }
      _searchController.text = ref.read(courseFilterProvider).search;
    });
  }

  @override
  void didUpdateWidget(covariant CoursesScreen oldWidget) {
    super.didUpdateWidget(oldWidget);
    if (oldWidget.initialCategoryId != widget.initialCategoryId &&
        widget.initialCategoryId != null) {
      ref
          .read(courseFilterProvider.notifier)
          .setCategory(widget.initialCategoryId);
    }
  }

  @override
  void dispose() {
    _debounce?.cancel();
    _searchController.dispose();
    super.dispose();
  }

  void _onSearchChanged(String value) {
    _debounce?.cancel();
    _debounce = Timer(const Duration(milliseconds: 450), () {
      if (!mounted) return;
      ref.read(courseFilterProvider.notifier).setSearch(value);
    });
  }

  @override
  Widget build(BuildContext context) {
    final filter = ref.watch(courseFilterProvider);
    final courses = ref.watch(coursesControllerProvider);
    final categories = ref.watch(categoriesProvider);

    return Scaffold(
      appBar: AppBar(title: const Text('الدورات')),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 12, 16, 8),
            child: TextField(
              controller: _searchController,
              onChanged: _onSearchChanged,
              textInputAction: TextInputAction.search,
              decoration: InputDecoration(
                hintText: 'ابحث عن دورة',
                prefixIcon: const Icon(Icons.search_rounded),
                suffixIcon: filter.search.isEmpty
                    ? null
                    : IconButton(
                        tooltip: 'مسح البحث',
                        icon: const Icon(Icons.close_rounded),
                        onPressed: () {
                          _searchController.clear();
                          ref
                              .read(courseFilterProvider.notifier)
                              .setSearch('');
                        },
                      ),
              ),
            ),
          ),
          SizedBox(
            height: 46,
            child: categories.when(
              skipLoadingOnRefresh: true,
              data: (items) => ListView(
                scrollDirection: Axis.horizontal,
                padding: const EdgeInsets.symmetric(horizontal: 16),
                children: [
                  Padding(
                    padding: const EdgeInsetsDirectional.only(end: 8),
                    child: ChoiceChip(
                      label: const Text('الكل'),
                      selected: filter.categoryId == null,
                      onSelected: (_) => ref
                          .read(courseFilterProvider.notifier)
                          .setCategory(null),
                    ),
                  ),
                  for (final category in items)
                    Padding(
                      padding: const EdgeInsetsDirectional.only(end: 8),
                      child: ChoiceChip(
                        label: Text(category.name),
                        selected: filter.categoryId == category.id,
                        onSelected: (_) => ref
                            .read(courseFilterProvider.notifier)
                            .setCategory(category.id),
                      ),
                    ),
                ],
              ),
              loading: () => const SizedBox.shrink(),
              error: (_, _) => const SizedBox.shrink(),
            ),
          ),
          Expanded(
            child: RefreshIndicator(
              onRefresh: () =>
                  ref.read(coursesControllerProvider.notifier).refresh(),
              child: AsyncStateView<CoursesState>(
                value: courses,
                onRetry: () =>
                    ref.read(coursesControllerProvider.notifier).retry(),
                isEmpty: (state) => state.items.isEmpty,
                emptyBuilder: (context) => ListView(
                  physics: const AlwaysScrollableScrollPhysics(),
                  padding: const EdgeInsets.only(top: 60),
                  children: const [
                    EmptyView(
                      title: 'لا توجد دورات مطابقة',
                      message: 'جرّب تغيير كلمة البحث أو اختيار فئة أخرى.',
                      icon: Icons.search_off_rounded,
                    ),
                  ],
                ),
                builder: (state) => _CoursesList(
                  state: state,
                  onOpen: (id) => context.push('/courses/$id'),
                ),
              ),
            ),
          ),
        ],
      ),
    );
  }
}

class _CoursesList extends ConsumerWidget {
  const _CoursesList({required this.state, required this.onOpen});

  final CoursesState state;
  final void Function(int courseId) onOpen;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    return NotificationListener<ScrollNotification>(
      onNotification: (notification) {
        if (notification.metrics.extentAfter < 400) {
          ref.read(coursesControllerProvider.notifier).loadMore();
        }
        return false;
      },
      child: ListView.separated(
        physics: const AlwaysScrollableScrollPhysics(),
        padding: const EdgeInsets.fromLTRB(16, 8, 16, 24),
        itemCount: state.items.length + 1,
        separatorBuilder: (_, _) => const SizedBox(height: 10),
        itemBuilder: (context, index) {
          if (index == state.items.length) {
            return _ListFooter(state: state);
          }
          final course = state.items[index];
          return CourseListTile(
            key: ValueKey('course-list-${course.id}'),
            course: course,
            onTap: () => onOpen(course.id),
          );
        },
      ),
    );
  }
}

class _ListFooter extends ConsumerWidget {
  const _ListFooter({required this.state});

  final CoursesState state;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    if (state.loadingMore) {
      return const Padding(
        padding: EdgeInsets.symmetric(vertical: 16),
        child: Center(child: CircularProgressIndicator()),
      );
    }
    if (state.loadMoreError != null) {
      return Center(
        child: TextButton.icon(
          onPressed: () =>
              ref.read(coursesControllerProvider.notifier).loadMore(),
          icon: const Icon(Icons.refresh_rounded),
          label: const Text('تعذر تحميل المزيد. إعادة المحاولة'),
        ),
      );
    }
    if (!state.hasMore && state.items.isNotEmpty) {
      return Padding(
        padding: const EdgeInsets.symmetric(vertical: 16),
        child: Center(
          child: Text(
            'تم عرض جميع الدورات',
            style: Theme.of(context).textTheme.labelSmall?.copyWith(
              color: const Color(0xFF94A3B8),
            ),
          ),
        ),
      );
    }
    return const SizedBox(height: 8);
  }
}
