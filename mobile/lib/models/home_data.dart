import '../core/theme/app_palette.dart';
import '../core/utils/json_utils.dart';
import 'content_models.dart';
import 'course_models.dart';
import 'site_models.dart';

class HomeData {
  const HomeData({
    required this.site,
    required this.theme,
    required this.hero,
    required this.stats,
    this.socialLinks = const [],
    this.categories = const [],
    this.featuredCourses = const [],
    this.latestNews = const [],
    this.instructors = const [],
  });

  final SiteInfo site;
  final AppThemeColors theme;
  final HomeHero hero;
  final HomeStats stats;
  final List<SocialLink> socialLinks;
  final List<CourseCategory> categories;
  final List<CourseCard> featuredCourses;
  final List<NewsPost> latestNews;
  final List<InstructorSummary> instructors;

  bool get hasContent =>
      hero.slides.isNotEmpty ||
      categories.isNotEmpty ||
      featuredCourses.isNotEmpty ||
      latestNews.isNotEmpty;

  factory HomeData.fromJson(Map<String, dynamic> json) {
    return HomeData(
      site: SiteInfo.fromJson(asMap(json['site'])),
      theme: AppThemeColors.fromJson(asMap(json['theme'])),
      hero: HomeHero.fromJson(asMap(json['hero'])),
      stats: HomeStats.fromJson(asMap(json['stats'])),
      socialLinks: asList(json['socialLinks'])
          .whereType<Map>()
          .map((item) => SocialLink.fromJson(asMap(item)))
          .toList(growable: false),
      categories: asList(json['categories'])
          .whereType<Map>()
          .map((item) => CourseCategory.fromJson(asMap(item)))
          .toList(growable: false),
      featuredCourses: asList(json['featuredCourses'])
          .whereType<Map>()
          .map((item) => CourseCard.fromJson(asMap(item)))
          .toList(growable: false),
      latestNews: asList(json['latestNews'])
          .whereType<Map>()
          .map((item) => NewsPost.fromJson(asMap(item)))
          .toList(growable: false),
      instructors: asList(json['instructors'])
          .whereType<Map>()
          .map((item) => InstructorSummary.fromJson(asMap(item)))
          .toList(growable: false),
    );
  }
}

/// Home payload plus the raw JSON used for the offline cache.
class HomeSnapshot {
  const HomeSnapshot({required this.data, required this.raw});

  final HomeData data;
  final Map<String, dynamic> raw;
}
