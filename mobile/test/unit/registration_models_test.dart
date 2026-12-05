import 'package:ecert_mobile/models/registration_models.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('parses the registration form including missing identity flags', () {
    final form = RegistrationForm.fromJson(const {
      'courseId': 9,
      'courseName': 'دورة اختبار',
      'courseNameEnglish': 'Test Course',
      'basePrice': 500,
      'certificateFee': {'name': 'رسوم الشهادة', 'amount': 250},
      'batches': [
        {
          'batchId': 4,
          'batchCode': 'B-1',
          'name': 'الدفعة الأولى',
          'startDate': '2026-03-01T00:00:00Z',
          'seatsRemaining': 3,
          'waitlistOnly': false,
          'price': 500,
        },
      ],
      'selectedBatchId': 4,
      'studentNumber': 'STU-1',
      'fullNameArabic': 'طالب',
      'fullNameEnglish': 'Student',
      'phone': '+967700000000',
      'email': 'student@example.com',
      'emailVerified': true,
      'needsGender': true,
      'needsAcademicCompletion': true,
      'needsUniversitySelection': true,
      'needsCollegeSelection': true,
      'needsSpecializationSelection': true,
      'needsLevelSelection': true,
      'universities': [
        {'id': 1, 'name': 'جامعة', 'parentId': null},
      ],
      'colleges': [
        {'id': 2, 'name': 'كلية', 'parentId': 1},
      ],
      'specializations': [
        {'id': 3, 'name': 'تخصص', 'parentId': 2},
      ],
      'levels': [
        {'id': 4, 'name': 'المستوى الأول', 'parentId': 3},
      ],
      'totalWithCertificate': 750,
    });

    expect(form.courseId, 9);
    expect(form.hasBatches, isTrue);
    expect(form.initialBatch?.batchId, 4);
    expect(form.initialBatch?.seatsLabel, '3 مقعد متاح');
    expect(form.certificateFee?.amount, 250);
    expect(form.needsIdentity, isTrue);
    expect(form.needsGender, isTrue);
    expect(form.needsUniversitySelection, isTrue);
    expect(form.universities.single.name, 'جامعة');
    expect(form.colleges.single.parentId, 1);
    expect(form.levels.single.name, 'المستوى الأول');
    expect(form.totalFor(withCertificate: true), 750);
    expect(form.totalFor(withCertificate: false), 500);
  });

  test('serialises only the non-identity application fields', () {
    final request = const RegistrationRequest(
      courseId: 9,
      batchId: 4,
      wantsCertificate: true,
      heardFrom: 'فيسبوك',
      acceptTerms: true,
      gender: 'Male',
    );

    expect(request.toJson(), {
      'courseId': 9,
      'batchId': 4,
      'wantsCertificate': true,
      'heardFrom': 'فيسبوك',
      'acceptTerms': true,
      'fullNameArabic': null,
      'fullNameEnglish': null,
      'gender': 'Male',
      'universityId': null,
      'collegeId': null,
      'academicSpecializationId': null,
      'academicLevel': null,
    });
  });

  test('parses the application receipt', () {
    final receipt = ApplicationReceipt.fromJson(const {
      'applicationId': 77,
      'applicationNumber': 'APP-77',
      'courseName': 'دورة اختبار',
      'batchCode': 'B-1',
      'stage': 'Submitted',
      'stageLabel': 'تم الإرسال',
      'waitlisted': false,
    });

    expect(receipt.applicationId, 77);
    expect(receipt.applicationNumber, 'APP-77');
    expect(receipt.stageLabel, 'تم الإرسال');
    expect(receipt.waitlisted, isFalse);
  });
}
