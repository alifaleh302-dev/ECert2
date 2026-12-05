import 'package:ecert_mobile/core/utils/certificate_input.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  group('parseCertificateInput', () {
    test('accepts a bare public id', () {
      expect(parseCertificateInput('  EC-2026-0001 '), ('EC-2026-0001', null));
    });

    test('extracts the id and signature from a verification URL', () {
      expect(
        parseCertificateInput(
          'https://ecert.example/Certificates/Verify/EC-2026-0001?sig=abc123',
        ),
        ('EC-2026-0001', 'abc123'),
      );
    });

    test('ignores a trailing slash', () {
      expect(
        parseCertificateInput(
          'https://ecert.example/Certificates/Verify/EC-2026-0001/',
        ),
        ('EC-2026-0001', null),
      );
    });

    test('returns empty input unchanged', () {
      expect(parseCertificateInput('   '), ('', null));
    });
  });
}
