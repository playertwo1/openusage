using System.Text.Json.Nodes;

namespace OpenUsage.Windows;

public static class CursorUnifiedChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("CursorUnified: " + message);
    }

    private static JsonNode J(string json) => JsonNode.Parse(json)!;

    private const string WeeklyUsage = """
        {"autoBucketModels":["fake-model"],"billingCycleEnd":"1795333076119","billingCycleStart":"1794728276119",
         "displayMessage":"fake","displayThreshold":200,"enabled":true,
         "planUsage":{"autoPercentUsed":0.1083130246412131,"bonusTooltip":"fake","totalPercentUsed":0.1083130246412131},
         "spendLimitUsage":{"limitType":"user"}}
        """;
    private const string MergedPlan = """{"isMerged":true,"planInfo":{"planName":"Ultra"}}""";
    private const string ComplatBalance = """{"cursorCreditInFlightCents":"0","usdRemainingCents":"581149"}""";
    private const string Sand = """{"hasNonZeroIncludedLimit":true,"isUnified":true,"nextResetTimestampUtc":"2026-11-22T07:37:56.119Z","usagePercent":0.1083130246412131}""";
    private const string Summary = """{"billingCycleEnd":"2026-12-01T00:00:00.000Z","membershipType":"unified_ultra","individualUsage":{"onDemand":{"enabled":false,"limit":null,"remaining":null,"used":0}}}""";

    private static string Status(string monthly, string availability = "available") => $$$"""
        {"availability":"{{{availability}}}","monthlyUsage":{{{{monthly}}},"creditsUsedCents":0,
         "periodStart":"2026-11-01T00:00:00.000Z","resetsAt":"2026-12-01T00:00:00.000Z"},
         "weeklyIncludedUsage":{"budgetCents":55395,"usedCents":69}}
        """;

    private static UsageSnapshot Unified(string? status, string? complat = ComplatBalance, string plan = MergedPlan) =>
        UsageMappers.Cursor(J(WeeklyUsage), J(plan), complatCredits: complat is null ? null : J(complat), usageStatus: status is null ? null : J(status),
            credits: J("{}"), stripe: J("""{"customerBalance":0}"""), summary: J(Summary), grokBot: J(Sand));

    private static Metric? Row(UsageSnapshot s, string label) => s.Metrics.FirstOrDefault(m => m.Label == label);

    public static void Run()
    {
        // Unified, no cap: one weekly pool, credits balance, extra usage at $0 with no limit.
        var uncapped = Unified(Status("\"additionalUsageOff\":false,\"limitCents\":null,\"usedCents\":0"));
        Check(uncapped.Plan == "Ultra", "plan title");
        Check(uncapped.Metrics.Select(m => m.Label).SequenceEqual(["Total Usage", "Extra Usage", "Credits"]), "unified rows: " + string.Join(",", uncapped.Metrics.Select(m => m.Label)));
        Check(Math.Abs(Row(uncapped, "Total Usage")!.Value - 0.1083) < 0.0001, "total usage percent preserved");
        Check(Row(uncapped, "Total Usage")!.ResetsAt?.ToUnixTimeSeconds() == 1_795_333_076, "total usage resetsAt");
        Check(Math.Abs(Row(uncapped, "Credits")!.Value - 5811.49) < 0.001 && Row(uncapped, "Credits")!.Unit == "usd", "credits from usdRemainingCents");
        Check(Row(uncapped, "Extra Usage") is { Value: 0, Limit: null, Unit: "usd" }, "no limit: spent shown at $0 without bar");
        Check(Row(uncapped, "Cursor Models") is null && Row(uncapped, "Other Models") is null && Row(uncapped, "Grok Bot") is null, "no per-model/Grok rows");

        // isMerged argument (from GetPlanInfo flag) behaves like planInfo.isMerged.
        var byFlag = UsageMappers.Cursor(J(WeeklyUsage), J("""{"planInfo":{"planName":"Ultra"}}"""), isMerged: true, complatCredits: J(ComplatBalance));
        Check(Row(byFlag, "Credits") is not null && Row(byFlag, "Cursor Models") is null, "isMerged flag");

        // Monthly limit.
        var capped = Unified(Status("\"additionalUsageOff\":false,\"limitCents\":10000,\"usedCents\":2500"));
        var extra = Row(capped, "Extra Usage")!;
        Check(extra.Value == 25 && extra.Limit == 100 && extra.Unit == "usd", "limit: used/limit in dollars");
        Check(extra.ResetsAt == DateTimeOffset.Parse("2026-12-01T00:00:00Z"), "limit: resetsAt from monthlyUsage");

        // Off: additionalUsageOff=true or limitCents=0; Credits stays.
        foreach (var monthly in new[] { "\"additionalUsageOff\":true,\"limitCents\":null,\"usedCents\":0", "\"limitCents\":0,\"usedCents\":0" })
        {
            var off = Unified(Status(monthly));
            Check(Row(off, "Extra Usage") is null, "hidden when off: " + monthly);
            Check(Row(off, "Credits") is not null && Row(off, "Total Usage") is not null, "credits/total kept: " + monthly);
        }

        // availability != available hides additional usage.
        Check(Row(Unified(Status("\"additionalUsageOff\":false,\"limitCents\":10000,\"usedCents\":2500", "unavailable")), "Extra Usage") is null, "availability != available");
        Check(Row(Unified(null), "Extra Usage") is null && Row(Unified(null), "Credits") is not null, "usage-status unreadable");

        // Zero balance omitted by Connect JSON => $0 credits; unreadable balance => no row.
        Check(Row(Unified(Status("\"additionalUsageOff\":false,\"limitCents\":null,\"usedCents\":0"), "{}"), "Credits")?.Value == 0, "empty balance shows $0");
        Check(Row(Unified(Status("\"additionalUsageOff\":false,\"limitCents\":null,\"usedCents\":0"), null), "Credits") is null, "no balance row when unreadable");

        // Not unified: previous behaviour kept.
        foreach (var plan in new[] { """{"planInfo":{"planName":"Ultra"}}""", """{"isMerged":false,"planInfo":{"planName":"Ultra"}}""" })
        {
            var legacy = Unified(Status("\"additionalUsageOff\":false,\"limitCents\":10000,\"usedCents\":2500"), ComplatBalance, plan);
            Check(Row(legacy, "Cursor Models") is not null && Row(legacy, "Other Models") is null, "non-unified keeps Cursor Models");
            Check(Row(legacy, "Grok Bot") is not null, "non-unified keeps Grok Bot");
            Check(Row(legacy, "Credits") is null && Row(legacy, "Extra Usage") is null, "non-unified ignores unified payloads");
        }
        var legacyCredits = UsageMappers.Cursor(J(WeeklyUsage), J("""{"planInfo":{"planName":"Ultra"}}"""), credits: J("""{"hasCreditGrants":true,"totalCents":1000,"usedCents":250}"""));
        Check(Row(legacyCredits, "Credits")?.Value == 7.5, "non-unified credits from grants");
    }
}
