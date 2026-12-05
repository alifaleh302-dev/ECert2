import '../core/utils/json_utils.dart';

class PortalProfile {
  const PortalProfile({
    required this.studentId,
    required this.studentNumber,
    required this.fullName,
    this.email,
    this.phone,
    this.university,
    this.college,
    this.specialization,
    this.academicLevel,
    this.joinedAt,
    this.emailVerified = false,
  });

  final int studentId;
  final String studentNumber;
  final String fullName;
  final String? email;
  final String? phone;
  final String? university;
  final String? college;
  final String? specialization;
  final String? academicLevel;
  final DateTime? joinedAt;
  final bool emailVerified;

  String get displayName => fullName.isNotEmpty ? fullName : 'طالب';

  static const empty = PortalProfile(
    studentId: 0,
    studentNumber: '',
    fullName: '',
  );

  factory PortalProfile.fromJson(Map<String, dynamic> json) {
    return PortalProfile(
      studentId: asInt(json['studentId']),
      studentNumber: asStringOr(json['studentNumber'], ''),
      fullName: asStringOr(json['fullName'], ''),
      email: asString(json['email']),
      phone: asString(json['phone']),
      university: asString(json['university']),
      college: asString(json['college']),
      specialization: asString(json['specialization']),
      academicLevel: asString(json['academicLevel']),
      joinedAt: asDate(json['joinedAt']),
      emailVerified: asBool(json['emailVerified']),
    );
  }
}

class PortalStats {
  const PortalStats({
    this.activeCourses = 0,
    this.completedCourses = 0,
    this.certificates = 0,
    this.outstanding = 0,
    this.paid = 0,
  });

  final int activeCourses;
  final int completedCourses;
  final int certificates;
  final double outstanding;
  final double paid;

  factory PortalStats.fromJson(Map<String, dynamic> json) {
    return PortalStats(
      activeCourses: asInt(json['activeCourses']),
      completedCourses: asInt(json['completedCourses']),
      certificates: asInt(json['certificates']),
      outstanding: asDouble(json['outstanding']),
      paid: asDouble(json['paid']),
    );
  }
}

class PortalCourseCard {
  const PortalCourseCard({
    required this.registrationId,
    required this.courseId,
    required this.courseName,
    this.courseNameEnglish,
    this.imageUrl,
    this.status,
    this.statusLabel,
    this.batchCode,
    this.startDate,
    this.endDate,
    this.deliveryLabel,
    this.total = 0,
    this.paid = 0,
    this.due = 0,
    this.invoiceNumber,
    this.certificateNumber,
    this.certificatePublicId,
    this.certificateIssueDate,
    this.certificateValid = false,
  });

  final int registrationId;
  final int courseId;
  final String courseName;
  final String? courseNameEnglish;
  final String? imageUrl;
  final String? status;
  final String? statusLabel;
  final String? batchCode;
  final DateTime? startDate;
  final DateTime? endDate;
  final String? deliveryLabel;
  final double total;
  final double paid;
  final double due;
  final String? invoiceNumber;
  final String? certificateNumber;
  final String? certificatePublicId;
  final DateTime? certificateIssueDate;
  final bool certificateValid;

  String get statusText {
    final label = statusLabel;
    if (label != null && label.isNotEmpty) return label;
    return 'حالة غير معروفة';
  }

  factory PortalCourseCard.fromJson(Map<String, dynamic> json) {
    return PortalCourseCard(
      registrationId: asInt(json['registrationId']),
      courseId: asInt(json['courseId']),
      courseName: asStringOr(json['courseName'], 'دورة'),
      courseNameEnglish: asString(json['courseNameEnglish']),
      imageUrl: asString(json['imageUrl']),
      status: asString(json['status']),
      statusLabel: asString(json['statusLabel']),
      batchCode: asString(json['batchCode']),
      startDate: asDate(json['startDate']),
      endDate: asDate(json['endDate']),
      deliveryLabel: asString(json['deliveryLabel']),
      total: asDouble(json['total']),
      paid: asDouble(json['paid']),
      due: asDouble(json['due']),
      invoiceNumber: asString(json['invoiceNumber']),
      certificateNumber: asString(json['certificateNumber']),
      certificatePublicId: asString(json['certificatePublicId']),
      certificateIssueDate: asDate(json['certificateIssueDate']),
      certificateValid: asBool(json['certificateValid']),
    );
  }
}

class PortalPaymentRow {
  const PortalPaymentRow({
    required this.paymentId,
    required this.invoiceNumber,
    required this.courseName,
    required this.amount,
    required this.method,
    this.date,
    this.reference,
  });

  final int paymentId;
  final String invoiceNumber;
  final String courseName;
  final double amount;
  final String method;
  final DateTime? date;
  final String? reference;

  String get methodLabel {
    switch (method) {
      case 'Cash':
        return 'نقداً';
      case 'EWallet':
        return 'محفظة إلكترونية';
      case 'Bank':
        return 'تحويل بنكي';
      default:
        return method.isEmpty ? 'غير محدد' : method;
    }
  }

