import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../core/providers.dart';
import '../../models/course_models.dart';

class CourseFilter {
  const CourseFilter({this.search = '', this.categoryId});

  final String search;
  final int? categoryId;

  CourseFilter copyWith({
    String? search,
    int? categoryId,
    bool clearCategory = false,
  }) {
    return CourseFilter(
      search: search ?? this.search,
      categoryId: clearCategory ? null : categoryId ?? this.categoryId,
    );
  }

  @override
  bool operator ==(Object other) =>
      other is CourseFilter &&
      other.search == search &&
      other.categoryId == categoryId;

  @override
  int get hashCode => Object.hash(search, categoryId);
}

final courseFilterProvider =
    NotifierProvider<CourseFilterController, CourseFilter>(
      CourseFilterController.new,
    );

class CourseFilterController extends Notifier<CourseFilter> {
  @override
  CourseFilter build() => const CourseFilter();

  void setSearch(String value) {
    final next = value.trim();
    if (next == state.search) return;
    state = state.copyWith(search: next);
  }

  void setCategory(int? categoryId) {
    if (categoryId == state.categoryId) return;
    state = state.copyWith(
      categoryId: categoryId,
      clearCategory: categoryId == null,
    );
  }

  void reset() => state = const CourseFilter();
}

class CoursesState {
  const CoursesState({
    required this.items,
    this.page = 1,
    this.hasMore = false,
    this.loadingMore = false,
    this.loadMoreError,
  });

  final List<CourseCard> items;
  final int page;
  final bool hasMore;
  final bool loadingMore;
  final Object? loadMoreError;

  CoursesState copyWith({
    List<CourseCard>? items,
    int? page,
    bool? hasMore,
    bool? loadingMore,
    Object? loadMoreError,
    bool clearLoadMoreError = false,
  }) {
    return CoursesState(
      items: items ?? this.items,
      page: page ?? this.page,
      hasMore: hasMore ?? this.hasMore,
      loadingMore: loadingMore ?? this.loadingMore,
      loadMoreError: clearLoadMoreError
          ? null
          : loadMoreError ?? this.loadMoreError,
    );
  }
}

final coursesControllerProvider =
    AsyncNotifierProvider<CoursesController, CoursesState>(
      CoursesController.new,
    );

final categoriesProvider = FutureProvider<List<CourseCategory>>((ref) {
  return ref.watch(homeRepositoryProvider).fetchCategories();
});

class CoursesController extends AsyncNotifier<CoursesState> {
  @override
  Future<CoursesState> build() {
    final filter = ref.watch(courseFilterProvider);
    return _firstPage(filter);
  }

  Future<CoursesState> _firstPage(CourseFilter filter) async {
    final page = await ref
        .read(homeRepositoryProvider)
        .fetchCourses(
          search: filter.search,
          categoryId: filter.categoryId,
          page: 1,
        );
    return CoursesState(items: page.items, page: 1, hasMore: page.hasMore);
  }

  Future<void> refresh() async {
    final filter = ref.read(courseFilterProvider);
    state = await AsyncValue.guard(() => _firstPage(filter));
  }

  Future<void> retry() async {
    final filter = ref.read(courseFilterProvider);
    state = const AsyncValue.loading();
    state = await AsyncValue.guard(() => _firstPage(filter));
  }

  Future<void> loadMore() async {
    final current = state.value;
    if (current == null ||
        !current.hasMore ||
        current.loadingMore ||
        state.isLoading) {
      return;
    }

    final filter = ref.read(courseFilterProvider);
    state = AsyncValue.data(
      current.copyWith(loadingMore: true, clearLoadMoreError: true),
    );

    try {
      final next = await ref
          .read(homeRepositoryProvider)
          .fetchCourses(
            search: filter.search,
            categoryId: filter.categoryId,
            page: current.page + 1,
          );
      if (ref.read(courseFilterProvider) != filter) return;
      state = AsyncValue.data(
        current.copyWith(
          items: <CourseCard>[...current.items, ...next.items],
          page: current.page + 1,
          hasMore: next.hasMore,
          loadingMore: false,
          clearLoadMoreError: true,
        ),
      );
    } catch (error) {
      if (ref.read(courseFilterProvider) != filter) return;
      state = AsyncValue.data(
        current.copyWith(loadingMore: false, loadMoreError: error),
      );
    }
  }
}
