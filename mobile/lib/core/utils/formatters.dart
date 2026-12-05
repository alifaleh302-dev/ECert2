import 'package:intl/date_symbol_data_local.dart';
import 'package:intl/intl.dart';

/// Arabic-friendly formatting with deterministic numeric fallbacks so the UI
/// never depends on locale data being downloaded at runtime.
class Formatters {
  const Formatters._();

  static bool _dateInitialized = false;

  static Future<void> ensureInitialized() async {
    if (_dateInitialized) return;
    try {
      await initializeDateFormatting('ar');
    } catch (_) {
      // Numeric fallbacks below keep working without the locale data.
    }
    _dateInitialized = true;
  }

  static String date(DateTime? value) {
    if (value == null) return '—';
    if (_dateInitialized) {
      try {
        return DateFormat('d MMMM yyyy', 'ar').format(value);
      } catch (_) {}
    }
    return DateFormat('yyyy/MM/dd').format(value);
  }

  static String shortDate(DateTime? value) {
    if (value == null) return '—';
    return DateFormat('yyyy/MM/dd').format(value);
  }

  static String dateTime(DateTime? value) {
    if (value == null) return '—';
    final time = DateFormat('HH:mm').format(value);
    return '${shortDate(value)} • $time';
  }

  static String number(num? value) {
    if (value == null) return '—';
    return NumberFormat('#,##0.##').format(value);
  }

  static String money(num? value, {String currency = 'ر.ي'}) {
    if (value == null) return '—';
    return '${number(value)} $currency';
  }

  static String seats(int? value) {
    if (value == null) return 'المقاعد غير محددة';
    if (value <= 0) return 'لا توجد مقاعد متاحة';
    if (value == 1) return 'مقعد واحد متاح';
    if (value == 2) return 'مقعدان متاحان';
    return '$value مقاعد متاحة';
  }

  static String count(int? value, String singular, String plural) {
    if (value == null) return '—';
    if (value == 1) return '1 $singular';
    if (value == 2) return '2 $plural';
    return '${number(value)} $plural';
  }
}
