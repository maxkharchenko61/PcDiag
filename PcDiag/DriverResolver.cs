namespace PcDiag;

/// <summary>
/// WMI возвращает "сырые" версии драйверов.
/// Здесь приводим их к человекочитаемому виду, как на сайте производителя.
/// </summary>
public static class DriverResolver
{
    /// <summary>
    /// NVIDIA публикует драйверы как "551.61", а WMI отдаёт "31.0.15.5161".
    /// Правило: берём последние 5 цифр и вставляем точку → "551.61".
    /// Для остальных вендоров возвращаем строку как есть.
    /// </summary>
    public static string Normalize(string raw, string vendor)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "н/д";

        raw = raw.Trim();

        if (vendor.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
        {
            var digits = new string(raw.Where(char.IsDigit).ToArray());
            if (digits.Length >= 5)
            {
                var tail = digits[^5..];              // "55161"
                return $"{tail[..3]}.{tail[3..]}";     // "551.61"
            }
        }

        return raw;
    }

    /// <summary>Форматирует дату драйвера из WMI-формата (yyyyMMdd...) в "дд.мм.гггг".</summary>
    public static string PrettyDate(string? wmiDate)
    {
        if (string.IsNullOrWhiteSpace(wmiDate) || wmiDate.Length < 8) return "—";
        var s = wmiDate[..8];
        if (DateTime.TryParseExact(s, "yyyyMMdd", null,
                System.Globalization.DateTimeStyles.None, out var d))
            return d.ToString("dd.MM.yyyy");
        return "—";
    }
}
