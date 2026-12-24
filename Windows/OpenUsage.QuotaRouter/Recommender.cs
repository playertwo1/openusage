namespace OpenUsage.QuotaRouter;

/// <summary>An instance as T3's orchestrator_capabilities lists it.</summary>
public sealed record CatalogInstance(string ProviderInstanceId, string DriverKind, IReadOnlyList<string> Models, bool CanRunChildTask = true);

public sealed record SuggestRequest(
    string Provider,
    string Model,
    string Profile,
    string? QuotaGroup = null,
    string Environment = "local",
    IReadOnlyList<CatalogInstance>? Catalog = null);

public sealed record Candidate(
    string Alias,
    string ProviderInstanceId,
    double Remaining5h,
    double RemainingWeekly,
    double Score,
    DateTimeOffset ObservedAt,
    DateTimeOffset? WeeklyResetsAt = null,
    bool Drain = false)
{
    public double? HoursToWeeklyReset(DateTimeOffset now) =>
        WeeklyResetsAt is DateTimeOffset r ? Math.Round(Math.Max(0, (r - now).TotalHours), 1) : null;
}

public sealed record Rejection(string Alias, string ProviderInstanceId, string Reason);

public sealed record SuggestResult(
    Candidate? Recommendation,
    string? Model,
    string? QuotaGroup,
    string? Metric5h,
    string? MetricWeekly,
    string Reason,
    IReadOnlyList<Candidate> Alternatives,
    IReadOnlyList<Rejection> Rejected,
    bool CatalogVerified,
    string? NoRecommendationCode);

/// <summary>
/// Pure selection rule: aptitude first (same provider, mapped instance, model enabled), then quota.
/// Percentages say how much of each window is left; they do not estimate what a task will cost.
/// </summary>
public static class Recommender
{
    public const string CostNote = "Porcentagem restante não estima o custo da tarefa; é só a margem de cada janela.";

    private static readonly TimeSpan FutureSkew = TimeSpan.FromMinutes(2);

    public static string DriverKindFor(string provider) => provider switch
    {
        "claude" => "claudeAgent",
        "antigravity" => "antigravity",
        "codex" => "codex",
        "grok" => "grok-cli",
        _ => "?"
    };

    /// <summary>Grok is not a T3 instance: it runs through the grok-cli MCP (grok_ask), so the T3 catalog does not apply.</summary>
    public static bool OutsideT3(string provider) => provider == "grok";

