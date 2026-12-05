import '../core/utils/json_utils.dart';

class SiteInfo {
  const SiteInfo({
    required this.name,
    this.tagline,
    this.logoUrl,
    this.phone,
    this.email,
    this.address,
    this.workingHours,
  });

  final String name;
  final String? tagline;
  final String? logoUrl;
  final String? phone;
  final String? email;
  final String? address;
  final String? workingHours;

  factory SiteInfo.fromJson(Map<String, dynamic> json) {
    return SiteInfo(
      name: asStringOr(json['name'], 'ECert'),
      tagline: asString(json['tagline']),
      logoUrl: asString(json['logoUrl']),
      phone: asString(json['phone']),
      email: asString(json['email']),
      address: asString(json['address']),
      workingHours: asString(json['workingHours']),
    );
  }
}

class HeroSlide {
  const HeroSlide({
    required this.title,
    this.description,
    this.imageUrl,
    this.button1Text,
    this.button1Url,
    this.button2Text,
    this.button2Url,
  });

  final String title;
  final String? description;
  final String? imageUrl;
  final String? button1Text;
  final String? button1Url;
  final String? button2Text;
  final String? button2Url;

  factory HeroSlide.fromJson(Map<String, dynamic> json) {
    return HeroSlide(
      title: asStringOr(json['title'], 'مركز ECert للتدريب'),
      description: asString(json['description']),
      imageUrl: asString(json['imageUrl']),
      button1Text: asString(json['button1Text']),
      button1Url: asString(json['button1Url']),
      button2Text: asString(json['button2Text']),
      button2Url: asString(json['button2Url']),
    );
  }
}

class HomeHero {
  const HomeHero({this.slides = const [], this.animatedTexts = const []});

  final List<HeroSlide> slides;
  final List<String> animatedTexts;

  bool get isEmpty => slides.isEmpty && animatedTexts.isEmpty;

  factory HomeHero.fromJson(Map<String, dynamic> json) {
    return HomeHero(
      slides: asList(json['slides'])
          .whereType<Map>()
          .map((item) => HeroSlide.fromJson(asMap(item)))
          .toList(growable: false),
      animatedTexts: asList(json['animatedTexts'])
          .map(asString)
          .whereType<String>()
          .toList(growable: false),
    );
  }
}

class StatsCard {
  const StatsCard({
    required this.label,
    required this.value,
    this.iconClass,
    this.color,
  });

  final String label;
  final int value;
  final String? iconClass;
  final String? color;

  factory StatsCard.fromJson(Map<String, dynamic> json) {
    return StatsCard(
      label: asStringOr(json['label'], 'إحصائية'),
      value: asInt(json['value']),
      iconClass: asString(json['iconClass']),
      color: asString(json['color']),
    );
  }
}

class HomeStats {
  const HomeStats({
    this.courses = 0,
    this.instructors = 0,
    this.trainees = 0,
    this.certificates = 0,
    this.cards = const [],
  });

  final int courses;
  final int instructors;
  final int trainees;
  final int certificates;
  final List<StatsCard> cards;

  /// Prefers server-provided cards; otherwise builds the four documented
  /// counters with Arabic labels.
  List<StatsCard> get displayCards {
    if (cards.isNotEmpty) return cards;
    return [
      StatsCard(label: 'الدورات', value: courses),
      StatsCard(label: 'المدربون', value: instructors),
      StatsCard(label: 'المتدربون', value: trainees),
      StatsCard(label: 'الشهادات', value: certificates),
    ];
  }

  factory HomeStats.fromJson(Map<String, dynamic> json) {
    return HomeStats(
      courses: asInt(json['courses']),
      instructors: asInt(json['instructors']),
      trainees: asInt(json['trainees']),
      certificates: asInt(json['certificates']),
      cards: asList(json['cards'])
          .whereType<Map>()
          .map((item) => StatsCard.fromJson(asMap(item)))
          .toList(growable: false),
    );
  }
}

class SocialLink {
  const SocialLink({required this.platform, required this.url, this.iconClass});

  final String platform;
  final String url;
  final String? iconClass;

  factory SocialLink.fromJson(Map<String, dynamic> json) {
    return SocialLink(
      platform: asStringOr(json['platform'], 'رابط'),
      url: asStringOr(json['url'], ''),
      iconClass: asString(json['iconClass']),
    );
  }
}

class InstructorSummary {
  const InstructorSummary({
    required this.id,
    required this.name,
    this.title,
    this.imageUrl,
  });

  final int id;
  final String name;
  final String? title;
  final String? imageUrl;

  factory InstructorSummary.fromJson(Map<String, dynamic> json) {
    return InstructorSummary(
      id: asInt(json['id']),
      name: asStringOr(json['name'], 'مدرب'),
      title: asString(json['title']),
      imageUrl: asString(json['imageUrl']),
    );
  }
}
