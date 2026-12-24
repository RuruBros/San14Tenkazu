using System.Text.Json;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private CompatibilityReview? compatibilityReview;
    private string? compatibilityNotice;
    private bool reviewingCompatibility;
    private DateTime nextReviewUtc;

    // This approval covers fields and rule tables only. Live trials have
    // separate identities and must never extend automatic application.
    private GameIdentity DataIdentity(GameIdentity identity) =>
        compatibilityReview is { } review && review.Scope.Reader == identity
            ? identity.ForData(review) : identity;

    private GameDataProfile? EditingProfile => game is { } id ? DataIdentity(id).DataProfile : null;

    private SettingsMigrationPolicy? ImportPolicy(GameIdentity identity) =>
        identity.ReadOnly && compatibilityReview is { } review && review.Scope.Reader == identity
            ? SettingsMigrationPolicy.ForRules(review) : null;

    private void ClearCompatibility()
    {
        ClearAdvancedReview();
        if (game?.ReadOnly != true && compatibilityReview is null) return;
        compatibilityReview = null;
        compatibilityNotice = null;
        nextReviewUtc = default;
        writesAllowed = false;
        unavailableFields = null;
        datasetRuleFile = null;
        ResetRules();
        foreach (var card in Editors) card.SetDataProfile(game?.DataProfile);
    }

    internal static IReadOnlySet<GameFeature> StableRuleTables(RuleGameAccess access, GameIdentity probe)
    {
        var first = ReadAvailableRules(access, probe);
        var second = ReadAvailableRules(access, probe);
        var stable = new HashSet<GameFeature>();
        foreach (var (feature, table) in CompatibilityReview.Rules)
        {
            if (!first.Has(table) || !second.Has(table)) continue;
            bool Select(string t) => t == table;
            if (first.SelectTables(Select).SameValues(second.SelectTables(Select))) stable.Add(feature);
        }
        return stable;
    }

    private async Task ReviewConnectionAsync(GameIdentity identity, bool retry)
    {
        if (!IsActiveConnection(identity) || !identity.ReadOnly || layout is not { } found || snapshot is not { } before ||
            reviewingCompatibility || rulePolling || busy || refreshing || compatibilityReview is not null ||
            !retry && (before.Pace != GamePace.Paused || DateTime.UtcNow < nextReviewUtc)) return;
        if (CompatibilityReview.Reference(identity) is null)
        {
            if (compatibilityNotice is null) RecordCompatibility(identity, L.Compatibility.NoReference);
            return;
        }

        reviewingCompatibility = true;
        bool Current() => IsActiveConnection(identity) && ReferenceEquals(layout, found) && ReferenceEquals(snapshot, before);
        try
        {
            var result = await Task.Run(() => GameMemory.ReviewCompatibility(identity, found,
                probe => StableRuleTables(ruleAccess, probe)));
            if (!Current() || !result.Scope.Matches(identity, found, before.Session)) return;
            compatibilityReview = result;
            checks = GameChecks.Run(before, catalog);
            writesAllowed = !result.Profile.Fields.IsEmpty;
            foreach (var card in Editors) card.SetDataProfile(result.Profile);
            status.Text = L.Compatibility.Summary(result.Profile.Fields.Keys.Count(f => !OfficerFields.IsExperience(f)),
                result.RuleResults.Count(p => p.Value == CompatibilityHold.None));
            RecordCompatibility(identity, status.Text);
            UpdateControls();
        }
        catch (Exception error)
        {
            if (!Current()) return;
            nextReviewUtc = DateTime.UtcNow.AddSeconds(10);
            if (compatibilityNotice != error.Message) RecordCompatibility(identity, error.Message);
        }
        finally { reviewingCompatibility = false; }

        if (Current() && SupportsRuleTables(identity))
        {
            ruleTimer.Start();
            await PollRulesAsync();
        }
    }

    private void RecordCompatibility(GameIdentity id, string notice)
    {
        compatibilityNotice = notice;
        AddLog(notice);
        var review = compatibilityReview;
        Keep(() =>
        {
            string directory = Path.Combine(seasonStorageRoot, "compatibility", "reviews");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, id.ExeHash + ".json");
            var record = new
            {
                utc = DateTime.UtcNow, id.ExeHash, id.ProcessId, id.StartTimeUtc, readOnlyInspection = true,
                reference = CompatibilityReview.Reference(id)?.ExeSha256, notice, review?.Dataset, review?.RuleError,
                fields = review?.FieldResults.Select(p => new { record = p.Key.Record.ToString(), p.Key.Offset,
                    p.Key.Label, result = p.Value.ToString() }),
                rules = review?.RuleResults.ToDictionary(p => p.Key.ToString(), p => p.Value.ToString())
            };
            File.WriteAllText(path, JsonSerializer.Serialize(record, new JsonSerializerOptions { WriteIndented = true }));
        }, L.Compatibility.LogFailed);
    }
}
