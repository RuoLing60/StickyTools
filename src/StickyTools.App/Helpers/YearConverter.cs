using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace StickyTools.App.Helpers;

/// <summary>
/// Converts dates between the Western year and the ROC (Minguo) year.
/// Only the year number is changed; the rest of the selected text is preserved.
/// </summary>
public static class YearConverter
{
    private const int RocOffset = 1911;

    private static readonly Regex AdYearRegex = new(
        @"(?<!\d)(?<year>19\d{2}|20\d{2})(?!\d)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RocMarkedRegex = new(
        @"民國\s*(?<year>\d{1,3})\s*(?<suffix>年)?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RocYearRegex = new(
        @"(?<!\d)(?<year>\d{2,3})(?=\s*年)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex RocDateRegex = new(
        @"(?<!\d)(?<year>\d{3})(?=\s*[/\-.]\s*\d{1,2})",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    // A selection that is only a number (for example "114") is an explicit request
    // to convert that number, so treat 1–3 digits as a ROC year.
    private static readonly Regex BareRocYearRegex = new(
        @"^\s*(?<year>\d{1,3})\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string Convert(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return input;

        var hasRocMarker = input.Contains("民國", StringComparison.Ordinal);
        var hasAdYear = AdYearRegex.IsMatch(input);
        var hasRocYear = RocYearRegex.IsMatch(input) || RocDateRegex.IsMatch(input);

        if (!hasAdYear)
        {
            var bare = BareRocYearRegex.Match(input);
            if (bare.Success &&
                int.TryParse(bare.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var bareRoc) &&
                bareRoc is >= 1 and <= 199)
            {
                var group = bare.Groups["year"];
                var converted = (bareRoc + RocOffset).ToString(CultureInfo.InvariantCulture);
                return input[..group.Index] + converted + input[(group.Index + group.Length)..];
            }
        }

        if (hasRocMarker || (!hasAdYear && hasRocYear))
            return ConvertRocToAd(input);

        if (hasAdYear)
            return ConvertAdToRoc(input);

        return input;
    }

    private static string ConvertAdToRoc(string input)
    {
        return AdYearRegex.Replace(input, match =>
        {
            if (!int.TryParse(match.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var year))
                return match.Value;
            var roc = year - RocOffset;
            return roc is >= 1 and <= 200 ? roc.ToString(CultureInfo.InvariantCulture) : match.Value;
        });
    }

    private static string ConvertRocToAd(string input)
    {
        var result = RocMarkedRegex.Replace(input, match =>
        {
            if (!int.TryParse(match.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var roc))
                return match.Value;
            if (roc is < 1 or > 200) return match.Value;
            var suffix = match.Groups["suffix"].Success ? "年" : string.Empty;
            return (roc + RocOffset).ToString(CultureInfo.InvariantCulture) + suffix;
        });

        result = RocYearRegex.Replace(result, match =>
        {
            if (!int.TryParse(match.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var roc))
                return match.Value;
            return roc is >= 1 and <= 200
                ? (roc + RocOffset).ToString(CultureInfo.InvariantCulture)
                : match.Value;
        });

        result = RocDateRegex.Replace(result, match =>
        {
            if (!int.TryParse(match.Groups["year"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var roc))
                return match.Value;
            return roc is >= 1 and <= 200
                ? (roc + RocOffset).ToString(CultureInfo.InvariantCulture)
                : match.Value;
        });

        return result;
    }

    public static string RocYear(int westernYear) => (westernYear - RocOffset).ToString(CultureInfo.InvariantCulture);

    public static string WesternYear(int rocYear) => (rocYear + RocOffset).ToString(CultureInfo.InvariantCulture);
}
