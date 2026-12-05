/// Accepts a bare public id or a full verification URL and returns
/// `(publicId, signature)`.
(String, String?) parseCertificateInput(String raw) {
  final value = raw.trim();
  if (value.isEmpty) return ('', null);

  final uri = Uri.tryParse(value);
  if (uri != null && (uri.scheme == 'http' || uri.scheme == 'https')) {
    final segments = uri.pathSegments.where((s) => s.isNotEmpty).toList();
    if (segments.isNotEmpty) {
      return (segments.last, uri.queryParameters['sig']);
    }
  }
  return (value, null);
}
