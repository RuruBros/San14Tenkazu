using WT = System.Windows.Threading;

namespace San14Tenkazu;

internal sealed record RuleUndo(RuleProfile Before, RuleProfile After, string Stamp, RuleChange[] Changes);
internal sealed record EditorUndo(string Summary, List<RecordEdit> Edits, RuleUndo? Rule = null)
{
    public void Deconstruct(out string summary, out List<RecordEdit> edits) { summary = Summary; edits = Edits; }
}

internal sealed record RuleGameAccess(
    Func<GameIdentity, FormationSnapshot> Read,
    Func<GameIdentity, GameLayout, GamePace> Pace,
    Func<GameIdentity, FormationSnapshot, RuleChange[], FormationSnapshot> Apply,
    Func<GameIdentity, TacticSnapshot>? ReadTactics = null,
    Func<GameIdentity, TacticSnapshot, RuleChange[], TacticSnapshot>? ApplyTactics = null,
    Func<GameIdentity, PolicySnapshot>? ReadPolicies = null,
    Func<GameIdentity, PolicySnapshot, RuleChange[], PolicySnapshot>? ApplyPolicies = null,
    Func<GameIdentity, OfficeSnapshot>? ReadOffices = null,
    Func<GameIdentity, OfficeSnapshot, RuleChange[], OfficeSnapshot>? ApplyOffices = null,
    Func<GameIdentity,PlainRuleSnapshot>? ReadRanks = null,
    Func<GameIdentity,PlainRuleSnapshot,RuleChange[],PlainRuleSnapshot>? ApplyRanks = null,
    Func<GameIdentity,PlainRuleSnapshot>? ReadDoctrines = null,
    Func<GameIdentity,PlainRuleSnapshot,RuleChange[],PlainRuleSnapshot>? ApplyDoctrines = null,
    Func<GameIdentity, string>? ReadDataset = null, Func<GameIdentity, string, IDisposable>? GuardDataset = null)
{
    internal static readonly RuleGameAccess Live = new(GameMemory.ReadFormations, GameMemory.ReadPace,
        (game, snapshot, changes) => GameMemory.ApplyFormations(game, snapshot, changes), GameMemory.ReadTactics,
        (game, snapshot, changes) => GameMemory.ApplyTactics(game, snapshot, changes), GameMemory.ReadPolicies,
        (game, snapshot, changes) => GameMemory.ApplyPolicies(game, snapshot, changes), GameMemory.ReadOffices,
        (game, snapshot, changes) => GameMemory.ApplyOffices(game, snapshot, changes),GameMemory.ReadRanks,
        (game,snapshot,changes) => GameMemory.ApplyPlainRules(game,snapshot,changes),GameMemory.ReadDoctrines,
        (game,snapshot,changes) => GameMemory.ApplyPlainRules(game,snapshot,changes), RuleDataset.Read, RuleDataset.Guard);
}

