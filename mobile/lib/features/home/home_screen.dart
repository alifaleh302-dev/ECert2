import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';
import 'package:material_ui/material_ui.dart';

import '../../core/utils/media_url.dart';
import '../../core/widgets/app_error_views.dart';
import '../../core/widgets/remote_image.dart';
import '../../core/widgets/section_header.dart';
import '../../models/content_models.dart';
import '../../models/site_models.dart';
import 'home_controller.dart';
import 'widgets/contact_section.dart';
import 'widgets/hero_carousel.dart';
import 'widgets/home_course_card.dart';
import 'widgets/news_tile.dart';
import 'widgets/stats_grid.dart';

class HomeScreen extends ConsumerWidget {
  const HomeScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final home = ref.watch(homeControllerProvider);
    final siteName = home.value?.data.site.name ?? 'ECert';

    return Scaffold(
      appBar: AppBar(
        title: Text(siteName),
        actions: [
          IconButton(
            tooltip: 'التحقق من شهادة',
            icon: const Icon(Icons.verified_outlined),
            onPressed: () => context.push('/verify'),
          ),
          IconButton(
            tooltip: 'بوابة الطالب',
            icon: const Icon(Icons.account_circle_outlined),
            onPressed: () => context.go('/portal'),
          ),
        ],
      ),
      body: RefreshIndicator(
        onRefresh: () => ref.read(homeControllerProvider.notifier).refresh(),
        child: home.when(
          skipLoadingOnRefresh: true,
          data: (state) => _HomeContent(state: state),
          loading: () => const _Scrollable(child: LoadingView()),
          error: (error, _) => _Scrollable(
            child: ErrorStateView(
              error: error,
              onRetry: () => ref.read(homeControllerProvider.notifier).retry(),
            ),
          ),
        ),
      ),
    );
  }
}

class _Scrollable extends StatelessWidget {
  const _Scrollable({required this.child});

  final Widget child;

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(
      builder: (context, constraints) => SingleChildScrollView(
        physics: const AlwaysScrollableScrollPhysics(),
        child: ConstrainedBox(
          constraints: BoxConstraints(minHeight: constraints.maxHeight),
          child: child,
        ),
      ),
    );
  }
}

class _HomeContent extends ConsumerWidget {
  const _HomeContent({required this.state});

  final HomeState state;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final data = state.data;
    final theme = Theme.of(context);