  factory PortalPaymentRow.fromJson(Map<String, dynamic> json) {
    return PortalPaymentRow(
      paymentId: asInt(json['paymentId']),
      invoiceNumber: asStringOr(json['invoiceNumber'], '—'),
      courseName: asStringOr(json['courseName'], 'دورة'),
      amount: asDouble(json['amount']),
      method: asStringOr(json['method'], ''),
      date: asDate(json['date']),
      reference: asString(json['reference']),
    );
  }
}

class PortalInvoiceRow {
  const PortalInvoiceRow({
    required this.invoiceId,
    required this.invoiceNumber,
    required this.courseName,
    this.total = 0,
    this.paid = 0,
    this.due = 0,
    this.status,
    this.statusLabel,
    this.dueDate,
    this.isPaid = false,
  });

  final int invoiceId;
  final String invoiceNumber;
  final String courseName;
  final double total;
  final double paid;
  final double due;
  final String? status;
  final String? statusLabel;
  final DateTime? dueDate;
  final bool isPaid;

  factory PortalInvoiceRow.fromJson(Map<String, dynamic> json) {
    return PortalInvoiceRow(
      invoiceId: asInt(json['invoiceId']),
      invoiceNumber: asStringOr(json['invoiceNumber'], '—'),
      courseName: asStringOr(json['courseName'], 'دورة'),
      total: asDouble(json['total']),
      paid: asDouble(json['paid']),
      due: asDouble(json['due']),
      status: asString(json['status']),
      statusLabel: asString(json['statusLabel']),
      dueDate: asDate(json['dueDate']),
      isPaid: asBool(json['isPaid']),
    );
  }
}

class PortalCertificateRow {
  const PortalCertificateRow({
    required this.certificateId,
    required this.certificateNumber,
    required this.courseName,
    this.issueDate,
    this.status,
    this.statusLabel,
    this.publicId,
    this.signature,
    this.isValid = false,
  });

  final int certificateId;
  final String certificateNumber;
  final String courseName;
  final DateTime? issueDate;
  final String? status;
  final String? statusLabel;
  final String? publicId;
  final String? signature;
  final bool isValid;

  String get statusText {
    final label = statusLabel;
    if (label != null && label.isNotEmpty) return label;
    return isValid ? 'سارية' : 'غير صالحة';
  }

  factory PortalCertificateRow.fromJson(Map<String, dynamic> json) {
    return PortalCertificateRow(
      certificateId: asInt(json['certificateId']),
      certificateNumber: asStringOr(json['certificateNumber'], '—'),
      courseName: asStringOr(json['courseName'], 'دورة'),
      issueDate: asDate(json['issueDate']),
      status: asString(json['status']),
      statusLabel: asString(json['statusLabel']),
      publicId: asString(json['publicId']),
      signature: asString(json['signature']),
      isValid: asBool(json['isValid']),
    );
  }
}

class PortalApplicationRow {
  const PortalApplicationRow({
    required this.applicationId,
    required this.applicationNumber,
    required this.courseName,
    this.batchCode,
    this.stage,
    this.stageLabel,
    this.submittedAt,
    this.isTerminal = false,
  });

  final int applicationId;
  final String applicationNumber;
  final String courseName;
  final String? batchCode;
  final String? stage;
  final String? stageLabel;
  final DateTime? submittedAt;
  final bool isTerminal;

  factory PortalApplicationRow.fromJson(Map<String, dynamic> json) {
    return PortalApplicationRow(
      applicationId: asInt(json['applicationId']),
      applicationNumber: asStringOr(json['applicationNumber'], '—'),
      courseName: asStringOr(json['courseName'], 'دورة'),
      batchCode: asString(json['batchCode']),
      stage: asString(json['stage']),
      stageLabel: asString(json['stageLabel']),
      submittedAt: asDate(json['submittedAt']),
      isTerminal: asBool(json['isTerminal']),
    );
  }
}

class PortalNotification {
  const PortalNotification({
    required this.notificationId,
    required this.key,
    this.type,
    required this.title,
    this.message,
    this.url,
    this.publishedAt,
    this.isImportant = false,
    this.isRead = false,
  });

  final int notificationId;
  final String key;
  final String? type;
  final String title;
  final String? message;
  final String? url;
  final DateTime? publishedAt;
  final bool isImportant;
  final bool isRead;

  factory PortalNotification.fromJson(Map<String, dynamic> json) {
    return PortalNotification(
      notificationId: asInt(json['notificationId']),
      key: asStringOr(json['key'], ''),
      type: asString(json['type']),
      title: asStringOr(json['title'], 'إشعار'),
      message: asString(json['message']),
      url: asString(json['url']),
      publishedAt: asDate(json['publishedAt']),
      isImportant: asBool(json['isImportant']),
      isRead: asBool(json['isRead']),
    );
  }
}

class PortalNotificationsPage {
  const PortalNotificationsPage({
    this.notifications = const [],
    this.unreadCount = 0,
  });

