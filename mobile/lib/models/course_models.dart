import '../core/utils/formatters.dart';
import '../core/utils/json_utils.dart';

class CourseCategory {
  const CourseCategory({
    required this.id,
    required this.name,
    this.description,
    this.iconUrl,
    this.courseCount = 0,
  });

  final int id;
  final String name;
  final String? description;
  final String? iconUrl;
  final int courseCount;

  factory CourseCategory.fromJson(Map<String, dynamic> json) {
    return CourseCategory(
      id: asInt(json['id']),
      name: asStringOr(json['name'], 'فئة'),
      description: asString(json['description']),
      iconUrl: asString(json['iconUrl']),
      courseCount: asInt(json['courseCount']),
    );
  }
}

class CourseCard {
  const CourseCard({
    required this.id,
    required this.title,
    this.titleEnglish,
    this.summary,
    this.imageUrl,
    this.categoryId,
    this.categoryName,
    this.price,
    this.finalPrice,
    this.isFree = false,
    this.status,
    this.nextStartDate,
    this.durationText,
    this.location,
    this.instructorNames = const [],
    this.isFeatured = false,
    this.seatsAvailable,
    this.hasAcceptingBatch = false,
  });

  final int id;
  final String title;
  final String? titleEnglish;
  final String? summary;
  final String? imageUrl;
  final int? categoryId;
  final String? categoryName;
  final double? price;
  final double? finalPrice;
  final bool isFree;
  final String? status;
  final DateTime? nextStartDate;
  final String? durationText;
  final String? location;
  final List<String> instructorNames;
  final bool isFeatured;
  final int? seatsAvailable;
  final bool hasAcceptingBatch;

  double? get effectivePrice => finalPrice ?? price;

  String get priceLabel {
    if (isFree) return 'مجاناً';
    final value = effectivePrice;
    if (value == null) return 'السعر عند الطلب';
    if (value <= 0) return 'مجاناً';
    return Formatters.money(value);
  }

  String get seatsLabel => Formatters.seats(seatsAvailable);

  factory CourseCard.fromJson(Map<String, dynamic> json) {
    return CourseCard(
      id: asInt(json['id']),
      title: asStringOr(
        json['title'] ?? json['courseName'],
        'دورة تدريبية',
      ),
      titleEnglish: asString(json['titleEnglish']),
      summary: asString(json['summary'] ?? json['shortDescription']),
      imageUrl: asString(json['imageUrl']),
      categoryId: asIntOrNull(json['categoryId']),
      categoryName: asString(json['categoryName']),
      price: asDoubleOrNull(json['price']),
      finalPrice: asDoubleOrNull(json['finalPrice']),
      isFree: asBool(json['isFree']),
      status: asString(json['status']),
      nextStartDate: asDate(json['nextStartDate'] ?? json['startDate']),
      durationText: asString(json['durationText']),
      location: asString(json['location']),
      instructorNames: _parseInstructors(json['instructorNames']),
      isFeatured: asBool(json['isFeatured']),
      seatsAvailable: asIntOrNull(json['seatsAvailable']),
      hasAcceptingBatch: asBool(json['hasAcceptingBatch']),
    );
  }

  static List<String> _parseInstructors(Object? value) {
    return asList(value)
        .map((item) {
          if (item is Map) return asString(item['name']);
          return asString(item);
        })
        .whereType<String>()
        .toList(growable: false);
  }
}

String courseStatusLabel(String? status) {
  switch (status) {
    case 'OpenForRegistration':
      return 'التسجيل مفتوح';
    case 'Closed':
      return 'التسجيل مغلق';
    case 'InProgress':
      return 'الدورة جارية';
    case 'Completed':
      return 'الدورة منتهية';
    case 'Cancelled':
      return 'الدورة ملغاة';
    case 'Draft':
      return 'غير منشورة';
    default:
      return 'حالة غير معروفة';
  }
}

class CoursePartner {
  const CoursePartner({required this.name, this.logoUrl});

  final String name;
  final String? logoUrl;