internal sealed record RuleReadState(FormationSnapshot? AvailableFormation, TacticSnapshot? Tactic, PolicySnapshot? Policy = null, OfficeSnapshot? Office = null, PlainRuleSnapshot? Rank = null, PlainRuleSnapshot? Doctrine = null)
{
    // The file comparison diagnostic explicitly needs the formation table.
    internal FormationSnapshot Formation => AvailableFormation ?? throw new InvalidOperationException(L.Rules.NotReady);
    internal string[] Unavailable { get; init; } = [];
    internal ulong State => AvailableFormation?.State ?? Tactic?.State ?? Policy?.State ?? Office?.State ?? Rank?.State
        ?? Doctrine?.State ?? throw new InvalidOperationException(L.Rules.NotReady);
    internal bool Has(string table) => table switch
    {
        "formation" => AvailableFormation is not null, "tactic" => Tactic is not null,
        "policy" or "policyeffect" => Policy is not null, "office" => Office is not null,
        "rank" => Rank is not null, "doctrine" => Doctrine is not null, _ => false
    };
    internal Dictionary<RuleKey, int> Values => (AvailableFormation?.Values ?? []).Concat(Tactic?.Values ?? []).Concat(Policy?.Values ?? []).Concat(Office?.Values ?? []).Concat(Rank?.Values ?? []).Concat(Doctrine?.Values ?? []).ToDictionary();
    internal string Name(RuleKey key) => key.Table switch { "formation" => Formation.Record(key.Record).Name, "tactic" => Tactic!.Record(key.Record).Name, "office" => Office!.Record(key.Record).Name, "rank" => Rank!.Record(key.Record).Name, "doctrine" => Doctrine!.Record(key.Record).Name, _ => Policy!.Record(key.Table, key.Record).Name };
    internal void Check(RuleProfile profile, string build)
    {
        profile.Validate();
        if (!profile.Build.Equals(build, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(L.Rules.Incompatible);
        AvailableFormation?.Check(profile, build);
        Tactic?.Check(profile, build);
        Policy?.Check(profile, build);
        Office?.Check(profile, build);
        Rank?.Check(profile, build);
        Doctrine?.Check(profile, build);
    }
    // A corrupt settings file or another build invalidates the whole read. A catalog change
    // in a valid file holds only that table, including both halves of a policy.
    internal RuleReadState CompatibleTables(RuleProfile? profile, string build)
    {
        if (profile is null) return this;
        profile.Validate();
        if (!profile.Build.Equals(build, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(L.Rules.Incompatible);
        var failures = Unavailable.ToList();
        T? Match<T>(T? table, string name, Action<T> check) where T : class
        {
            if (table is null || profile.Table(name) is null) return table;
            try { check(table); return table; }
            catch (InvalidDataException error)
            {
                failures.Add($"{name} — {error.Message}");
                return null;
            }
        }
        var result = new RuleReadState(
            Match(AvailableFormation, "formation", s => s.Check(profile, build)),
            Match(Tactic, "tactic", s => s.Check(profile, build)),
            Match(Policy, "policy", s => s.Check(profile, build)),
            Match(Office, "office", s => s.Check(profile, build)),
            Match(Rank, "rank", s => s.Check(profile, build)),
            Match(Doctrine, "doctrine", s => s.Check(profile, build))) { Unavailable = [.. failures] };
        if (!result.AnyTable) throw new InvalidDataException(string.Join(Environment.NewLine, failures));
        return result;
    }

    private bool AnyTable => AvailableFormation != null || Tactic != null || Policy != null || Office != null || Rank != null || Doctrine != null;
    internal RuleReadState SelectTables(Func<string, bool> include) => this with
    {
        AvailableFormation = include("formation") ? AvailableFormation : null,
        Tactic = include("tactic") ? Tactic : null, Policy = include("policy") ? Policy : null,
        Office = include("office") ? Office : null, Rank = include("rank") ? Rank : null,
        Doctrine = include("doctrine") ? Doctrine : null
    };

    internal bool SameStorage(RuleReadState other) => AvailableFormation?.Root == other.AvailableFormation?.Root
        && AvailableFormation?.State == other.AvailableFormation?.State
        && AvailableFormation?.Array == other.AvailableFormation?.Array && AvailableFormation?.Catalog == other.AvailableFormation?.Catalog
        && Tactic?.Root == other.Tactic?.Root && Tactic?.State == other.Tactic?.State && Tactic?.Array == other.Tactic?.Array && Tactic?.Catalog == other.Tactic?.Catalog
        && (Policy is null ? other.Policy is null : other.Policy is not null && Policy.SameStorage(other.Policy))
        && (Office is null ? other.Office is null : other.Office is not null && Office.SameStorage(other.Office))
        && (Rank is null ? other.Rank is null : other.Rank is not null && Rank.SameStorage(other.Rank))
        && (Doctrine is null ? other.Doctrine is null : other.Doctrine is not null && Doctrine.SameStorage(other.Doctrine));
    internal bool MatchesChanges(RuleChange[] changes)
    {
        if (changes.Length == 0) return true;
        var values = Values;
        return changes.All(c => values.TryGetValue(c.Key, out int value) && value == c.After);
    }

    internal bool SameValues(RuleReadState other)
    {
        if (!SameStorage(other)) return false;
        var before = Values; var after = other.Values;
        return before.Count == after.Count && before.All(v => after.TryGetValue(v.Key, out int n) && n == v.Value);
    }
}

internal sealed partial class EditorWindow
{
    private readonly RuleProfileFile ruleFile;
    private (string Build, RuleProfileFile File)? profiledRuleFile;
    private sealed record DatasetBinding(GameIdentity Identity, RuleProfileFile File, string Digest);
    private DatasetBinding? datasetRuleFile;
    private readonly RuleGameAccess ruleAccess;
    private RuleProfileRead? ruleKept;
    private FormationSnapshot? ruleSnapshot;
    private TacticSnapshot? tacticRuleSnapshot;
    private PolicySnapshot? policyRuleSnapshot;
    private OfficeSnapshot? officeRuleSnapshot;
    private PlainRuleSnapshot? rankRuleSnapshot;
    private PlainRuleSnapshot? doctrineRuleSnapshot;
    private readonly WT.DispatcherTimer ruleTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool rulePolling;
    private long ruleRevision;
    private string ruleNotice = "";
    private string ruleFailures = "";

    private bool SupportsRuleTables(GameIdentity identity) =>
        identity.Verified || DataIdentity(identity).DataProfile is { RuleGuards.IsDefaultOrEmpty: false };

    private RuleProfileFile RuleFileFor(GameIdentity identity)
    {
        if (ruleAccess.ReadDataset is null) return BuildRuleFile(identity);
        if (datasetRuleFile is { } selected && selected.Identity == identity) return selected.File;
        throw new InvalidOperationException(L.Rules.NotReady);
    }

    private RuleProfileFile BuildRuleFile(GameIdentity identity)
    {
        if (identity.DataProfile is not { } profile) return ruleFile;
        if (profiledRuleFile is { } current && current.Build == profile.ExeSha256) return current.File;
        var file = ruleFile.ForBuild(profile);
        profiledRuleFile = (profile.ExeSha256, file);
        return file;
    }

    private T WithRuleDataset<T>(GameIdentity identity, Func<T> operation)
    {
        if (ruleAccess.ReadDataset is null) return operation();
        var binding = datasetRuleFile;
        if (binding?.Identity != identity) throw new IOException(L.Compatibility.RuleDatasetChanged);
        using var guard = ruleAccess.GuardDataset?.Invoke(identity, binding.Digest);
        if (guard == null && ruleAccess.ReadDataset(identity) != binding.Digest) throw new IOException(L.Compatibility.RuleDatasetChanged);
        return operation();
    }

    private async Task BindRuleDatasetAsync(GameIdentity identity, GameLayout currentLayout, RuleReadState state,
        Func<GameIdentity, string> readDataset, Func<bool> current)
    {
        var buildFile = BuildRuleFile(identity);
        var observed = await Task.Run(() =>
        {
            if (ruleAccess.Pace(identity, currentLayout with { State = state.State }) != GamePace.Paused)
                throw new InvalidOperationException(L.Rules.PauseFirst);
            string hash = readDataset(identity);
            if (identity.ReadOnly && compatibilityReview?.Dataset != hash)
                throw new IOException(L.Compatibility.RuleDatasetChanged);
            var confirmed = ReadRules(identity);
            if (!state.SameValues(confirmed)) throw new InvalidOperationException(L.Rules.Stale);
            var candidate = buildFile.UnboundLegacy(hash);
            if (candidate?.Profile is { } previous)
            {
                try { confirmed.Check(previous, identity.ExeHash); }
                catch (InvalidDataException) { candidate = null; }
                var values = confirmed.Values;
                if (previous.Defaults.Any(d => !values.TryGetValue(d.Key, out int v)
                    || v != d.Value && v != previous.Desired(d.Key))) candidate = null;
            }
            return (hash, candidate);
        });
        if (!current()) return;
        bool useLegacy = observed.candidate?.Profile is not null && Confirm(L.Compatibility.BindLegacy(buildFile.FileName, observed.hash),
            System.Windows.MessageBoxImage.Question, defaultNo: true);
        if (!current()) return;
        var file = await Task.Run(() =>
        {
            using var guard = ruleAccess.GuardDataset?.Invoke(identity, observed.hash);
            if (guard == null && readDataset(identity) != observed.hash) throw new IOException(L.Compatibility.RuleDatasetChanged);
            return buildFile.ForDataset(observed.hash, useLegacy ? observed.candidate : null);
        });
        if (!current()) return;
        datasetRuleFile = new(identity, file, observed.hash);
        AddLog(L.Compatibility.RuleDatasetSelected(observed.hash, file.FileName));
    }

    private async void OnRuleAutoChanged(bool enabled)
    {
        if (connectionClosed || busy || game?.ReadOnly == true || ruleKept?.Profile is not { } profile) return;
        await WriteRuleAsync([], profile with { AutoApply = enabled }, L.Rules.AutoApply);
    }

    private void WireRules()
    {
        foreach (var card in new[] { rankEditor, doctrineEditor })
        {
            card.ApplyClicked += async () => await ApplyPlainRuleAsync(card);
            card.RestoreClicked += async () => await RestorePlainRuleAsync(card);
            card.AutoChanged += OnRuleAutoChanged;
        }
        officeEditor.ApplyClicked += async () => await ApplyOfficeAsync();
        officeEditor.RestoreClicked += async () => await RestoreOfficeAsync();
        officeEditor.AutoChanged += OnRuleAutoChanged;
        foreach (PolicyEditorCard card in new[] { policyEditor, policyEffectEditor })
        {
            card.ApplyClicked += async () => await ApplyPolicyAsync(card);
            card.RestoreClicked += async () => await RestorePolicyAsync(card);
            card.AutoChanged += OnRuleAutoChanged;
        }
        formationEditor.ApplyClicked += async () => await ApplyFormationAsync();
        formationEditor.RestoreClicked += async () => await RestoreFormationAsync();
        tacticEditor.ApplyClicked += async () => await ApplyTacticAsync();
        tacticEditor.RestoreClicked += async () => await RestoreTacticAsync();
        tacticEditor.AutoChanged += OnRuleAutoChanged;
        formationEditor.AutoChanged += OnRuleAutoChanged;
        ruleTimer.Tick += async (_, _) => await PollRulesAsync();
        Closed += (_, _) => ruleTimer.Stop();
    }

    private void ResetRules()
    {
        ++ruleRevision;
        ruleTimer.Stop();
        ruleSnapshot = null;
        tacticRuleSnapshot = null;
        policyRuleSnapshot = null;
        officeRuleSnapshot = null;
        rankRuleSnapshot = null;
        doctrineRuleSnapshot = null;
        ruleKept = null;
        ruleNotice = ruleFailures = "";
    }

    // Re-read semantic values regardless of date. A reload that reconstructs records and one that resets
    // values in place both reach this path; unchanged values never trigger another write.
    private async Task PollRulesAsync()
    {
        if (busy || refreshing || rulePolling || game is not { } identity ||
            !IsActiveConnection(identity) || !SupportsRuleTables(identity) || layout is null) return;
        rulePolling = true;
        long revision = ruleRevision;
        GameLayout currentLayout = layout;
        bool writing = false;
        // Read-only polling leaves controls available. Any intervening write or reconnect invalidates
        // this read, including a write that starts and finishes before a background read returns.
        bool Current() => !busy && IsActiveConnection(identity) && ruleRevision == revision;
        void BeginWrite()
        {
            ++ruleRevision;
            writing = true;
            SetBusy(true, scanning: false);
        }
        try
        {
            RuleReadState state = await Task.Run(() => ReadRules(identity));
            if (!Current()) return;
            if (ruleAccess.ReadDataset is { } readDataset && datasetRuleFile?.Identity != identity)
            {
                await BindRuleDatasetAsync(identity, currentLayout, state, readDataset, Current);
                if (!Current()) return;
            }
            RuleProfileFile file = RuleFileFor(identity);
            RuleProfileRead read = await Task.Run(file.Read);
            if (!Current()) return;
            if (read.Profile is null && ruleKept?.Profile is not null) throw new InvalidOperationException(L.Rules.ProfileMoved);
            state = state.CompatibleTables(read.Profile, identity.ExeHash);
            string failures = string.Join(Environment.NewLine, state.Unavailable);
            if (failures.Length > 0 && failures != ruleFailures) AddLog(failures);
            ruleFailures = failures;
            if (RequiredBaselineUpdate(state, read.Profile, identity.ExeHash) is { } initialized)
            {
                GamePace pace = await Task.Run(() => ruleAccess.Pace(identity, currentLayout with { State = state.State }));
                if (!Current()) return;
                if (pace != GamePace.Paused)
                {
                    ruleNotice = L.Rules.PauseFirst;
                    // A newly returned table cannot be displayed against a missing baseline.
                    FollowRuleState(state.SelectTables(table => read.Profile?.Table(table) != null), read);
                    return;
                }
                var verified = await Task.Run(() => ReadRules(identity).CompatibleTables(read.Profile, identity.ExeHash));
                if (!Current()) return;
                if (!verified.SameValues(state)) throw new InvalidOperationException(L.Rules.Stale);
                var baseline = read.Profile ?? verified.AvailableFormation?.Baseline(identity.ExeHash)
                    ?? RuleProfile.WithoutFormation(identity.ExeHash);
                if (!baseline.Build.Equals(identity.ExeHash, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(L.Rules.Incompatible);
                baseline = AddNewBaselines(baseline, verified);
                if (identity.ReadOnly) baseline = baseline with { AutoApply = false };
                BeginWrite();
                string previousStamp = read.Stamp;
                read = await Task.Run(() => WithRuleDataset(identity, () => file.Save(baseline, previousStamp)));
                if (!IsActiveConnection(identity)) return;
                if (ruleKept?.Stamp == previousStamp)
                    UpdateRuleUndoBaselines(verified, baseline, previousStamp, read.Stamp);
                state = verified;
                AddLog(initialized);
            }
            RuleProfile profile = read.Profile!;
            state.Check(profile, identity.ExeHash);
            var values = state.Values;
            var plan = profile.Reapply(values, state.Has);
            string notice = string.Join(",", plan.Conflicts.Select(k => $"{k.Table}:{k.Record}:{k.Field}:{values.GetValueOrDefault(k)}"));
            if (!identity.ReadOnly && profile.AutoApply && plan.Apply.Length > 0 && !RulesPending)
            {
                GamePace pace = await Task.Run(() => ruleAccess.Pace(identity, currentLayout with { State = state.State }));
                if (!Current()) return;
                // Inputs can change while the pause observation is in flight.
                if (pace == GamePace.Paused && !RulesPending)
                {
                    BeginWrite();
                    // Auto-reapply uses the same before/after file guard and recovery as an explicit edit.
                    RuleReadState? written = null;
                    read = await Task.Run(() => WithRuleDataset(identity, () => file.Commit(profile, read.Stamp,
                        () => written = ApplyRules(identity, state, plan.Apply),
                        () => ApplyRules(identity, written!, Reverse(plan.Apply)))));
                    state = written!;
                    AddLog(L.Rules.AppliedCount(plan.Apply.Length));
                }
            }
            if (notice != ruleNotice)
                foreach (RuleKey key in plan.Conflicts.DistinctBy(k => (k.Table, k.Record))) AddLog(L.Rules.ConflictLog(state.Name(key)));
            ruleNotice = notice;
            FollowRuleState(state, read);
        }
        catch (Exception ex)
        {
            if (!writing && !Current()) return;
            ruleKept = null; // Invalid/incompatible files do not remain writable through an old in-memory profile.
            if (ruleNotice != ex.Message) AddLog(ex.Message);
            ruleNotice = ex.Message;
            FillLists();
        }
        finally
        {
            rulePolling = false;
            if (writing) SetBusy(false, scanning: false);
#if LOCAL_DEVELOPER
            UpdateDeveloperControls();
#endif
        }
    }

    // Preserve the priority of initialization notices when several tables arrive at once.
    private static string? RequiredBaselineUpdate(RuleReadState state, RuleProfile? profile, string build)
    {
        if (state.AvailableFormation != null && profile?.Table("formation") is null) return L.Rules.Initialized;
        bool identities = profile is not null && (state.AvailableFormation != null && profile.FormationIdentities is null
            || state.Tactic?.Identities is not null && profile.Table("tactic") is { Identities: null }
            || state.Policy is not null && state.Policy.Catalogs.Any(c => c.Identities != null && profile.Table(c.Table) is { Identities: null }));
        if (identities) state.AvailableFormation?.Check(profile!, build);
        if (state.Doctrine is not null && profile?.Table("doctrine") is null) return DoctrineRules.Spec.Initialized;
        if (state.Rank is not null && profile?.Table("rank") is null) return RankRules.Spec.Initialized;
        if (state.Office is not null && profile?.Table("office") is null) return L.Rules.OfficesInitialized;
        if (state.Policy is not null && profile?.Table("policy") is null) return L.Rules.PoliciesInitialized;
        if (state.Tactic is not null && profile?.Table("tactic") is null) return L.Rules.TacticsInitialized;
        return profile is null || identities ? L.Rules.Initialized : null;
    }

    private void UpdateRuleUndoBaselines(RuleReadState checkedState, RuleProfile baseline, string previousStamp, string newStamp)
    {
        int latest = undoHistory.FindLastIndex(h => h.Rule is not null);
        for (int i = 0; i < undoHistory.Count; ++i)
            if (undoHistory[i].Rule is { } undo && undo.Before.Build == baseline.Build && undo.After.Build == baseline.Build
                && undo.Before.Catalog == undo.After.Catalog && (undo.Before.Catalog == baseline.Catalog
                    || undo.Before.Table("formation") is null && checkedState.AvailableFormation != null))
                undoHistory[i] = undoHistory[i] with { Rule = undo with {
                    Before = AddNewBaselines(undo.Before, checkedState), After = AddNewBaselines(undo.After, checkedState),
                    Stamp = i == latest && undo.Stamp == previousStamp ? newStamp : undo.Stamp } };
    }

    private void FollowRuleState(RuleReadState state, RuleProfileRead read) =>
        FollowRuleRead(state.AvailableFormation, read, state.Tactic, state.Policy, state.Office, state.Rank, state.Doctrine);

    private void FollowRuleRead(FormationSnapshot? fresh, RuleProfileRead read, TacticSnapshot? tactics = null, PolicySnapshot? policies = null, OfficeSnapshot? offices = null, PlainRuleSnapshot? ranks = null, PlainRuleSnapshot? doctrines = null)
    {
        if (ruleSnapshot is { } old && (fresh is null || old.Root != fresh.Root || old.State != fresh.State || old.Array != fresh.Array))
            undoHistory.RemoveAll(h => h.Rule is null); // Address-based history is invalid for a new table.
        ruleSnapshot = fresh;
        tacticRuleSnapshot = tactics;
        policyRuleSnapshot = policies;
        officeRuleSnapshot = offices;
        rankRuleSnapshot = ranks;
        doctrineRuleSnapshot = doctrines;
        FollowOfficeCatalog();
        ruleKept = read;
        FillLists();
        RefreshEditor();
    }

    private async Task<bool> ApplyFormationAsync()
    {
        if (busy || ruleKept?.Profile is not { } profile || ruleSnapshot is null) return false;
        RuleChange[]? changes = formationEditor.Changes(out string error);
        if (changes is null) { status.Text = error; return false; }
        return await WriteRuleAsync(changes, profile.WithChanges(changes), L.Rules.Edit(ruleSnapshot.Record(formationEditor.Formation).Name));
    }

    private async Task RestoreFormationAsync()
    {
        if (busy || ruleKept?.Profile is not { } profile || ruleSnapshot is null || formationEditor.Target is null) return;
        FormationRecord record = ruleSnapshot.Record(formationEditor.Formation);
        if (!Confirm(L.Rules.RestoreAsk(record.Name))) return;
        RuleChange[] changes = EditorValueRanges.FormationRestore(record, profile);
        await WriteRuleAsync(changes, profile.WithChanges(changes, restoreDefaults: true), L.Rules.Restore);
    }

    private async Task<bool> WriteRuleAsync(RuleChange[] changes, RuleProfile after, string summary, bool undoable = true)
    {
        if (busy || game is not { } identity || !SupportsRuleTables(identity) || layout is null || ruleKept?.Profile is not { } before) return false;
        RuleProfileFile file = RuleFileFor(identity);
        string stamp = ruleKept.Stamp;
        if (changes.All(c => c.Before == c.After) && before.SameAs(after))
        { status.Text = L.Window.NothingChanged; ReopenEditor(); return true; }
        ++ruleRevision;
        SetBusy(true, scanning: false);
        try
        {
            var expectedState = VisibleRules();
            expectedState.Check(before, identity.ExeHash);
            after.Validate();
            if (changes.Any(c => c.Before != c.After) && await Task.Run(() => ruleAccess.Pace(identity, layout with { State = expectedState.State })) != GamePace.Paused)
                throw new InvalidOperationException(L.Rules.PauseFirst);
            RuleReadState? written = null;
            ruleKept = await Task.Run(() => WithRuleDataset(identity, () => file.Commit(after, stamp,
                () => written = ApplyRules(identity, expectedState, changes),
                () => ApplyRules(identity, written!, Reverse(changes)))));
            ruleSnapshot = written!.AvailableFormation; tacticRuleSnapshot = written.Tactic; policyRuleSnapshot = written.Policy; officeRuleSnapshot = written.Office; rankRuleSnapshot=written.Rank; doctrineRuleSnapshot=written.Doctrine;
            FollowOfficeCatalog();
            if (undoable)
            {
                undoHistory.Add(new(summary, [], new(before, after, ruleKept.Stamp, changes)));
                if (undoHistory.Count > UndoLimit) undoHistory.RemoveAt(0);
            }
            foreach (RuleChange c in changes.Where(c => c.Before != c.After))
                AddLog(L.Rules.Change(expectedState.Name(c.Key), c.Key.Table == "formation" ? FormationRules.Field(c.Key.Field).Label
                    : c.Key.Table == "tactic" ? $"{TacticRules.Field(c.Key.Field).Label} ({TacticRules.Field(c.Key.Field).Slot + 1})"
                    : c.Key.Table == "office" ? OfficeRules.Field(c.Key.Field).Label : c.Key.Table=="rank" ? RankRules.Spec.Field(c.Key.Field).Label : c.Key.Table=="doctrine" ? DoctrineRules.Spec.Field(c.Key.Field).Label : PolicyRules.Field(c.Key).Label, c.Before, c.After));
            AddLog(summary);
            status.Text = summary;
            FillLists();
            if (changes.Length == 0) RefreshEditor(); else ReopenEditor();
            return true;
        }
        catch (Exception ex) { ReportError(ex); RefreshEditor(); return false; }
        finally { SetBusy(false, scanning: false); }
    }

    private async Task UndoRuleAsync()
    {
        EditorUndo entry = undoHistory[^1];
        RuleUndo undo = entry.Rule!;
        SetBusy(true, scanning: false);
        try
        {
            GameIdentity identity = game!.Value;
            RuleProfileRead current = RuleFileFor(identity).Read();
            if (current.Stamp != undo.Stamp) throw new InvalidOperationException(L.Rules.UndoMoved);
            RuleReadState fresh = await Task.Run(() => ReadRules(identity).CompatibleTables(undo.After, identity.ExeHash));
            fresh.Check(undo.After, identity.ExeHash);
            if (!fresh.MatchesChanges(undo.Changes)) throw new InvalidOperationException(L.Rules.UndoMoved);
            if (!Confirm(L.Undo.Ask(entry.Summary))) return;
            ruleSnapshot = fresh.AvailableFormation; tacticRuleSnapshot = fresh.Tactic; policyRuleSnapshot = fresh.Policy; officeRuleSnapshot = fresh.Office; rankRuleSnapshot=fresh.Rank; doctrineRuleSnapshot=fresh.Doctrine;
            ruleKept = current;
            SetBusy(false, scanning: false);
            if (await WriteRuleAsync(undo.Changes.Select(c => c with { Before = c.After, After = c.Before }).ToArray(), undo.Before, L.Undo.Undoing(entry.Summary), undoable: false))
            {
                undoHistory.Remove(entry);
                // A second Undo can still follow our own successful persistence operation.
                int at = undoHistory.FindLastIndex(h => h.Rule is not null);
                if (at >= 0 && undoHistory[at].Rule is { } previous && previous.After.SameAs(undo.Before))
                    undoHistory[at] = undoHistory[at] with { Rule = previous with { Stamp = ruleKept!.Stamp } };
            }
        }
        catch (Exception ex) { ReportError(ex); }
        finally { SetBusy(false, scanning: false); }
        UpdateControls();
    }

    private List<GameTable.Row> FormationRows()
    {
        if (ruleSnapshot is null || ruleKept?.Profile is not { } profile) return [];
        string word = formationSearch.Text.Trim();
        return ruleSnapshot.Records.Where(r => word.Length == 0 || r.Name.Contains(word, StringComparison.Ordinal) || r.Id.ToString() == word)
            .Select(r => new GameTable.Row(r.Id, [$"{r.Name} · #{r.Id}", .. FormationRules.Fields.Select(f => (object?)(long)r.Value(f)),
                FormationRules.Fields.Any(f => r.Value(f) != profile.Desired(FormationRules.Key(r.Id, f)) && r.Value(f) != profile.Default(FormationRules.Key(r.Id, f))) ? L.Rules.Conflict
                    : FormationRules.Fields.Any(f => r.Value(f) != profile.Desired(FormationRules.Key(r.Id, f))) ? L.Rules.Waiting
                    : profile.Overrides.Any(o => o.Key.Table == "formation" && o.Key.Record == r.Id) ? L.Rules.Applied : L.Rules.Unchanged]))
            .ToList();
    }

    private RuleReadState ReadRules(GameIdentity identity) => ReadAvailableRules(ruleAccess, DataIdentity(identity));

    internal static RuleReadState ReadAvailableRules(RuleGameAccess access, GameIdentity identity)
    {
        var errors = new List<string>();
        T? Read<T>(string name, Func<GameIdentity, T>? read) where T : class
        {
            if (read is null) return null;
            try { return read(identity); }
            // A table-specific validation failure must not suppress other tables. A process,
            // session, clock, file or storage race still invalidates the entire observation.
            catch (InvalidDataException error)
            {
                errors.Add($"{name} — {error.Message}");
                return null;
            }
        }
        var formation = Read("formation", access.Read);
        var tactics = Read("tactic", access.ReadTactics);
        var policies = Read("policy / policyeffect", access.ReadPolicies);
        var offices = Read("office", access.ReadOffices);
        var ranks = Read("rank", access.ReadRanks);
        var doctrines = Read("doctrine", access.ReadDoctrines);
        (ulong Root, ulong State)? world = null;
        void Check(ulong? root, ulong? state)
        {
            if (root is null || state is null) return;
            if (world is not null && world != (root.Value, state.Value)) throw new InvalidOperationException(L.Rules.Stale);
            world = (root.Value, state.Value);
        }
        Check(formation?.Root, formation?.State);
        Check(tactics?.Root, tactics?.State);
        Check(policies?.Root, policies?.State);
        Check(offices?.Root, offices?.State);
        Check(ranks?.Root, ranks?.State);
        Check(doctrines?.Root, doctrines?.State);
        if (world is null) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
        return new(formation, tactics, policies, offices, ranks, doctrines) { Unavailable = [.. errors] };
    }
    private bool RulesPending => HasRuleDraft(OpenEditor) || disconnectedEditors.Any(HasRuleDraft);
    private static bool HasRuleDraft(EditorCard? card) =>
        card is (FormationEditorCard or TacticEditorCard or PolicyEditorCard or OfficeEditorCard or PlainRuleEditorCard) && card.Pending > 0;
    private static RuleProfile AddNewBaselines(RuleProfile profile, RuleReadState state)
    {
        if (state.AvailableFormation is { } formation) profile = profile.AddFormation(formation);
        if (state.Tactic is { } tactics) profile = profile.AddTactics(tactics);
        if (state.Policy is { } policies) profile = profile.AddPolicies(policies);
        if (state.Office is { } offices) profile = profile.AddOffices(offices);
        if (state.Rank is { } ranks) profile=profile.AddPlain(ranks);
        if (state.Doctrine is { } doctrines) profile=profile.AddPlain(doctrines);
        return profile;
    }
    private async Task<bool> ApplyPolicyAsync(PolicyEditorCard card)
    {
        if (busy || ruleKept?.Profile is not { } profile || policyRuleSnapshot is null) return false;
        RuleChange[]? changes = card.Changes(out string error);
        if (changes is null) { status.Text = error; return false; }
        return await WriteRuleAsync(changes, profile.WithChanges(changes), L.Rules.Edit(policyRuleSnapshot.Record(card.Table, card.RecordId).Name));
    }
    private PlainRuleSnapshot? PlainSnapshot(string table) => table switch {"rank" => rankRuleSnapshot,"doctrine" => doctrineRuleSnapshot,_ => null};
    private async Task<bool> ApplyPlainRuleAsync(PlainRuleEditorCard card)
    {
        if (busy || ruleKept?.Profile is not { } profile || PlainSnapshot(card.Table) is not { } state) return false;
        RuleChange[]? changes=card.Changes(out string error);
        if (changes is null) {status.Text=error; return false;}
        return await WriteRuleAsync(changes,profile.WithChanges(changes),L.Rules.Edit(state.Record(card.RecordId).Name));
    }
    private async Task RestorePlainRuleAsync(PlainRuleEditorCard card)
    {
        if (busy || ruleKept?.Profile is not { } profile || PlainSnapshot(card.Table) is not { } state || card.Target is null) return;
        var record=state.Record(card.RecordId); if (!Confirm(L.Rules.RestoreAsk(record.Name))) return;
        RuleChange[] changes=state.Spec.Fields.Select(f => new RuleChange(new(card.Table,record.Id,f.Id),record.Value(f),profile.Default(new(card.Table,record.Id,f.Id)))).ToArray();
        await WriteRuleAsync(changes,profile.WithChanges(changes,true),L.Rules.Restore);
    }
    private List<GameTable.Row> PlainRuleRows(PlainRuleSnapshot? state,SearchBox search)
    {
        if (state is null || ruleKept?.Profile is not { } profile || profile.Table(state.Spec.Table) is null) return [];
        string word=search.Text.Trim();
        return state.Records.Where(r => word.Length==0 || r.Name.Contains(word,StringComparison.Ordinal) || r.Id.ToString()==word)
            .Select(r => new GameTable.Row(r.Id,[$"{r.Name} · #{r.Id}",state.Spec.Table=="rank" ? (long)r.Value(state.Spec.Field("grade")) : (long)r.Value(state.Spec.Field("effect")),
                state.Spec.Table=="rank" ? (object)(long)r.Value(state.Spec.Field("capacity")) : DoctrineCostSummary(r),
                state.Spec.Fields.Any(f => r.Value(f)!=profile.Desired(new(state.Spec.Table,r.Id,f.Id)) && r.Value(f)!=profile.Default(new(state.Spec.Table,r.Id,f.Id))) ? L.Rules.Conflict
                : state.Spec.Fields.Any(f => r.Value(f)!=profile.Desired(new(state.Spec.Table,r.Id,f.Id))) ? L.Rules.Waiting
                : profile.Overrides.Any(o => o.Key.Table==state.Spec.Table && o.Key.Record==r.Id) ? L.Rules.Applied : L.Rules.Unchanged])).ToList();
    }
    private string DoctrineCostSummary(PlainRuleRecord record)
    {
        string Cost(int slot) {
            int kind=record.Value(DoctrineRules.Spec.Field("kind"+slot)),cost=record.Value(DoctrineRules.Spec.Field("cost"+slot));
            return kind==0 ? "" : L.Rules.DoctrineCostPair(catalog.Ideologies.FirstOrDefault(n => n.Id==kind).Name ?? $"#{kind}",cost);
        }
        string result=string.Join(" · ",new[] {Cost(1),Cost(2)}.Where(s => s.Length>0));
        return result.Length==0 ? L.Terms.None : result;
    }
    private async Task<bool> ApplyOfficeAsync()
    {
        if (busy || ruleKept?.Profile is not { } profile || officeRuleSnapshot is null) return false;
        RuleChange[]? changes = officeEditor.Changes(out string error);
        if (changes is null) { status.Text = error; return false; }
        return await WriteRuleAsync(changes, profile.WithChanges(changes), L.Rules.Edit(officeRuleSnapshot.Record(officeEditor.Office).Name));
    }
    private void FollowOfficeCatalog()
    {
        if (officeRuleSnapshot is not { } offices) return;
        GameName[] names = offices.Records.Select(r => new GameName(r.Id, r.Name,
            L.Terms.GradeAndCap(r.Value(OfficeRules.Field("grade")), r.Value(OfficeRules.Field("capacity"))))).ToArray();
        if (catalog.Offices.SequenceEqual(names)) return;
        catalog = catalog with { Offices = names };
        officerEditor.FollowOffices(names);
    }
    private async Task RestoreOfficeAsync()
    {
        if (busy || ruleKept?.Profile is not { } profile || officeRuleSnapshot is null || officeEditor.Target is null) return;
        OfficeRecord record = officeRuleSnapshot.Record(officeEditor.Office);
        await RestoreRuleFieldsAsync(profile, record.Name, OfficeRules.Fields,
            field => OfficeRules.Key(record.Id, field), field => record.Value(field));
    }

    private async Task RestoreRuleFieldsAsync<T>(RuleProfile profile, string name, IEnumerable<T> fields,
        Func<T, RuleKey> keyOf, Func<T, int> read)
    {
        if (!Confirm(L.Rules.RestoreAsk(name))) return;
        var changes = fields.Select(field =>
        {
            var key = keyOf(field);
            return new RuleChange(key, read(field), profile.Default(key));
        }).ToArray();
        await WriteRuleAsync(changes, profile.WithChanges(changes, restoreDefaults: true), L.Rules.Restore);
    }
    private List<GameTable.Row> OfficeRows()
    {
        if (officeRuleSnapshot is not { } snapshot || ruleKept?.Profile is not { } profile || profile.Table("office") is null) return [];
        string word = officeSearch.Text.Trim();
        return snapshot.Records.Where(r => word.Length == 0 || r.Name.Contains(word, StringComparison.Ordinal) || r.Id.ToString() == word)
            .Select(r => new GameTable.Row(r.Id, [$"{r.Name} · #{r.Id}", (long)r.Value(OfficeRules.Field("grade")), (long)r.Value(OfficeRules.Field("capacity")),
                OfficeRules.Fields.Any(f => r.Value(f) != profile.Desired(OfficeRules.Key(r.Id, f)) && r.Value(f) != profile.Default(OfficeRules.Key(r.Id, f))) ? L.Rules.Conflict
                    : OfficeRules.Fields.Any(f => r.Value(f) != profile.Desired(OfficeRules.Key(r.Id, f))) ? L.Rules.Waiting
                    : profile.Overrides.Any(o => o.Key.Table == "office" && o.Key.Record == r.Id) ? L.Rules.Applied : L.Rules.Unchanged])).ToList();
    }
    private async Task RestorePolicyAsync(PolicyEditorCard card)
    {
        if (busy || ruleKept?.Profile is not { } profile || policyRuleSnapshot is null || card.Target is null) return;
        PolicyRecord record = policyRuleSnapshot.Record(card.Table, card.RecordId);
        if (!Confirm(L.Rules.RestoreAsk(record.Name))) return;
        RuleChange[] changes = PolicyRules.Fields(record.Table).Select(f => new RuleChange(PolicyRules.Key(record.Id, f), record.Value(f), profile.Default(PolicyRules.Key(record.Id, f)))).ToArray();
        await WriteRuleAsync(changes, profile.WithChanges(changes, restoreDefaults: true), L.Rules.Restore);
    }
    private List<GameTable.Row> PolicyRows(string table, SearchBox search)
    {
        if (policyRuleSnapshot is not { } snapshot || ruleKept?.Profile is not { } profile || profile.Table(table) is null) return [];
        string word = search.Text.Trim();
        return snapshot.Records.Where(r => r.Table == table && (word.Length == 0 || r.Name.Contains(word, StringComparison.Ordinal) || r.Id.ToString() == word))
            .Select(r => new GameTable.Row(r.Id, [ $"{r.Name} · #{r.Id}", table == "policy"
                    ? string.Join(", ", PolicyRules.Effects.Select(f => r.Value(f)).Where(id => id > 0).Select(id => snapshot.Records.FirstOrDefault(e => e.Table == "policyeffect" && e.Id == id)?.Name ?? $"#{id}"))
                    : $"{r.Value(PolicyRules.Levels[0])} → {r.Value(PolicyRules.Levels[9])}",
                PolicyRules.Fields(table).Any(f => r.Value(f) != profile.Desired(PolicyRules.Key(r.Id, f)) && r.Value(f) != profile.Default(PolicyRules.Key(r.Id, f))) ? L.Rules.Conflict
                    : PolicyRules.Fields(table).Any(f => r.Value(f) != profile.Desired(PolicyRules.Key(r.Id, f))) ? L.Rules.Waiting
                    : profile.Overrides.Any(o => o.Key.Table == table && o.Key.Record == r.Id) ? L.Rules.Applied : L.Rules.Unchanged ])).ToList();
    }
    private static RuleChange[] Reverse(RuleChange[] changes) => changes.Select(c => c with { Before = c.After, After = c.Before }).ToArray();
    private RuleReadState ApplyRules(GameIdentity identity, RuleReadState expected, RuleChange[] changes)
    {
        identity = DataIdentity(identity);
        RuleChange[] formations = changes.Where(c => c.Key.Table == "formation").ToArray(), tactics = changes.Where(c => c.Key.Table == "tactic").ToArray(),
            policies = changes.Where(c => c.Key.Table is "policy" or "policyeffect").ToArray(), offices = changes.Where(c => c.Key.Table == "office").ToArray();
        RuleChange[] ranks=changes.Where(c => c.Key.Table=="rank").ToArray();
        RuleChange[] doctrines=changes.Where(c => c.Key.Table=="doctrine").ToArray();
        if (changes.Any(c => !expected.Has(c.Key.Table)) || formations.Length + tactics.Length + policies.Length + offices.Length + ranks.Length + doctrines.Length != changes.Length) throw new InvalidOperationException(L.Rules.BadProfile);
        FormationSnapshot? writtenFormation = null; TacticSnapshot? writtenTactic = null; PolicySnapshot? writtenPolicy = null; OfficeSnapshot? writtenOffice = null;
        PlainRuleSnapshot? writtenRank=null,writtenDoctrine=null;
        try
        {
            if (formations.Length > 0 || changes.Length == 0 && expected.AvailableFormation != null) writtenFormation = ruleAccess.Apply(identity, expected.Formation, formations);
            if (tactics.Length > 0) writtenTactic = (ruleAccess.ApplyTactics ?? throw new InvalidOperationException(L.Rules.NotReady))(identity, expected.Tactic!, tactics);
            if (policies.Length > 0) writtenPolicy = (ruleAccess.ApplyPolicies ?? throw new InvalidOperationException(L.Rules.NotReady))(identity, expected.Policy!, policies);
            if (offices.Length > 0) writtenOffice = (ruleAccess.ApplyOffices ?? throw new InvalidOperationException(L.Rules.NotReady))(identity, expected.Office!, offices);
            if (ranks.Length>0) writtenRank=(ruleAccess.ApplyRanks ?? throw new InvalidOperationException(L.Rules.NotReady))(identity,expected.Rank!,ranks);
            if (doctrines.Length>0) writtenDoctrine=(ruleAccess.ApplyDoctrines ?? throw new InvalidOperationException(L.Rules.NotReady))(identity,expected.Doctrine!,doctrines);
            RuleReadState result = expected.Tactic is null && expected.Policy is null && expected.Office is null && expected.Rank is null && expected.Doctrine is null && writtenFormation is not null
                ? new(writtenFormation, null) : ReadRules(identity).SelectTables(expected.Has);
            if (!expected.SameStorage(result) || !result.MatchesChanges(changes)) throw new InvalidOperationException(L.Rules.Stale);
            return result;
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            if (writtenDoctrine is not null && doctrines.Any(c => c.Before!=c.After))
                try {ruleAccess.ApplyDoctrines!(identity,writtenDoctrine,Reverse(doctrines));} catch (Exception rollback) {errors.Add(rollback);}
            if (writtenRank is not null && ranks.Any(c => c.Before!=c.After))
                try {ruleAccess.ApplyRanks!(identity,writtenRank,Reverse(ranks));} catch (Exception rollback) {errors.Add(rollback);}
            if (writtenOffice is not null && offices.Any(c => c.Before != c.After))
                try { ruleAccess.ApplyOffices!(identity, writtenOffice, Reverse(offices)); } catch (Exception rollback) { errors.Add(rollback); }
            if (writtenPolicy is not null && policies.Any(c => c.Before != c.After))
                try { ruleAccess.ApplyPolicies!(identity, writtenPolicy, Reverse(policies)); } catch (Exception rollback) { errors.Add(rollback); }
            if (writtenTactic is not null && tactics.Any(c => c.Before != c.After))
                try { ruleAccess.ApplyTactics!(identity, writtenTactic, Reverse(tactics)); } catch (Exception rollback) { errors.Add(rollback); }
            if (writtenFormation is not null && formations.Any(c => c.Before != c.After))
                try { ruleAccess.Apply(identity, writtenFormation, Reverse(formations)); } catch (Exception rollback) { errors.Add(rollback); }
            if (errors.Count > 1) throw new AggregateException(L.Rules.RollbackFailed, errors);
            throw;
        }
    }
    private async Task<bool> ApplyTacticAsync()
    {
        if (busy || ruleKept?.Profile is not { } profile || tacticRuleSnapshot is null) return false;
        RuleChange[]? changes = tacticEditor.Changes(out string error);
        if (changes is null) { status.Text = error; return false; }
        return await WriteRuleAsync(changes, profile.WithChanges(changes), L.Rules.Edit(tacticRuleSnapshot.Record(tacticEditor.Tactic).Name));
    }
    private async Task RestoreTacticAsync()
    {
        if (busy || ruleKept?.Profile is not { } profile || tacticRuleSnapshot is null || tacticEditor.Target is null) return;
        TacticRecord record = tacticRuleSnapshot.Record(tacticEditor.Tactic);
        await RestoreRuleFieldsAsync(profile, record.Name, TacticRules.Fields,
            field => TacticRules.Key(record.Id, field), field => record.Value(field));
    }
    private List<GameTable.Row> TacticRows()
    {
        if (tacticRuleSnapshot is null || ruleKept?.Profile is not { } profile || profile.Table("tactic") is null) return [];
        string word = tacticSearch.Text.Trim();
        return tacticRuleSnapshot.Records.Where(r => word.Length == 0 || r.Name.Contains(word, StringComparison.Ordinal) || r.Id.ToString() == word)
            .Select(r => new GameTable.Row(r.Id, [$"{r.Name} · #{r.Id}", TacticRules.KindName(r.Value(TacticRules.Field("kind1"))), TacticRules.KindName(r.Value(TacticRules.Field("kind2"))),
                r.Value(TacticRules.Field("ability")) == 1 ? L.Rules.Martial : L.Rules.Intelligence,
                TacticRules.Fields.Any(f => r.Value(f) != profile.Desired(TacticRules.Key(r.Id, f)) && r.Value(f) != profile.Default(TacticRules.Key(r.Id, f))) ? L.Rules.Conflict
                    : TacticRules.Fields.Any(f => r.Value(f) != profile.Desired(TacticRules.Key(r.Id, f))) ? L.Rules.Waiting
                    : profile.Overrides.Any(o => o.Key.Table == "tactic" && o.Key.Record == r.Id) ? L.Rules.Applied : L.Rules.Unchanged])).ToList();
    }
}