    /// <summary>Resolves which pair of windows governs a provider/model (Grok has only a weekly window). Never substitutes one group for another.</summary>
    public static (string Group, string? Metric5h, string MetricWeekly)? ResolveGroup(string provider, string model, string? requested, out string? error)
    {
        error = null;
        var m = model.Trim().ToLowerInvariant();
        (string, string?, string)? natural = provider switch
        {
            "claude" when m.StartsWith("claude-") => ("claude", "session", "weekly"),
            "antigravity" when m.StartsWith("gemini-pro-orchestrator") => null, // Argon/orchestrator windows are not validated.
            "antigravity" when m.StartsWith("gemini-") => ("gemini", "gemini-5h", "gemini-weekly"),
            "antigravity" when m.StartsWith("claude-") || m.StartsWith("gpt-") => ("3p", "3p-5h", "3p-weekly"),
            "codex" when m.StartsWith("gpt-") => ("codex", "session", "weekly"),
            "grok" when m.StartsWith("grok-") => ("grok", null, "weekly"),
            _ => null
        };
        if (natural is null)
        {
            error = $"Sem janela de cota validada para o modelo '{model}' em '{provider}'.";
            return null;
        }
        if (requested is not null && !string.Equals(requested, natural.Value.Item1, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Grupo de cota '{requested}' não corresponde ao modelo '{model}' (esperado '{natural.Value.Item1}'). Uma cota não substitui outra.";
            return null;
        }
        return natural;
    }

    public static SuggestResult Suggest(SuggestRequest req, RouterConfig config, Snapshot snapshot, DateTimeOffset now)
    {
        var provider = req.Provider.Trim().ToLowerInvariant();
        var profile = req.Profile.Trim().ToLowerInvariant();
        SuggestResult None(string code, string reason, IReadOnlyList<Rejection>? rejected = null, (string, string?, string)? g = null) =>
            new(null, null, g?.Item1, g?.Item2, g?.Item3, reason, [], rejected ?? [], req.Catalog is not null, code);

        if (!RouterConfig.SupportedProviders.Contains(provider))
            return None("provider_unsupported", $"Provedor '{req.Provider}' fora do MVP (claude, antigravity, codex, grok).");
        if (profile is not ("short" or "long"))
            return None("profile_invalid", "Perfil deve ser 'short' ou 'long'.");

        var mapErrors = config.Validate();
        if (mapErrors.Count > 0)
            return None("map_invalid", "Mapa inválido; corrija antes de usar: " + string.Join(" ", mapErrors));

        var group = ResolveGroup(provider, req.Model, req.QuotaGroup, out var groupError);
        if (group is null) return None("quota_group_unknown", groupError!);
        var (_, metric5h, metricWeekly) = group.Value;

        var entries = config.Accounts.Where(e => e.Provider == provider && e.Environment == req.Environment).ToList();
        if (entries.Count == 0)
            return None("no_mapping", $"Nenhuma conta '{provider}' mapeada no ambiente '{req.Environment}'. Escolha a instância manualmente.", g: group);

        var byAccount = FirstByKey(snapshot.Accounts, a => a.AccountId);
        var catalog = req.Catalog is null ? null : FirstByKey(req.Catalog, c => c.ProviderInstanceId);
        var maxAge = TimeSpan.FromMinutes(config.MaxAgeMinutes);
        var reserve = config.ReservePercent;
        var horizon = TimeSpan.FromHours(config.DrainHorizonHours);
        var release = TimeSpan.FromHours(config.ReserveReleaseHours);
        var rejected = new List<Rejection>();
        var eligible = new List<Candidate>();

        foreach (var e in entries)
        {
            void Reject(string why) => rejected.Add(new Rejection(e.Alias, e.ProviderInstanceId, why));

            if (catalog is not null && !OutsideT3(provider))
            {
                if (!catalog.TryGetValue(e.ProviderInstanceId, out var inst)) { Reject("instância não existe no catálogo do T3"); continue; }
                if (inst.DriverKind != DriverKindFor(provider)) { Reject($"instância é '{inst.DriverKind}', não '{DriverKindFor(provider)}' (provedor divergente)"); continue; }
                if (!inst.CanRunChildTask) { Reject("instância desabilitada ou sem permissão de tarefa filha"); continue; }
                if (!inst.Models.Contains(req.Model, StringComparer.Ordinal)) { Reject($"modelo '{req.Model}' não habilitado nesta instância"); continue; }
            }

            if (!byAccount.TryGetValue(e.AccountId, out var account)) { Reject("conta não compartilhada pela ponte (ou ID opaco mudou)"); continue; }
            if (account.Provider != provider) { Reject($"ponte diz que a conta é '{account.Provider}', mapa diz '{provider}' (mapeamento invertido)"); continue; }

            string? why5 = null;
            var w5 = metric5h is null ? null : Window(account, metric5h, now, maxAge, out why5);
            if (metric5h is not null && w5 is null) { Reject(why5!); continue; }
            var ww = Window(account, metricWeekly, now, maxAge, out var whyW);
            if (ww is null) { Reject(whyW!); continue; }
            // No 5h window (Grok): it never limits, so it counts as fully free.
            w5 ??= (100.0, ww.Value.ObservedAt, null);

            var (r5, o5, _) = w5.Value;
            var (rw, ow, resetW) = ww.Value;
            // In the last hours before renewal the weekly reserve guards nothing: what is left is lost anyway.
            var releasing = release > TimeSpan.Zero && resetW is DateTimeOffset rel && rel > now && rel - now <= release && rw > 0;
            if (r5 < reserve || (rw < reserve && !releasing))
            {
                Reject($"abaixo da reserva de {reserve:0.#}% (5h {r5:0.#}%, semanal {rw:0.#}%)" +
                       (resetW is DateTimeOffset rr && rr > now ? $"; semanal renova em {Hours(rr - now)}" : ""));
                continue;
            }
            var score = profile == "short" ? 2 * r5 + rw : r5 + 2 * rw;
            // Use it or lose it: weekly balance that renews soon is spent first, while the 5h window can carry the task.
            var drain = horizon > TimeSpan.Zero && resetW is DateTimeOffset rw0 && rw0 > now && rw0 - now <= horizon
                        && (profile == "short" || r5 >= config.DrainMin5hPercent);
            eligible.Add(new Candidate(e.Alias, e.ProviderInstanceId, r5, rw, score, o5 < ow ? o5 : ow, resetW, drain));
        }

        // Earliest deadline first among accounts whose weekly renews inside the horizon; then the usual score.
        var ordered = eligible
            .OrderByDescending(c => c.Drain)
            .ThenBy(c => c.Drain ? c.WeeklyResetsAt!.Value : DateTimeOffset.MaxValue)
            .ThenByDescending(c => c.Score)
            .ThenByDescending(c => c.RemainingWeekly)
            .ThenByDescending(c => c.Remaining5h)
            .ThenBy(c => c.ProviderInstanceId, StringComparer.Ordinal)
            .ToList();

        if (ordered.Count == 0)
            return None("no_candidates", "Nenhuma conta elegível; preserve a escolha manual. Veja 'rejected'.", rejected, group);

        var best = ordered[0];
        var formula = profile == "short" ? "2×5h + semanal" : "5h + 2×semanal";
        var reason = (best.Drain
                         ? $"{best.Alias} ({best.ProviderInstanceId}) renova o semanal em {Hours(best.WeeklyResetsAt!.Value - now)} com {best.RemainingWeekly:0.#}% sobrando" +
                           (best.RemainingWeekly < reserve ? " (reserva semanal liberada perto da renovação)" : "") + ": " +
                           $"esgotar antes que se perca (5h {best.Remaining5h:0.#}%; {formula} = {best.Score:0.#}) "
                         : $"{best.Alias} ({best.ProviderInstanceId}) tem a maior pontuação para tarefa {(profile == "short" ? "curta" : "longa")} " +
                           $"({formula} = {best.Score:0.#}; 5h {best.Remaining5h:0.#}%, semanal {best.RemainingWeekly:0.#}%) ") +
                     $"entre {ordered.Count} conta(s) elegíveis (reserva {reserve:0.#}%)." +
                     (OutsideT3(provider) ? " Grok não é instância do T3: chame pelo grok_ask (MCP grok-cli), não por delegate_task."
                      : req.Catalog is null ? " Catálogo do T3 não informado: confirme instância e modelo em orchestrator_capabilities antes de delegar." : "");
        return new SuggestResult(best, req.Model, group.Value.Group, metric5h, metricWeekly, reason, ordered.Skip(1).ToList(), rejected, req.Catalog is not null, null);
    }

    public static string Hours(TimeSpan t) =>
        t.TotalHours >= 48 ? $"{t.TotalDays:0.#}d" : t.TotalHours >= 1 ? $"{t.TotalHours:0}h" : $"{Math.Max(0, t.TotalMinutes):0}min";

    private static Dictionary<string, T> FirstByKey<T>(IEnumerable<T> items, Func<T, string> keySelector)
    {
        var dict = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            var key = keySelector(item);
            if (!string.IsNullOrEmpty(key)) dict.TryAdd(key, item);
        }
        return dict;
    }

