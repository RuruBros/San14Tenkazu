namespace San14Tenkazu;

// All runtime options share writes. Certify the complete matrix together.
// Tree edits and the selector transaction are independent even though both
// use the AI manager. Never derive one permission from the other.
internal static class AdvancedTrialPolicy
{
    internal static GameCommand? ReloadCommand(AdvancedTrial kind) => kind switch
    {
        AdvancedTrial.OwnedItems => GameCommand.OwnedItems,
        AdvancedTrial.Alliance => GameCommand.Alliance,
        AdvancedTrial.GiveBase => GameCommand.GiveBase,
        AdvancedTrial.Captivity => GameCommand.Captivity,
        AdvancedTrial.Transfer => GameCommand.Transfer,
        AdvancedTrial.Revival => GameCommand.Revival,
        AdvancedTrial.Independence => GameCommand.Independence,
        AdvancedTrial.Surrender => GameCommand.Surrender,
        AdvancedTrial.Demo => GameCommand.Demo,
        _ => null
    };

    internal static bool IsVisual(AdvancedTrial kind) => kind is AdvancedTrial.Season or AdvancedTrial.Rain or AdvancedTrial.Snow;

    internal static bool PlayerEligible(GameSnapshot state, AdvancedTrial kind) => kind == AdvancedTrial.Demo
        ? state.IsDemoPlay && state.PlayerForce >= 0
        : state.ActivePlayer.HasValue;

    internal static bool Includes(AdvancedTrial kind, AdvancedCheck row) => kind switch
    {
        AdvancedTrial.Calendar => row is { Feature: GameFeature.GameCalls, Command: GameCommand.Calendar, Extension: false },
        AdvancedTrial.Camera => row is { Feature: GameFeature.GameCalls, Command: GameCommand.Camera, Extension: false },
        AdvancedTrial.Season => row is { Feature: GameFeature.Seasons, Command: null, Extension: false },
        AdvancedTrial.Rain or AdvancedTrial.Snow =>
            row is { Feature: GameFeature.Environment or GameFeature.Seasons, Command: null, Extension: false },
        _ when ReloadCommand(kind) is { } command => row.Feature == GameFeature.GameCalls && row.Command == command && !row.Extension,
        _ => row.Command is null && IncludesEdits(kind, row)
    };

    private static bool IncludesEdits(AdvancedTrial kind, AdvancedCheck row) => kind switch
    {
        AdvancedTrial.Ai => row.Feature == GameFeature.AiTrees && !row.Extension,
        AdvancedTrial.Extension => row.Feature == GameFeature.AiTrees && row.Extension,
        AdvancedTrial.Runtime => !row.Extension && row.Feature is GameFeature.RuntimeTraits or GameFeature.RuntimeAbilities or GameFeature.TraitList,
        _ => false
    };

    internal static bool VerifiedSelectorFlags(ulong flags) =>
        flags == AiExtensionSettings.Default.Flags || flags == (AiExtensionSettings.Default.Flags | 1);

    internal static int Expected(AdvancedTrial kind) => kind switch
    {
        AdvancedTrial.Ai => 159,
        AdvancedTrial.Extension => 1,
        AdvancedTrial.Runtime => 8,
        AdvancedTrial.Calendar or AdvancedTrial.Camera or AdvancedTrial.Season or AdvancedTrial.Rain or AdvancedTrial.Snow => 1,
        _ when ReloadCommand(kind).HasValue => 1,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    internal static bool Ready(AdvancedReview report, AdvancedTrial kind)
    {
        if (report.Adapter != BuildAdapter.November2026 || report.ReferenceId != GameBuildProfiles.NovemberNative.Id)
            return false;
        var rows = report.Checks.Where(c => Includes(kind, c)).ToArray();
        int expectedRows = kind switch
        {
            AdvancedTrial.Runtime => 3,
            AdvancedTrial.Rain or AdvancedTrial.Snow => 2, // Weather uses the season renderer.
            _ => 1
        };
        if (rows.Length != expectedRows ||
            rows.Select(c => c.Feature).Distinct().Count() != rows.Length) return false;
        if (!rows.All(c => c.State == AdvancedState.Matched && c.Reads > 0 && c.Failure is null &&
            c.Evidence.Length == 64 && c.Evidence.All(Uri.IsHexDigit))) return false;
        // Frame calls and GPU output cannot be exercised in detached memory.
        // Never convert a missing, changed or failed replay into permission.
        if (kind == AdvancedTrial.Camera || IsVisual(kind) || ReloadCommand(kind).HasValue)
            return rows.All(c => c.Verification.Isolation == IsolationResult.Unsupported);
        return rows.All(c => c.Verification.Isolation is { State: IsolationState.Restored, Failure: null } iso &&
            iso.Completed == (kind == AdvancedTrial.Runtime ? c.Feature == GameFeature.TraitList ? 3 : 6 : Expected(kind)));
    }

    internal static bool SameEvidence(AdvancedReview first, AdvancedReview second, AdvancedTrial kind)
    {
        if (first.FingerprintFailures.ContainsKey(kind) || second.FingerprintFailures.ContainsKey(kind) ||
            first.Fingerprints.GetValueOrDefault(kind) is not { } stamp ||
            !stamp.Valid(stamp.Source, kind, stamp.Rules) || stamp != second.Fingerprints.GetValueOrDefault(kind)) return false;
        return SameChecks(first, second, kind);
    }

    internal static bool SameChecks(AdvancedReview first, AdvancedReview second, AdvancedTrial kind)
    {
        if (!Ready(first, kind) || !Ready(second, kind)) return false;
        foreach (var a in first.Checks.Where(c => Includes(kind, c)))
        {
            var b = second.Checks.Single(c => Includes(kind, c) && c.Feature == a.Feature);
            if (a.Evidence != b.Evidence || a.Reads != b.Reads || a.Verification.Isolation != b.Verification.Isolation)
                return false;
        }
        return true;
    }

    internal static bool Candidate(CompatibilityReview review, GameIdentity reader, GameLayout layout,
        GameSnapshot data, AdvancedReview report, AdvancedTrial kind)
    {
        if (reader.Permit is not null || reader != review.Scope.Reader || review.Scope.InspectionOnly ||
            data.Hour is < 0 or > 23 ||
            !review.Scope.Matches(reader, layout, data.Session) || review.Profile.Fields.IsEmpty ||
            CompatibilityReview.ReaderEdition(reader)?.Native != GameBuildProfiles.NovemberNative ||
            data is not { Pace: GamePace.Paused, Date: not null } ||
            !PlayerEligible(data, kind) ||
            !Ready(report, kind) || !TrialFingerprint.Current(reader, kind, report))
            return false;
        if (kind == AdvancedTrial.Runtime && (review.Profile.AbilityTable is null || !data.OriginalAbilityTableVerified))
            return false;
        return report.Checks.Where(c => Includes(kind, c)).All(c =>
            !GameCapabilities.Inspect(reader, c.Feature).Evidence.Any(e => e.Stage == "class" && !e.Passed));
    }
}
