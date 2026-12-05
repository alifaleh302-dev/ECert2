import '../utils/json_utils.dart';

/// A page of results, tolerant of the exact field names the server chooses.
class Paged<T> {
  const Paged({
    required this.items,
    this.page = 1,
    this.pageSize = 20,
    this.total,
    this.hasMore = false,
  });

  final List<T> items;
  final int page;
  final int pageSize;
  final int? total;
  final bool hasMore;

  factory Paged.fromPayload(
    Object? payload,
    T Function(Map<String, dynamic> json) parse,
  ) {
    if (payload is List) {
      final items = payload
          .whereType<Map>()
          .map((item) => parse(asMap(item)))
          .toList(growable: false);
      return Paged<T>(items: items, total: items.length);
    }

    final map = asMap(payload);
    final rawItems =
        map['items'] ?? map['results'] ?? map['courses'] ?? map['posts'];
    final items = asList(rawItems)
        .whereType<Map>()
        .map((item) => parse(asMap(item)))
        .toList(growable: false);

    final page = asInt(map['page'] ?? map['currentPage'], 1);
    final pageSize = asInt(map['pageSize'] ?? map['perPage'], 20);
    final total = asIntOrNull(
      map['total'] ?? map['totalCount'] ?? map['totalItems'],
    );
    final explicitHasMore =
        map['hasMore'] ?? map['hasNextPage'] ?? map['hasNext'];
    final hasMore = explicitHasMore is bool
        ? explicitHasMore
        : total != null
        ? page * pageSize < total
        : items.length >= pageSize;

    return Paged<T>(
      items: items,
      page: page,
      pageSize: pageSize,
      total: total,
      hasMore: hasMore,
    );
  }
}
