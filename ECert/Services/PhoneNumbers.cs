namespace ECert.Services;

/// <summary>
/// One normal form for every phone number the system stores or compares, so a student is matched
/// no matter how the number was typed. Numbers with an explicit country code keep it; anything else
/// is treated as a local number of the centre's country.
/// </summary>
public static class PhoneNumbers
{
    public const string DefaultCountryCode = "+967";

    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;

        var trimmed = raw.Trim();
        var digits = new string(trimmed.Where(char.IsDigit).ToArray());
        if (digits.Length == 0) return null;

        string international;
        if (trimmed.StartsWith('+')) international = digits;
        else if (digits.StartsWith("00", StringComparison.Ordinal)) international = digits[2..];
        else international = DefaultCountryCode.TrimStart('+') + digits.TrimStart('0');

        return international.Length is >= 7 and <= 15 ? "+" + international : null;
    }

    /// <summary>Comparison key; falls back to the trimmed input when it cannot be normalized.</summary>
    public static string Key(string? raw) =>
        Normalize(raw) ?? (raw ?? string.Empty).Trim();
}
