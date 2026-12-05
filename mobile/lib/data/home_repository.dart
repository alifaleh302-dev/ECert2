import '../core/api/api_client.dart';
import '../core/api/api_models.dart';
import '../core/config/app_config.dart';
import '../core/utils/json_utils.dart';
import '../models/content_models.dart';
import '../models/course_models.dart';
import '../models/home_data.dart';

abstract class HomeRepository {
  Future<HomeSnapshot> fetchHome();

  Future<List<CourseCategory>> fetchCategories();

  Future<Paged<CourseCard>> fetchCourses({
    String? search,
    int? categoryId,
    int page = 1,
    int pageSize = AppConfig.pageSize,
  });

  Future<CourseDetail> fetchCourse(int id);

  Future<CertificateVerification> verifyCertificate(
    String publicId, {
    String? signature,
  });
}

class HttpHomeRepository implements HomeRepository {
  HttpHomeRepository(this._api);

  final ApiClient _api;

  @override
  Future<HomeSnapshot> fetchHome() async {
    final payload = await _api.getPayload('/api/v1/public/home', auth: false);
    final raw = asMap(payload);
    return HomeSnapshot(data: HomeData.fromJson(raw), raw: raw);
  }

  @override
  Future<List<CourseCategory>> fetchCategories() async {
    final payload = await _api.getPayload(
      '/api/v1/public/categories',
      auth: false,
    );
    final list = payload is List
        ? payload
        : asList(asMap(payload)['categories'] ?? asMap(payload)['items']);
    return list
        .whereType<Map>()
        .map((item) => CourseCategory.fromJson(asMap(item)))
        .toList(growable: false);
  }

  @override
  Future<Paged<CourseCard>> fetchCourses({
    String? search,
    int? categoryId,
    int page = 1,
    int pageSize = AppConfig.pageSize,
  }) async {
    final query = <String, dynamic>{'page': page, 'pageSize': pageSize};
    final term = search?.trim();
    if (term != null && term.isNotEmpty) query['search'] = term;
    if (categoryId != null) query['categoryId'] = categoryId;

    final payload = await _api.getPayload(
      '/api/v1/public/courses',
      auth: false,
      query: query,
    );
    return Paged.fromPayload(payload, CourseCard.fromJson);
  }

  @override
  Future<CourseDetail> fetchCourse(int id) async {
    final payload = await _api.getObject(
      '/api/v1/public/courses/$id',
      auth: false,
    );
    final nested = asMapOrNull(payload['course']);
    if (nested != null && nested.isNotEmpty) {
      return CourseDetail.fromJson(
        <String, dynamic>{...nested, ...payload}..remove('course'),
      );
    }
    return CourseDetail.fromJson(payload);
  }

  @override
  Future<CertificateVerification> verifyCertificate(
    String publicId, {
    String? signature,
  }) async {
    final query = <String, dynamic>{};
    final sig = signature?.trim();
    if (sig != null && sig.isNotEmpty) query['sig'] = sig;

    final payload = await _api.getObject(
      '/api/v1/public/certificates/${Uri.encodeComponent(publicId.trim())}',
      auth: false,
      query: query.isEmpty ? null : query,
    );
    return CertificateVerification.fromJson(payload);
  }
}
