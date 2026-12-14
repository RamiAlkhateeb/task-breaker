using System.Globalization;
using System.Text.RegularExpressions;

namespace IdeaSplit.Shared.Text;

/// <summary>A typed task with the day it mentions taken out: "Dentist tomorrow" → "Dentist" on tomorrow's date.</summary>
public sealed record QuickEntry(string Title, DateTime? Date);

/// <summary>
/// Finds a day in a short English or Arabic task ("tomorrow", "on Thursday", "in 3 days", "غدًا", "يوم الخميس",
/// "بعد 3 أيام") and returns the title without it. Only past-free days are understood: today and later.
/// </summary>
public static partial class QuickDate
{
    private static readonly (string[] Names, DayOfWeek Day)[] Weekdays =
    [
        (["sunday", "الأحد", "الاحد"], DayOfWeek.Sunday),
        (["monday", "الاثنين", "الإثنين", "الأثنين", "الاتنين"], DayOfWeek.Monday),
        (["tuesday", "الثلاثاء", "التلات", "الثلاثا"], DayOfWeek.Tuesday),
        (["wednesday", "الأربعاء", "الاربعاء", "الأربعا", "الاربعا"], DayOfWeek.Wednesday),
        (["thursday", "الخميس"], DayOfWeek.Thursday),
        (["friday", "الجمعة", "الجمعه"], DayOfWeek.Friday),
        (["saturday", "السبت"], DayOfWeek.Saturday)
    ];

    // Longest phrases first, so "day after tomorrow" wins over "tomorrow".
    private static readonly (string Phrase, int Days)[] Relative =
    [
        ("day after tomorrow", 2), ("بعد بكرة", 2), ("بعد بكره", 2), ("بعد غد", 2), ("بعد الغد", 2),
        ("tomorrow", 1), ("tmrw", 1), ("غدًا", 1), ("غداً", 1), ("غدا", 1), ("بكرة", 1), ("بكره", 1),
        ("today", 0), ("tonight", 0), ("this evening", 0), ("اليوم", 0), ("الليلة", 0), ("الليله", 0), ("هالمسا", 0)
    ];

    /// <summary>Words that only introduce the day ("on", "for", "يوم", "في") and are removed with it.</summary>
    private const string Lead = @"(?<lead>(?:(?:on|for|this|next|by|due|في|يوم|ليوم)\s+)*)";
    /// <summary>Words that follow an Arabic weekday ("الخميس الجاي").</summary>
    private const string Trail = @"(?:\s+(?:الجاي|القادم|الجاية|القادمة|الجايه))?";

    public static QuickEntry Parse(string text, DateTime today)
    {
        var original = text.Trim();
        today = today.Date;

        foreach (var (phrase, days) in Relative)
            if (TryRemove(original, Regex.Escape(phrase), out var title))
                return new QuickEntry(title, today.AddDays(days));

        foreach (var (names, day) in Weekdays)
        {
            var pattern = $"(?:{string.Join('|', names.Select(Regex.Escape))})";
            if (TryRemove(original, pattern + Trail, out var title, out var lead, out var matched))
            {
                var trailNext = NextWord().IsMatch(matched);
                var offset = ((int)day - (int)today.DayOfWeek + 7) % 7;
                // A plain "Friday" on a Friday means today; "next Friday" then means the one a week later.
                if (offset == 0 && (lead.Contains("next", StringComparison.OrdinalIgnoreCase) || trailNext)) offset = 7;
                return new QuickEntry(title, today.AddDays(offset));
            }
        }

        var inDays = InDays().Match(original);
        if (inDays.Success && int.TryParse(ToWesternDigits(inDays.Groups["n"].Value), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is > 0 and <= 365)
        {
            var title = Clean(original.Remove(inDays.Index, inDays.Length));
            if (title.Length > 0) return new QuickEntry(title, today.AddDays(n));
        }

        var week = InAWeek().Match(original);
        if (week.Success)
        {
            var title = Clean(original.Remove(week.Index, week.Length));
            if (title.Length > 0) return new QuickEntry(title, today.AddDays(7));
        }

        return new QuickEntry(original, null);
    }

    private static bool TryRemove(string text, string pattern, out string title) => TryRemove(text, pattern, out title, out _, out _);

    private static bool TryRemove(string text, string pattern, out string title, out string lead, out string matched)
    {
        // Whole words only, so "Todayish" or "السبتين" are left alone (\w covers Arabic letters too).
        var match = Regex.Match(text, $@"(?<!\w){Lead}(?<day>{pattern})(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        title = "";
        lead = "";
        matched = "";
        if (!match.Success) return false;
        lead = match.Groups["lead"].Value;
        matched = match.Groups["day"].Value;
        title = Clean(text.Remove(match.Index, match.Length));
        // A task that is only a day ("Tomorrow") keeps its text: there would be nothing left to do.
        return title.Length > 0;
    }

    private static string Clean(string text) =>
        Spaces().Replace(text, " ").Trim().Trim(',', '،', '-', '–', ':', '.').Trim();

    private static string ToWesternDigits(string value) =>
        new(value.Select(c => c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c).ToArray());

    [GeneratedRegex(@"(?<![\w])(?:in\s+(?<n>\d{1,3})\s+days?|بعد\s+(?<n>[\d٠-٩]{1,3})\s+(?:أيام|ايام|يوم|يومًا|يوما))(?![\w])", RegexOptions.IgnoreCase)]
    private static partial Regex InDays();

    [GeneratedRegex(@"(?<![\w])(?:in\s+a\s+week|next\s+week|بعد\s+أسبوع|بعد\s+اسبوع|الأسبوع\s+الجاي|الاسبوع\s+الجاي|الأسبوع\s+القادم|الاسبوع\s+القادم)(?![\w])", RegexOptions.IgnoreCase)]
    private static partial Regex InAWeek();

    [GeneratedRegex(@"(?:الجاي|القادم|الجاية|القادمة|الجايه)$")]
    private static partial Regex NextWord();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
