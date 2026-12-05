import '../core/utils/json_utils.dart';

class RegistrationFee {
  const RegistrationFee({
    required this.name,
    required this.amount,
    this.description,
  });

  final String name;
  final double amount;
  final String? description;

  factory RegistrationFee.fromJson(Map<String, dynamic> json) {
    return RegistrationFee(
      name: asStringOr(json['name'], 'رسوم الشهادة'),
      amount: asDouble(json['amount']),
      description: asString(json['description']),
    );
  }
}

class RegistrationBatch {
  const RegistrationBatch({
    required this.batchId,
    required this.batchCode,
    this.name,
    this.startDate,
    this.endDate,
    this.seatsRemaining,
    this.waitlistOnly = false,
    required this.price,
  });

  final int batchId;
  final String batchCode;
  final String? name;
  final DateTime? startDate;
  final DateTime? endDate;
  final int? seatsRemaining;
  final bool waitlistOnly;
  final double price;

  String get displayName {
    final batchName = name;
    if (batchName != null && batchName.isNotEmpty) {
      return '$batchCode — $batchName';
    }
    return batchCode;
  }

  String get seatsLabel {
    if (waitlistOnly) return 'قائمة انتظار';
    final seats = seatsRemaining;
    if (seats == null) return 'مقاعد متاحة';
    if (seats <= 0) return 'مكتملة';
    return '$seats مقعد متاح';
  }

  factory RegistrationBatch.fromJson(Map<String, dynamic> json) {
    return RegistrationBatch(
      batchId: asInt(json['batchId']),
      batchCode: asStringOr(json['batchCode'], 'دفعة'),
      name: asString(json['name']),
      startDate: asDate(json['startDate']),
      endDate: asDate(json['endDate']),
      seatsRemaining: asIntOrNull(json['seatsRemaining']),
      waitlistOnly: asBool(json['waitlistOnly']),
      price: asDouble(json['price']),
    );
  }
}

class RegistrationAcademicOption {
  const RegistrationAcademicOption({
    required this.id,
    required this.name,
    this.parentId,
  });

  final int id;
  final String name;
  final int? parentId;

  factory RegistrationAcademicOption.fromJson(Map<String, dynamic> json) {
    return RegistrationAcademicOption(
      id: asInt(json['id']),
      name: asStringOr(json['name'], ''),
      parentId: asIntOrNull(json['parentId']),
    );
  }
}

class RegistrationForm {
  const RegistrationForm({
    required this.courseId,
    required this.courseName,
    this.courseNameEnglish,
    this.requiresAcademicDetails = false,
    this.basePrice = 0,
    this.certificateFee,
    this.batches = const [],
    this.selectedBatchId,
    this.waitlistOnly = false,
    this.wantsCertificate = false,
    this.heardFrom,
    this.acceptTerms = false,
    required this.studentNumber,
    this.fullNameArabic,
    this.fullNameEnglish,
    this.gender,
    required this.phone,
    this.email,
    this.emailVerified = false,
    this.universityName,
    this.collegeName,
    this.specializationName,
    this.academicLevel,
    this.needsArabicName = false,
    this.needsEnglishName = false,
    this.needsGender = false,
    this.needsAcademicCompletion = false,
    this.needsUniversitySelection = false,
    this.needsCollegeSelection = false,
    this.needsSpecializationSelection = false,
    this.needsLevelSelection = false,
    this.universityId,
    this.collegeId,
    this.academicSpecializationId,
    this.universities = const [],
    this.colleges = const [],
    this.specializations = const [],
    this.levels = const [],
    this.genderLabel = 'غير محدد',
    this.emailStateLabel = 'غير مضاف',
    this.certificateAmount = 0,
    this.totalWithCertificate = 0,
  });

  final int courseId;
  final String courseName;
  final String? courseNameEnglish;
  final bool requiresAcademicDetails;
  final double basePrice;
  final RegistrationFee? certificateFee;
  final List<RegistrationBatch> batches;
  final int? selectedBatchId;
  final bool waitlistOnly;
  final bool wantsCertificate;
  final String? heardFrom;
  final bool acceptTerms;
  final String studentNumber;
  final String? fullNameArabic;
  final String? fullNameEnglish;
  final String? gender;
  final String phone;
  final String? email;
  final bool emailVerified;
  final String? universityName;
  final String? collegeName;
  final String? specializationName;
  final String? academicLevel;
  final bool needsArabicName;
  final bool needsEnglishName;
  final bool needsGender;
  final bool needsAcademicCompletion;
  final bool needsUniversitySelection;
  final bool needsCollegeSelection;
  final bool needsSpecializationSelection;
  final bool needsLevelSelection;
  final int? universityId;
  final int? collegeId;
  final int? academicSpecializationId;
  final List<RegistrationAcademicOption> universities;
  final List<RegistrationAcademicOption> colleges;
  final List<RegistrationAcademicOption> specializations;
  final List<RegistrationAcademicOption> levels;
  final String genderLabel;
  final String emailStateLabel;
  final double certificateAmount;
  final double totalWithCertificate;

  bool get hasBatches => batches.isNotEmpty;

  bool get needsIdentity =>
      needsArabicName ||
      needsEnglishName ||
      needsGender ||
      needsAcademicCompletion;

  double totalFor({required bool withCertificate}) =>
      withCertificate ? totalWithCertificate : basePrice;