  factory CoursePartner.fromJson(Map<String, dynamic> json) {
    return CoursePartner(
      name: asStringOr(json['name'], 'شريك'),
      logoUrl: asString(json['logoUrl']),
    );
  }
}

class CertificateFee {
  const CertificateFee({required this.name, required this.amount, this.description});

  final String name;
  final double amount;
  final String? description;

  factory CertificateFee.fromJson(Map<String, dynamic> json) {
    return CertificateFee(
      name: asStringOr(json['name'], 'رسوم الشهادة'),
      amount: asDouble(json['amount']),
      description: asString(json['description']),
    );
  }
}

class CourseBatch {
  const CourseBatch({
    required this.id,
    this.code,
    this.name,
    this.startDate,
    this.endDate,
    this.schedule,
    this.deliveryMode,
    this.deliveryModeLabel,
    this.location,
    this.capacity,
    this.remainingSeats,
    this.price,
    this.isAcceptingApplications = false,
    this.isFull = false,
  });

  final int id;
  final String? code;
  final String? name;
  final DateTime? startDate;
  final DateTime? endDate;
  final String? schedule;
  final String? deliveryMode;
  final String? deliveryModeLabel;
  final String? location;
  final int? capacity;
  final int? remainingSeats;
  final double? price;
  final bool isAcceptingApplications;
  final bool isFull;

  String get displayName {
    final batchName = name;
    if (batchName != null && batchName.isNotEmpty) return batchName;
    final batchCode = code;
    if (batchCode != null && batchCode.isNotEmpty) return batchCode;
    return 'دفعة';
  }

  String get deliveryLabel {
    final label = deliveryModeLabel;
    if (label != null && label.isNotEmpty) return label;
    switch (deliveryMode) {
      case 'InPerson':
        return 'حضوري';
      case 'Online':
        return 'عن بُعد';
      case 'Hybrid':
        return 'مدمج';
      default:
        return 'غير محدد';
    }
  }

  String get seatsLabel {
    if (isFull) return 'الدفعة مكتملة';
    return Formatters.seats(remainingSeats);
  }

  factory CourseBatch.fromJson(Map<String, dynamic> json) {
    return CourseBatch(
      id: asInt(json['id']),
      code: asString(json['code']),
      name: asString(json['name']),
      startDate: asDate(json['startDate']),
      endDate: asDate(json['endDate']),
      schedule: asString(json['schedule']),
      deliveryMode: asString(json['deliveryMode']),
      deliveryModeLabel: asString(json['deliveryModeLabel']),
      location: asString(json['location']),
      capacity: asIntOrNull(json['capacity']),
      remainingSeats: asIntOrNull(json['remainingSeats']),
      price: asDoubleOrNull(json['price']),
      isAcceptingApplications: asBool(json['isAcceptingApplications']),
      isFull: asBool(json['isFull']),
    );
  }
}

class CourseDetail {
  const CourseDetail({
    required this.card,
    this.description,
    this.objectives,
    this.content,
    this.partners = const [],
    this.certificateFee,
    this.batches = const [],
  });

  final CourseCard card;
  final String? description;
  final String? objectives;
  final String? content;
  final List<CoursePartner> partners;
  final CertificateFee? certificateFee;
  final List<CourseBatch> batches;

  factory CourseDetail.fromJson(Map<String, dynamic> json) {
    final feeJson = asMapOrNull(json['certificateFee']);
    return CourseDetail(
      card: CourseCard.fromJson(json),
      description: asString(json['description']),
      objectives: asString(json['objectives']),
      content: asString(json['content']),
      partners: asList(json['partners'])
          .whereType<Map>()
          .map((item) => CoursePartner.fromJson(asMap(item)))
          .toList(growable: false),
      certificateFee: feeJson == null ? null : CertificateFee.fromJson(feeJson),
      batches: asList(json['batches'])
          .whereType<Map>()
          .map((item) => CourseBatch.fromJson(asMap(item)))
          .toList(growable: false),
    );
  }
}
