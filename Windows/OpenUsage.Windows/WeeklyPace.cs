namespace OpenUsage.Windows;

public sealed record PaceDay(DateTimeOffset Start, double? Used);

// Pace of the current weekly window, from the provider's own percentage and reset time (window = 168h).
public sealed record WeeklyPace(DateTimeOffset Start, double Used, double ElapsedHours, double Expected, double Delta, double Projection, double? RunOutHours, double PerDayLeft, IReadOnlyList<PaceDay> Days, IReadOnlyList<(double Day, double Percent)> Points)
{
    public const double WindowHours = 168;
    public bool IsWorkScheduleActive { get; init; }
    public bool IsPendingWorkdayRate { get; init; }
    public IReadOnlyList<(double Day, double Percent)> ExpectedCurve { get; init; } = [(0, 0), (7, 100)];
    public IReadOnlyList<(double Day, double Percent)> ProjectionCurve { get; init; } = [];
    public IReadOnlyList<(double StartDay, double EndDay)> InactiveBands { get; init; } = [];
    public bool RunsOut => RunOutHours is not null;
    public string Trend => Math.Abs(Delta) <= 5 ? "on pace" : Delta > 0 ? $"+{Delta:0}%" : $"{Delta:0}%";

    public string RunOutDay(DisplayPreferences? display = null)
        => RunOutHours is double hours ? Start.AddHours(hours).ToLocalTime().ToString("ddd", AppStrings.CultureFor(display)) : string.Empty;

    public string FormatVerdict(DisplayPreferences? display = null)
        => IsPendingWorkdayRate
            ? AppStrings.Get("Pace.PendingWorkHours", display)
            : RunsOut ? AppStrings.Format("Pace.RunsOut", display, RunOutDay(display)) : AppStrings.Get("Pace.LastsWeek", display);

    public static string? FormatWorkScheduleBadge(DisplayPreferences? display)
    {
        if (!HasValidWorkSchedule(display)) return null;
        var culture = AppStrings.CultureFor(display);
        var days = AppStrings.Get(display!.ExcludeWeekends ? "Pace.Schedule.Weekdays" : "Pace.Schedule.Daily", display);
        var startHour = $"{display.WorkStartHour.ToString("00", culture)}:00";
        var endHour = $"{display.WorkEndHour.ToString("00", culture)}:00";
        return AppStrings.Format("Pace.Schedule.Badge", display, days, startHour, endHour);
    }

    public static WeeklyPace? From(Metric weekly, IReadOnlyList<WeekSample> samples, DateTimeOffset now, DisplayPreferences? display = null)
        => From(weekly, samples, now, display, TimeZoneInfo.Local);

    internal static WeeklyPace? From(Metric weekly, IReadOnlyList<WeekSample> samples, DateTimeOffset now, DisplayPreferences? display, TimeZoneInfo timeZone)
    {
        if (weekly.ResetsAt is not DateTimeOffset reset || weekly.Percent is not double used) return null;
        var start = reset.AddHours(-WindowHours);
        var left = Math.Max(0, (reset - now).TotalHours);
        var elapsed = Math.Clamp(WindowHours - left, 0, WindowHours);
        double expected;
        double projection;
        double? runOut;
        double perDayLeft;
        var isWorkScheduleActive = false;
        var isPendingWorkdayRate = false;
        IReadOnlyList<(double Day, double Percent)> expectedCurve;
        IReadOnlyList<(double Day, double Percent)> projectionCurve;
        IReadOnlyList<(double StartDay, double EndDay)> inactiveBands;

        if (HasValidWorkSchedule(display))
        {
            var intervals = BuildActiveIntervals(start, reset, display!, timeZone);
            var totalActiveHours = SumHours(intervals);
            if (totalActiveHours > 0)
            {
                isWorkScheduleActive = true;
                var clampedNow = now < start ? start : now > reset ? reset : now;
                var elapsedActiveHours = SumOverlapHours(intervals, start, clampedNow);
                var remainingActiveHours = SumOverlapHours(intervals, clampedNow, reset);
                expected = elapsedActiveHours / totalActiveHours * 100;
                isPendingWorkdayRate = elapsedActiveHours < 1 && used > 0;
                var rate = elapsedActiveHours >= 1 ? used / elapsedActiveHours : 0;
                projection = elapsedActiveHours >= 1 ? rate * totalActiveHours : used;
                runOut = projection > 100 && rate > 0
                    ? MapActiveHoursToCalendarHours(start, intervals, 100 / rate)
                    : null;
                var hoursPerWorkDay = Math.Max(1, display!.WorkEndHour - display.WorkStartHour);
                var remainingActiveDays = Math.Max(remainingActiveHours / hoursPerWorkDay, 1d / hoursPerWorkDay);
                perDayLeft = Math.Max(0, 100 - used) / remainingActiveDays;
                expectedCurve = BuildExpectedCurve(start, intervals, totalActiveHours);
                inactiveBands = BuildInactiveBands(start, reset, intervals);
                projectionCurve = isPendingWorkdayRate
                    ? []
                    : BuildProjectionCurve(start, clampedNow, elapsed, used, rate, intervals);
            }
            else
            {
                (expected, projection, runOut, perDayLeft) = ComputeCalendarPace(used, elapsed, left);
                expectedCurve = [(0, 0), (7, 100)];
                inactiveBands = [];
                projectionCurve = BuildCalendarProjectionCurve(elapsed, used, projection, runOut);
            }
        }
        else
        {
            (expected, projection, runOut, perDayLeft) = ComputeCalendarPace(used, elapsed, left);
            expectedCurve = [(0, 0), (7, 100)];
            inactiveBands = [];
            projectionCurve = BuildCalendarProjectionCurve(elapsed, used, projection, runOut);
        }

        var week = samples.Where(s => s.At >= start && s.At <= now).OrderBy(s => s.At).ToArray();
        double? EndOfDay(int i) { var end = start.AddDays(i + 1); return week.LastOrDefault(s => s.At < end)?.Percent; }
        var days = new List<PaceDay>();
        for (var i = 0; i < 7; i++)
        {
            double? spent = null;
            if (start.AddDays(i) <= now && EndOfDay(i) is double end && (i == 0 ? 0 : EndOfDay(i - 1)) is double before) spent = Math.Max(0, end - before);
            days.Add(new PaceDay(start.AddDays(i), spent));
        }
        var points = new List<(double, double)> { (0, 0) };
        points.AddRange(week.Select(s => ((s.At - start).TotalDays, s.Percent)));
        points.Add((elapsed / 24, used));
        return new WeeklyPace(start, used, elapsed, expected, used - expected, projection, runOut, perDayLeft, days, points)
        {
            IsWorkScheduleActive = isWorkScheduleActive,
            IsPendingWorkdayRate = isPendingWorkdayRate,
            ExpectedCurve = expectedCurve,
            ProjectionCurve = projectionCurve,
            InactiveBands = inactiveBands
        };
    }