  final List<PortalNotification> notifications;
  final int unreadCount;

  factory PortalNotificationsPage.fromJson(Map<String, dynamic> json) {
    return PortalNotificationsPage(
      notifications: asList(json['notifications'])
          .whereType<Map>()
          .map((item) => PortalNotification.fromJson(asMap(item)))
          .toList(growable: false),
      unreadCount: asInt(json['unreadCount']),
    );
  }
}

class PortalNotice {
  const PortalNotice({
    required this.id,
    required this.title,
    this.kindLabel,
    this.body,
    this.publishedAt,
    this.isImportant = false,
  });

  final String id;
  final String title;
  final String? kindLabel;
  final String? body;
  final DateTime? publishedAt;
  final bool isImportant;

  factory PortalNotice.fromJson(Map<String, dynamic> json) {
    return PortalNotice(
      id: asStringOr(json['id'], ''),
      title: asStringOr(json['title'], 'خبر'),
      kindLabel: asString(json['kindLabel']),
      body: asString(json['body']),
      publishedAt: asDate(json['publishedAt']),
      isImportant: asBool(json['isImportant']),
    );
  }
}

class PortalRecommendedCourse {
  const PortalRecommendedCourse({
    required this.courseId,
    required this.courseName,
    this.imageUrl,
    this.categoryName,
    this.shortDescription,
    this.price = 0,
    this.startDate,
    this.batchCode,
    this.deliveryLabel,
  });

  final int courseId;
  final String courseName;
  final String? imageUrl;
  final String? categoryName;
  final String? shortDescription;
  final double price;
  final DateTime? startDate;
  final String? batchCode;
  final String? deliveryLabel;

  factory PortalRecommendedCourse.fromJson(Map<String, dynamic> json) {
    return PortalRecommendedCourse(
      courseId: asInt(json['courseId']),
      courseName: asStringOr(json['courseName'], 'دورة'),
      imageUrl: asString(json['imageUrl']),
      categoryName: asString(json['categoryName']),
      shortDescription: asString(json['shortDescription']),
      price: asDouble(json['price']),
      startDate: asDate(json['startDate']),
      batchCode: asString(json['batchCode']),
      deliveryLabel: asString(json['deliveryLabel']),
    );
  }
}

class PortalNextSession {
  const PortalNextSession({
    required this.courseName,
    this.batchCode,
    this.startDate,
    this.deliveryLabel,
  });

  final String courseName;
  final String? batchCode;
  final DateTime? startDate;
  final String? deliveryLabel;

  factory PortalNextSession.fromJson(Map<String, dynamic> json) {
    return PortalNextSession(
      courseName: asStringOr(json['courseName'], 'دورة'),
      batchCode: asString(json['batchCode']),
      startDate: asDate(json['startDate']),
      deliveryLabel: asString(json['deliveryLabel']),
    );
  }
}

class PortalDashboard {
  const PortalDashboard({
    required this.profile,
    required this.stats,
    this.courses = const [],
    this.recentPayments = const [],
    this.applications = const [],
    this.nextSession,
    this.notifications = const [],
    this.unreadNotifications = 0,
    this.news = const [],
    this.recommendedCourses = const [],
  });

  final PortalProfile profile;
  final PortalStats stats;
  final List<PortalCourseCard> courses;
  final List<PortalPaymentRow> recentPayments;
  final List<PortalApplicationRow> applications;
  final PortalNextSession? nextSession;
  final List<PortalNotification> notifications;
  final int unreadNotifications;
  final List<PortalNotice> news;
  final List<PortalRecommendedCourse> recommendedCourses;

  factory PortalDashboard.fromJson(Map<String, dynamic> json) {
    final next = asMapOrNull(json['nextSession']);
    return PortalDashboard(
      profile: PortalProfile.fromJson(asMap(json['profile'])),
      stats: PortalStats.fromJson(asMap(json['stats'])),
      courses: asList(json['courses'])
          .whereType<Map>()
          .map((item) => PortalCourseCard.fromJson(asMap(item)))
          .toList(growable: false),
      recentPayments: asList(json['recentPayments'])
          .whereType<Map>()
          .map((item) => PortalPaymentRow.fromJson(asMap(item)))
          .toList(growable: false),
      applications: asList(json['applications'])
          .whereType<Map>()
          .map((item) => PortalApplicationRow.fromJson(asMap(item)))
          .toList(growable: false),
      nextSession: next == null ? null : PortalNextSession.fromJson(next),
      notifications: asList(json['notifications'])
          .whereType<Map>()
          .map((item) => PortalNotification.fromJson(asMap(item)))
          .toList(growable: false),
      unreadNotifications: asInt(json['unreadNotifications']),
      news: asList(json['news'])
          .whereType<Map>()
          .map((item) => PortalNotice.fromJson(asMap(item)))
          .toList(growable: false),
      recommendedCourses: asList(json['recommendedCourses'])
          .whereType<Map>()
          .map((item) => PortalRecommendedCourse.fromJson(asMap(item)))
          .toList(growable: false),
    );
  }
}
