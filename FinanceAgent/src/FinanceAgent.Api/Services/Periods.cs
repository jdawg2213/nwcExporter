using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceAgent.Api.Services;

public sealed record Period(DateOnly Start, DateOnly End, string Label)
{
    public int Days => End.DayNumber - Start.DayNumber + 1;
    public bool Contains(DateOnly d) => d >= Start && d <= End;
    /// <summary>True when the month starting on <paramref name="monthStart"/> falls inside the period.</summary>
    public bool ContainsMonth(DateOnly monthStart) => monthStart >= new DateOnly(Start.Year, Start.Month, 1) && monthStart <= End;
}

public class PeriodException : Exception
{
    public PeriodException(string message) : base(message) { }
}

/// <summary>
/// Turns the period words people (and the agent) use into dates. Accepted forms:
///   ytd, qtd, last-month, last-quarter, last-year, last-12-months (or ttm), all
///   2025, 2025-Q3, 2025-07, 2025-01-01..2025-06-30
/// Everything is relative to the company's as-of date and clipped to the data on file.
/// </summary>
public static partial class Periods
{
    public const string Help = "Use ytd, qtd, last-month, last-quarter, last-year, last-12-months (or last-N-months), all, a year (2025), a quarter (2025-Q3), a month (2025-07) or a range (2025-01-01..2025-06-30).";

    public static Period Parse(string? text, DateOnly asOf, DateOnly dataStart, string fallback = "ytd")
    {
        var t = string.IsNullOrWhiteSpace(text) ? fallback : text.Trim().ToLowerInvariant().Replace(' ', '-');
        Period p = t switch
        {
            "ytd" or "year-to-date" => new(new DateOnly(asOf.Year, 1, 1), asOf, $"{asOf.Year} year to date"),
            "qtd" or "quarter-to-date" => new(QuarterStart(asOf), asOf, $"Q{Quarter(asOf)} {asOf.Year} to date"),
            "last-month" or "this-month" or "latest-month" => MonthPeriod(asOf.Year, asOf.Month),
            "last-quarter" => LastFullQuarter(asOf),
            "last-year" or "prior-year" => YearPeriod(asOf.Year - 1),
            "last-12-months" or "ttm" or "trailing-12-months" => new(FirstOfMonth(asOf).AddMonths(-11), asOf, "Last 12 months"),
            "all" or "all-time" => new(dataStart, asOf, "All data on file"),
            _ when LastMonthsRegex().Match(t) is { Success: true } lm =>
                new(FirstOfMonth(asOf).AddMonths(-int.Parse(lm.Groups[1].Value) + 1), asOf, $"Last {lm.Groups[1].Value} months"),
            _ => ParseExplicit(t),
        };

        var start = p.Start < dataStart ? dataStart : p.Start;
        var end = p.End > asOf ? asOf : p.End;
        if (start > end)
            throw new PeriodException($"'{text}' is outside the data on file ({dataStart:yyyy-MM-dd} to {asOf:yyyy-MM-dd}).");
        return p with { Start = start, End = end };
    }

    public static Period? Compare(Period current, string? compareTo, DateOnly dataStart)
    {
        var c = (compareTo ?? "prior-year").Trim().ToLowerInvariant();
        Period? prior = c switch
        {
            "none" or "" => null,
            "prior-period" or "previous-period" => PriorPeriod(current),
            "prior-year" or "same-period-last-year" or "yoy" => new(current.Start.AddYears(-1), current.End.AddYears(-1), "Same period last year"),
            _ => throw new PeriodException("compareTo must be prior-year, prior-period or none."),
        };
        if (prior is null || prior.End < dataStart) return null;
        return prior.Start < dataStart ? prior with { Start = dataStart, Label = prior.Label + " (partial: data starts " + dataStart.ToString("yyyy-MM-dd") + ")" } : prior;
    }

    private static Period PriorPeriod(Period p)
    {
        // Whole months shift by months, so "Q3" compares with "Q2" rather than an odd day count.
        var wholeMonths = p.Start.Day == 1 && p.End == FirstOfMonth(p.End).AddMonths(1).AddDays(-1);
        if (wholeMonths)
        {
            var months = (p.End.Year - p.Start.Year) * 12 + p.End.Month - p.Start.Month + 1;
            var start = p.Start.AddMonths(-months);
            return new(start, p.Start.AddDays(-1), "Prior period");
        }
        return new(p.Start.AddDays(-p.Days), p.Start.AddDays(-1), "Prior period");
    }

    private static Period ParseExplicit(string t)
    {
        var range = RangeRegex().Match(t);
        if (range.Success)
            return new(DateOnly.ParseExact(range.Groups[1].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                       DateOnly.ParseExact(range.Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                       $"{range.Groups[1].Value} to {range.Groups[2].Value}");
        var q = QuarterRegex().Match(t);
        if (q.Success)
        {
            var year = int.Parse(q.Groups[1].Value);
            var quarter = int.Parse(q.Groups[2].Value);
            var start = new DateOnly(year, (quarter - 1) * 3 + 1, 1);
            return new(start, start.AddMonths(3).AddDays(-1), $"Q{quarter} {year}");
        }
        var m = MonthRegex().Match(t);
        if (m.Success) return MonthPeriod(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value));
        var y = YearRegex().Match(t);
        if (y.Success) return YearPeriod(int.Parse(y.Groups[1].Value));
        throw new PeriodException($"I don't understand the period '{t}'. {Help}");
    }

    public static DateOnly FirstOfMonth(DateOnly d) => new(d.Year, d.Month, 1);
    private static int Quarter(DateOnly d) => (d.Month - 1) / 3 + 1;
    private static DateOnly QuarterStart(DateOnly d) => new(d.Year, (Quarter(d) - 1) * 3 + 1, 1);
    private static Period YearPeriod(int year) => new(new DateOnly(year, 1, 1), new DateOnly(year, 12, 31), year.ToString());

    private static Period MonthPeriod(int year, int month)
    {
        if (month is < 1 or > 12) throw new PeriodException($"Month {month} doesn't exist.");
        var start = new DateOnly(year, month, 1);
        return new(start, start.AddMonths(1).AddDays(-1), start.ToString("MMMM yyyy", CultureInfo.InvariantCulture));
    }

    private static Period LastFullQuarter(DateOnly asOf)
    {
        var qs = QuarterStart(asOf);
        var qe = qs.AddMonths(3).AddDays(-1);
        if (qe > asOf) qs = qs.AddMonths(-3);
        return new(qs, qs.AddMonths(3).AddDays(-1), $"Q{Quarter(qs)} {qs.Year}");
    }

    [GeneratedRegex(@"^last-(\d{1,2})-months$")] private static partial Regex LastMonthsRegex();
    [GeneratedRegex(@"^(\d{4}-\d{2}-\d{2})(?:\.\.|-to-|_to_)(\d{4}-\d{2}-\d{2})$")] private static partial Regex RangeRegex();
    [GeneratedRegex(@"^(\d{4})-?q([1-4])$")] private static partial Regex QuarterRegex();
    [GeneratedRegex(@"^(\d{4})-(\d{1,2})$")] private static partial Regex MonthRegex();
    [GeneratedRegex(@"^(?:fy)?(\d{4})$")] private static partial Regex YearRegex();
}