    private static IReadOnlyList<(double Day, double Percent)> BuildCalendarProjectionCurve(
        double elapsed,
        double used,
        double projection,
        double? runOut)
    {
        var endDay = runOut is double hours ? hours / 24 : 7;
        var endPercent = runOut is null ? Math.Clamp(projection, 0, 100) : 100;
        return [(elapsed / 24, Math.Clamp(used, 0, 100)), (endDay, endPercent)];
    }

    private static IReadOnlyList<(double Day, double Percent)> BuildExpectedCurve(
        DateTimeOffset start,
        IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> intervals,
        double totalActiveHours)
    {
        var curve = new List<(double Day, double Percent)>(intervals.Count * 2 + 2) { (0, 0) };
        double cumActive = 0;
        foreach (var (from, to) in intervals)
        {
            var startDay = Math.Clamp((from - start).TotalDays, 0, 7);
            var endDay = Math.Clamp((to - start).TotalDays, 0, 7);
            var startPct = cumActive / totalActiveHours * 100;
            if (startDay > curve[^1].Day + 1e-6)
                curve.Add((startDay, startPct));
            cumActive += (to - from).TotalHours;
            var endPct = Math.Clamp(cumActive / totalActiveHours * 100, 0, 100);
            curve.Add((endDay, endPct));
        }
        if (curve[^1].Day < 7 - 1e-6)
            curve.Add((7, 100));
        return curve;
    }

    private static IReadOnlyList<(double StartDay, double EndDay)> BuildInactiveBands(
        DateTimeOffset start,
        DateTimeOffset reset,
        IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> intervals)
    {
        var bands = new List<(double StartDay, double EndDay)>(intervals.Count + 1);
        var cursor = start;
        foreach (var (from, to) in intervals)
        {
            if (from > cursor)
                bands.Add((Math.Clamp((cursor - start).TotalDays, 0, 7), Math.Clamp((from - start).TotalDays, 0, 7)));
            if (to > cursor)
                cursor = to;
        }
        if (cursor < reset)
            bands.Add((Math.Clamp((cursor - start).TotalDays, 0, 7), 7));
        return bands;
    }

