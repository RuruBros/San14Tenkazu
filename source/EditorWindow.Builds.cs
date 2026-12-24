namespace San14Tenkazu;

// Session recognition and permission to edit a field are separate decisions.
internal sealed partial class EditorWindow
{
    private static readonly KnownBuilds builds = new(Program.DataFolder);
    private List<GameChecks.Check> checks = [];
    private bool writesAllowed;
    private IReadOnlySet<FieldDef>? unavailableFields;

    private void TrustBuild(GameIdentity identity, GameLayout found, GameSnapshot data)
    {
        checks = GameChecks.Run(data, catalog);
        foreach (var capability in GameCapabilities.Inspect(identity))
            AddLog($"Compatibility {capability.Feature}: {capability.State}; {string.Join("; ", capability.Evidence.Select(e => e.Stage+":"+e.Detail))}");
        List<GameChecks.Check> failed = checks.Where(c => !c.Passed).ToList();
        AddLog(failed.Count == 0 ? L.Builds.ChecksPassed(checks.Count) : L.Builds.ChecksFailed(checks.Count, failed.Count));
        foreach (GameChecks.Check check in failed) AddLog("  " + L.Builds.CheckFailed(check.Group, check));
        if (identity.DataProfile is not null)
        {
            writesAllowed = !identity.DataProfile.Fields.IsEmpty;
            if (identity.ReadOnly) AddLog(L.Connection.ProfileReadOnly);
            if (unavailableFields is { Count: > 0 } missing)
                foreach (var group in missing.GroupBy(field => field.Record))
                    AddLog($"{L.Connection.EditCodeChanged} ({group.Key} — {group.Count()})");
            return;
        }
        if (identity.Verified)
        {
            writesAllowed = true;
            if (failed.Count > 0) AddLog("  " + L.Builds.VerifiedStillWrites);
            return;
        }

        // Old permission files must not promote an unregistered reader to a writer.
        writesAllowed = false;
        AddLog(L.Connection.ReadyReadOnly);
    }

    // Why values of these groups may not be written to the game now, or null when they may.
    private string? WriteBlock(IEnumerable<string> groups) =>
        layoutRecovering || snapshot is null ? L.Connection.SessionWaiting :
        game?.DataProfile is not null ? L.Compatibility.Unavailable :
        game is { } identity ? GameChecks.WriteBlock(identity.Verified, writesAllowed, checks, groups) : null;

    private string? NativeWorldWriteBlock(GameIdentity identity) =>
        GameCommandProfile.Find(identity) is null ? WriteBlock([GameChecks.World]) :
        layoutRecovering || snapshot is null ? L.Connection.SessionWaiting :
        GameChecks.WriteBlock(false, writesAllowed, checks, [GameChecks.World]);

    private string? FieldWriteBlock(IEnumerable<FieldDef> fields)
    {
        if (EditingProfile is not { } profile) return WriteBlock(fields.Select(GameChecks.GroupOf));
        if (layoutRecovering || snapshot is null) return L.Connection.SessionWaiting;
        var requested = fields.ToArray();
        if (requested.Length > 0 && requested.All(field => field.Record is RecordKind.AiNode or RecordKind.AiArgs) &&
            game is { } identity && (AiBuildProfile.IsNovember(identity) || ForTrialGroup(identity, AdvancedTrial.Ai).HasPermit(AdvancedTrial.Ai)) &&
            aiStamp == AiBuildProfile.NovemberStock)
            return GameChecks.WriteBlock(false, writesAllowed, checks, []);
        if (unavailableFields is { } missing && requested.FirstOrDefault(missing.Contains) is { } unavailable)
            return L.Connection.FieldNotVerified(unavailable.Label);
        return ProfiledEdits.Block(profile, requested)
            ?? GameChecks.WriteBlock(false, writesAllowed, checks, ProfiledEdits.CheckedGroups(requested));
    }

    // Saves what is kept about a build; a save that fails is only logged (the next connection asks or searches again).
    private void Keep(Action save, string failed)
    {
        try { save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog($"{failed}: {ex.Message}"); }
    }
}