    return ListView(
      physics: const AlwaysScrollableScrollPhysics(),
      padding: const EdgeInsets.only(bottom: 28),
      children: [
        if (state.offline) OfflineBanner(cachedAt: state.cachedAt),
        const SizedBox(height: 14),
        HeroCarousel(
          hero: data.hero,
          site: data.site,
          onSlideAction: (url) => _showLink(context, url),
        ),
        const SizedBox(height: 16),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: StatsGrid(stats: data.stats),
        ),
        const SizedBox(height: 16),
        Padding(
          padding: const EdgeInsets.symmetric(horizontal: 16),
          child: Row(
            children: [
              Expanded(
                child: OutlinedButton.icon(
                  onPressed: () => context.push('/verify'),
                  icon: const Icon(Icons.qr_code_2_rounded),
                  label: const Text('تحقق من شهادة'),
                ),
              ),
              const SizedBox(width: 10),
              Expanded(
                child: OutlinedButton.icon(
                  onPressed: () => context.go('/portal'),
                  icon: const Icon(Icons.dashboard_outlined),
                  label: const Text('بوابة الطالب'),
                ),
              ),
            ],
          ),
        ),
        if (data.categories.isNotEmpty) ...[
          const SectionHeader(title: 'فئات الدورات'),
          SizedBox(
            height: 92,
            child: ListView.separated(
              scrollDirection: Axis.horizontal,
              padding: const EdgeInsets.symmetric(horizontal: 16),
              itemCount: data.categories.length,
              separatorBuilder: (_, _) => const SizedBox(width: 10),
              itemBuilder: (context, index) {
                final category = data.categories[index];
                return _CategoryChip(
                  name: category.name,
                  count: category.courseCount,
                  onTap: () => context.go('/courses?categoryId=${category.id}'),
                );
              },
            ),
          ),
        ],
        if (data.featuredCourses.isNotEmpty) ...[
          SectionHeader(
            title: 'دورات مميزة',
            actionLabel: 'كل الدورات',
            onAction: () => context.go('/courses'),
          ),
          SizedBox(
            height: 258,
            child: ListView.separated(
              scrollDirection: Axis.horizontal,
              padding: const EdgeInsets.symmetric(horizontal: 16),
              itemCount: data.featuredCourses.length,
              separatorBuilder: (_, _) => const SizedBox(width: 12),
              itemBuilder: (context, index) {
                final course = data.featuredCourses[index];
                return HomeCourseCard(
                  key: ValueKey('home-course-${course.id}'),
                  course: course,
                  onTap: () => context.push('/courses/${course.id}'),
                );
              },
            ),
          ),
        ],
        if (data.latestNews.isNotEmpty) ...[
          const SectionHeader(title: 'آخر الأخبار'),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16),
            child: Column(
              children: [
                for (var i = 0; i < data.latestNews.length; i++) ...[
                  if (i > 0) const SizedBox(height: 10),
                  NewsTile(
                    post: data.latestNews[i],
                    onTap: () => _showNews(context, data.latestNews[i]),
                  ),
                ],
              ],
            ),
          ),
        ],
        if (data.instructors.isNotEmpty) ...[
          const SectionHeader(title: 'مدربونا'),
          SizedBox(
            height: 118,
            child: ListView.separated(
              scrollDirection: Axis.horizontal,
              padding: const EdgeInsets.symmetric(horizontal: 16),
              itemCount: data.instructors.length,
              separatorBuilder: (_, _) => const SizedBox(width: 10),
              itemBuilder: (context, index) {
                final instructor = data.instructors[index];
                return _InstructorCard(instructor: instructor);
              },
            ),
          ),
        ],
        if (!data.hasContent && data.socialLinks.isEmpty)
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 20),
            child: Card(
              child: Padding(
                padding: const EdgeInsets.all(16),
                child: Column(
                  children: [
                    Icon(
                      Icons.info_outline_rounded,
                      color: theme.colorScheme.secondary,
                    ),
                    const SizedBox(height: 8),
                    Text(
                      'لا توجد بيانات منشورة بعد.',
                      style: theme.textTheme.bodyMedium,
                    ),
                    const SizedBox(height: 4),
                    Text(
                      'ستظهر الدورات والأخبار هنا عند نشرها.',
                      textAlign: TextAlign.center,
                      style: theme.textTheme.bodySmall?.copyWith(
                        color: const Color(0xFF64748B),
                      ),
                    ),
                  ],
                ),
              ),
            ),
          ),
        const SizedBox(height: 20),
        ContactSection(site: data.site, socialLinks: data.socialLinks),
      ],
    );
  }

  void _showLink(BuildContext context, String url) {
    if (url.startsWith('/')) {
      context.go(url);
      return;
    }
    showDialog<void>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: const Text('رابط'),
        content: SelectableText(url),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(dialogContext).pop(),
            child: const Text('إغلاق'),
          ),
        ],
      ),
    );
  }

  void _showNews(BuildContext context, NewsPost post) {
    showDialog<void>(
      context: context,
      builder: (dialogContext) => AlertDialog(
        title: Text(post.title),
        content: SelectableText(
          post.summary ?? 'لا يوجد ملخص لهذا الخبر.',
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(dialogContext).pop(),
            child: const Text('إغلاق'),
          ),
        ],
      ),
    );
  }
}

class _CategoryChip extends StatelessWidget {
  const _CategoryChip({
    required this.name,
    required this.count,
    required this.onTap,
  });

  final String name;
  final int count;
  final VoidCallback onTap;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return SizedBox(
      width: 148,
      child: Card(
        clipBehavior: Clip.antiAlias,
        child: InkWell(
          onTap: onTap,
          child: Padding(
            padding: const EdgeInsets.all(12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              mainAxisAlignment: MainAxisAlignment.center,
              children: [
                Icon(
                  Icons.category_outlined,
                  size: 20,
                  color: theme.colorScheme.primary,
                ),
                const SizedBox(height: 6),
                Text(
                  name,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: theme.textTheme.labelLarge?.copyWith(
                    fontWeight: FontWeight.w700,
                  ),
                ),
                const SizedBox(height: 2),
                Text(
                  '$count دورة',
                  style: theme.textTheme.labelSmall?.copyWith(
                    color: const Color(0xFF64748B),
                  ),
                ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}

class _InstructorCard extends StatelessWidget {
  const _InstructorCard({required this.instructor});

  final InstructorSummary instructor;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return SizedBox(
      width: 120,
      child: Card(
        child: Padding(
          padding: const EdgeInsets.all(8),
          child: Column(
            children: [
              ClipOval(
                child: SizedBox(
                  width: 44,
                  height: 44,
                  child: RemoteImage(
                    url: resolveMediaUrl(instructor.imageUrl),
                    borderRadius: BorderRadius.zero,
                    placeholderIcon: Icons.person_outline_rounded,
                  ),
                ),
              ),
              const SizedBox(height: 6),
              Text(
                instructor.name,
                maxLines: 1,
                overflow: TextOverflow.ellipsis,
                style: theme.textTheme.labelMedium?.copyWith(
                  fontWeight: FontWeight.w700,
                ),
              ),
              if (instructor.title != null)
                Text(
                  instructor.title!,
                  maxLines: 1,
                  overflow: TextOverflow.ellipsis,
                  style: theme.textTheme.labelSmall?.copyWith(
                    color: const Color(0xFF64748B),
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }
}