    private static IReadOnlyList<(double Day, double Percent)> BuildProjectionCurve(
        DateTimeOffset start,
        DateTimeOffset clampedNow,
        double elapsed,
        double used,
        double rate,
        IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> intervals)
    {
        var clampedUsed = Math.Clamp(used, 0, 100);
        var nowDay = Math.Clamp(elapsed / 24, 0, 7);
        var curve = new List<(double Day, double Percent)>(intervals.Count * 2 + 2) { (nowDay, clampedUsed) };
        if (clampedUsed >= 100 || nowDay >= 7 - 1e-6)
            return curve;

        var curPercent = clampedUsed;
        var hitCap = false;
        foreach (var (from, to) in intervals)
        {
            if (to <= clampedNow) continue;
            var segStart = from > clampedNow ? from : clampedNow;
            var segStartDay = Math.Clamp((segStart - start).TotalDays, 0, 7);
            var segEndDay = Math.Clamp((to - start).TotalDays, 0, 7);
            if (segStartDay > curve[^1].Day + 1e-6)
                curve.Add((segStartDay, Math.Clamp(curPercent, 0, 100)));

            var segHours = (to - segStart).TotalHours;
            var deltaPct = rate * segHours;
            if (rate > 0 && curPercent + deltaPct >= 100)
            {
                var hoursTo100 = (100 - curPercent) / rate;
                var hitDay = Math.Clamp((segStart.AddHours(hoursTo100) - start).TotalDays, 0, 7);
                curve.Add((hitDay, 100));
                hitCap = true;
                break;
            }
            curPercent += deltaPct;
            curve.Add((segEndDay, Math.Clamp(curPercent, 0, 100)));
        }

        if (!hitCap && curve[^1].Day < 7 - 1e-6)
            curve.Add((7, Math.Clamp(curPercent, 0, 100)));
        return curve;
    }

    private static bool HasValidWorkSchedule(DisplayPreferences? display)
        => display is { WorkScheduleEnabled: true }
            && display.WorkStartHour is >= 0 and <= 23
            && display.WorkEndHour is >= 1 and <= 24
            && display.WorkStartHour < display.WorkEndHour;

    private static (double Expected, double Projection, double? RunOut, double PerDayLeft) ComputeCalendarPace(double used, double elapsed, double left)
    {
        var expected = elapsed / WindowHours * 100;
        var rate = elapsed >= 1 ? used / elapsed : 0;
        var projection = elapsed >= 1 ? rate * WindowHours : used;
        double? runOut = projection > 100 && rate > 0 ? 100 / rate : null;
        var perDayLeft = Math.Max(0, 100 - used) / Math.Max(left / 24, 1d / 24);
        return (expected, projection, runOut, perDayLeft);
    }

    private static List<(DateTimeOffset From, DateTimeOffset To)> BuildActiveIntervals(
        DateTimeOffset start,
        DateTimeOffset reset,
        DisplayPreferences display,
        TimeZoneInfo timeZone)
    {
        var intervals = new List<(DateTimeOffset From, DateTimeOffset To)>(8);
        var firstLocalDate = TimeZoneInfo.ConvertTime(start, timeZone).Date;
        var lastLocalDate = TimeZoneInfo.ConvertTime(reset, timeZone).Date;

        for (var date = firstLocalDate; date <= lastLocalDate; date = date.AddDays(1))
        {
            if (display.ExcludeWeekends && date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
                continue;

            var localDayStart = DateTime.SpecifyKind(date.AddHours(display.WorkStartHour), DateTimeKind.Unspecified);
            var localDayEnd = display.WorkEndHour == 24
                ? DateTime.SpecifyKind(date.AddDays(1), DateTimeKind.Unspecified)
                : DateTime.SpecifyKind(date.AddHours(display.WorkEndHour), DateTimeKind.Unspecified);

            var intervalStart = LocalToOffset(localDayStart, timeZone);
            var intervalEnd = LocalToOffset(localDayEnd, timeZone);

            var clippedStart = intervalStart > start ? intervalStart : start;
            var clippedEnd = intervalEnd < reset ? intervalEnd : reset;
            if (clippedEnd > clippedStart)
                intervals.Add((clippedStart, clippedEnd));
        }

        return intervals;
    }

    private static DateTimeOffset LocalToOffset(DateTime localUnspecified, TimeZoneInfo timeZone)
    {
        var candidate = localUnspecified;
        while (timeZone.IsInvalidTime(candidate))
            candidate = candidate.AddMinutes(1);
        return new DateTimeOffset(candidate, timeZone.GetUtcOffset(candidate));
    }

    private static double SumHours(IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> intervals)
    {
        double total = 0;
        foreach (var (from, to) in intervals)
            total += (to - from).TotalHours;
        return total;
    }

    private static double SumOverlapHours(
        IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> intervals,
        DateTimeOffset rangeStart,
        DateTimeOffset rangeEnd)
    {
        if (rangeEnd <= rangeStart) return 0;
        double total = 0;
        foreach (var (from, to) in intervals)
        {
            var overlapStart = from > rangeStart ? from : rangeStart;
            var overlapEnd = to < rangeEnd ? to : rangeEnd;
            if (overlapEnd > overlapStart)
                total += (overlapEnd - overlapStart).TotalHours;
        }
        return total;
    }

    private static double? MapActiveHoursToCalendarHours(
        DateTimeOffset start,
        IReadOnlyList<(DateTimeOffset From, DateTimeOffset To)> intervals,
        double activeHours)
    {
        var remaining = activeHours;
        foreach (var (from, to) in intervals)
        {
            var duration = (to - from).TotalHours;
            if (remaining <= duration)
                return (from.AddHours(remaining) - start).TotalHours;
            remaining -= duration;
        }
        return null;
    }
}