    /// <summary>Remaining % of one window, or null with the reason it is unknown. Absence is never 0% or 100%.</summary>
    private static (double Remaining, DateTimeOffset ObservedAt, DateTimeOffset? ResetsAt)? Window(SnapshotAccount account, string metricId, DateTimeOffset now, TimeSpan maxAge, out string? why)
    {
        why = null;
        var limit = account.Limits.FirstOrDefault(l => l.MetricId == metricId);
        if (limit is null) { why = $"métrica '{metricId}' ausente ou oculta"; return null; }
        if (limit.Status != "current") { why = $"métrica '{metricId}' com status '{limit.Status}'"; return null; }
        if (limit.UsedPercent is not double used || double.IsNaN(used) || used < 0 || used > 100) { why = $"métrica '{metricId}' sem percentual válido"; return null; }
        if (limit.ObservedAt is not DateTimeOffset observed) { why = $"métrica '{metricId}' sem horário de observação"; return null; }
        if (observed - now > FutureSkew) { why = $"métrica '{metricId}' com observação no futuro"; return null; }
        var age = now - observed;
        if (age > maxAge) { why = $"leitura de '{metricId}' velha ({age.TotalMinutes:0} min > {maxAge.TotalMinutes:0} min)"; return null; }
        if (limit.ResetsAt is DateTimeOffset reset && reset <= now && observed < reset)
        { why = $"janela '{metricId}' renovou às {reset:HH:mm}Z e ainda não há leitura nova"; return null; }
        return (Math.Round(100 - used, 2), observed, limit.ResetsAt);
    }
}