  RegistrationBatch? get initialBatch {
    final selected = selectedBatchId;
    if (selected != null) {
      for (final batch in batches) {
        if (batch.batchId == selected) return batch;
      }
    }
    for (final batch in batches) {
      if (!batch.waitlistOnly) return batch;
    }
    return batches.isEmpty ? null : batches.first;
  }

  factory RegistrationForm.fromJson(Map<String, dynamic> json) {
    final fee = asMapOrNull(json['certificateFee']);
    return RegistrationForm(
      courseId: asInt(json['courseId']),
      courseName: asStringOr(json['courseName'], 'دورة'),
      courseNameEnglish: asString(json['courseNameEnglish']),
      requiresAcademicDetails: asBool(json['requiresAcademicDetails']),
      basePrice: asDouble(json['basePrice']),
      certificateFee: fee == null ? null : RegistrationFee.fromJson(fee),
      batches: asList(json['batches'])
          .whereType<Map>()
          .map((item) => RegistrationBatch.fromJson(asMap(item)))
          .toList(growable: false),
      selectedBatchId: asIntOrNull(json['selectedBatchId']),
      waitlistOnly: asBool(json['waitlistOnly']),
      wantsCertificate: asBool(json['wantsCertificate']),
      heardFrom: asString(json['heardFrom']),
      acceptTerms: asBool(json['acceptTerms']),
      studentNumber: asStringOr(json['studentNumber'], ''),
      fullNameArabic: asString(json['fullNameArabic']),
      fullNameEnglish: asString(json['fullNameEnglish']),
      gender: asString(json['gender']),
      phone: asStringOr(json['phone'], ''),
      email: asString(json['email']),
      emailVerified: asBool(json['emailVerified']),
      universityName: asString(json['universityName']),
      collegeName: asString(json['collegeName']),
      specializationName: asString(json['specializationName']),
      academicLevel: asString(json['academicLevel']),
      needsArabicName: asBool(json['needsArabicName']),
      needsEnglishName: asBool(json['needsEnglishName']),
      needsGender: asBool(json['needsGender']),
      needsAcademicCompletion: asBool(json['needsAcademicCompletion']),
      needsUniversitySelection: asBool(json['needsUniversitySelection']),
      needsCollegeSelection: asBool(json['needsCollegeSelection']),
      needsSpecializationSelection: asBool(
        json['needsSpecializationSelection'],
      ),
      needsLevelSelection: asBool(json['needsLevelSelection']),
      universityId: asIntOrNull(json['universityId']),
      collegeId: asIntOrNull(json['collegeId']),
      academicSpecializationId: asIntOrNull(json['academicSpecializationId']),
      universities: _parseOptions(json['universities']),
      colleges: _parseOptions(json['colleges']),
      specializations: _parseOptions(json['specializations']),
      levels: _parseOptions(json['levels']),
      genderLabel: asStringOr(json['genderLabel'], 'غير محدد'),
      emailStateLabel: asStringOr(json['emailStateLabel'], 'غير مضاف'),
      certificateAmount: asDouble(json['certificateAmount']),
      totalWithCertificate: asDouble(json['totalWithCertificate']),
    );
  }

  static List<RegistrationAcademicOption> _parseOptions(Object? value) {
    return asList(value)
        .whereType<Map>()
        .map((item) => RegistrationAcademicOption.fromJson(asMap(item)))
        .toList(growable: false);
  }
}

class RegistrationRequest {
  const RegistrationRequest({
    required this.courseId,
    this.batchId,
    this.wantsCertificate = false,
    this.heardFrom,
    this.acceptTerms = false,
    this.fullNameArabic,
    this.fullNameEnglish,
    this.gender,
    this.universityId,
    this.collegeId,
    this.academicSpecializationId,
    this.academicLevel,
  });

  final int courseId;
  final int? batchId;
  final bool wantsCertificate;
  final String? heardFrom;
  final bool acceptTerms;
  final String? fullNameArabic;
  final String? fullNameEnglish;
  final String? gender;
  final int? universityId;
  final int? collegeId;
  final int? academicSpecializationId;
  final String? academicLevel;

  Map<String, dynamic> toJson() => <String, dynamic>{
    'courseId': courseId,
    'batchId': batchId,
    'wantsCertificate': wantsCertificate,
    'heardFrom': heardFrom,
    'acceptTerms': acceptTerms,
    'fullNameArabic': fullNameArabic,
    'fullNameEnglish': fullNameEnglish,
    'gender': gender,
    'universityId': universityId,
    'collegeId': collegeId,
    'academicSpecializationId': academicSpecializationId,
    'academicLevel': academicLevel,
  };
}

class ApplicationReceipt {
  const ApplicationReceipt({
    required this.applicationId,
    required this.applicationNumber,
    required this.courseName,
    this.batchCode,
    required this.stage,
    required this.stageLabel,
    this.waitlisted = false,
  });

  final int applicationId;
  final String applicationNumber;
  final String courseName;
  final String? batchCode;
  final String stage;
  final String stageLabel;
  final bool waitlisted;

  factory ApplicationReceipt.fromJson(Map<String, dynamic> json) {
    return ApplicationReceipt(
      applicationId: asInt(json['applicationId']),
      applicationNumber: asStringOr(json['applicationNumber'], ''),
      courseName: asStringOr(json['courseName'], ''),
      batchCode: asString(json['batchCode']),
      stage: asStringOr(json['stage'], ''),
      stageLabel: asStringOr(json['stageLabel'], ''),
      waitlisted: asBool(json['waitlisted']),
    );
  }
}
