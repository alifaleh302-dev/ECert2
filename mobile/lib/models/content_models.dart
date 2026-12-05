import '../core/utils/json_utils.dart';

class NewsPost {
  const NewsPost({
    required this.id,
    required this.title,
    this.slug,
    this.summary,
    this.imageUrl,
    this.publishedAt,
    this.categoryName,
    this.type,
  });

  final int id;
  final String title;
  final String? slug;
  final String? summary;
  final String? imageUrl;
  final DateTime? publishedAt;
  final String? categoryName;
  final String? type;

  factory NewsPost.fromJson(Map<String, dynamic> json) {
    return NewsPost(
      id: asInt(json['id']),
      title: asStringOr(json['title'], 'خبر'),
      slug: asString(json['slug']),
      summary: asString(json['summary'] ?? json['excerpt']),
      imageUrl: asString(json['imageUrl']),
      publishedAt: asDate(json['publishedAt'] ?? json['createdAt']),
      categoryName: asString(json['categoryName']),
      type: asString(json['type']),
    );
  }
}

class CertificateVerification {
  const CertificateVerification({
    required this.valid,
    this.publicId,
    this.studentName,
    this.courseName,
    this.issuedAt,
    this.status,
    this.verificationUrl,
  });

  final bool valid;
  final String? publicId;
  final String? studentName;
  final String? courseName;
  final DateTime? issuedAt;
  final String? status;
  final String? verificationUrl;

  factory CertificateVerification.fromJson(Map<String, dynamic> json) {
    return CertificateVerification(
      valid: asBool(json['valid']),
      publicId: asString(json['publicId']),
      studentName: asString(json['studentName']),
      courseName: asString(json['courseName']),
      issuedAt: asDate(json['issuedAt']),
      status: asString(json['status']),
      verificationUrl: asString(json['verificationUrl']),
    );
  }

  String get statusLabel {
    switch (status) {
      case 'Valid':
        return 'سارية';
      case 'Expired':
        return 'منتهية';
      case 'Revoked':
        return 'ملغاة';
      case 'Cancelled':
        return 'ملغاة';
      default:
        return valid ? 'سارية' : 'غير صالحة';
    }
  }
}
