using W = System.Windows;
using WT = System.Windows.Threading;

namespace San14Tenkazu;

// [AI] in the pane: the right pane's AI view, one at a time. The trees are read from the game's folder when it first
// opens. A number changed in the window is written as any card's values are (the question, GameMemory.Apply,
// [되돌리기]) and kept in the data folder (AiAdjustments); as the game builds its trees anew from its file each time it
// starts, a connection writes the kept numbers again where the game holds the file's values.
internal sealed partial class EditorWindow
{
    private readonly AiAdjustments aiKept;
    private readonly AiExtensionSettingsFile aiExtensionKept;
    // The game may not have built its trees yet right after it started: a connection tries again every few seconds.
    private readonly WT.DispatcherTimer aiRetry = new() { Interval = TimeSpan.FromSeconds(5) };
    private AiView? aiView;
    private AiTree[]? aiTrees;
    private string aiStamp = "";
    private AiAdjustments ActiveAiAdjustments => aiStamp == AiBuildProfile.NovemberStock ? aiKept.ForNovember() : aiKept;
    private AiExtensionSettingsFile ActiveAiExtensions => aiStamp == AiBuildProfile.NovemberStock ? aiExtensionKept.ForNovember() : aiExtensionKept;

    private void WireAi()
    {
        map.AiSelected += () => _ = OpenAiAsync();
        aiRetry.Tick += async (_, _) => { if (!busy) await ReapplyAiAsync(); };
    }

    private void ReleaseAiView()
    {
        map.DetachAi();
        aiView = null;
        aiTrees = null;
        aiStamp = "";
    }

    private async Task OpenAiAsync()
    {
        if (busy || !CanOpenAi) return;
        if (aiView is not null)
        {
            aiView.ShowSettings();
            map.ShowAi(aiView);
            if (!aiView.Pending) await aiView.RereadAsync();
            return;
        }
        if (LoadAiTrees() is not { } trees) return;
        AiExtensionSettings extensions;
        try { extensions = game?.ReadOnly == true ? AiExtensionSettings.Default : ActiveAiExtensions.Load(aiStamp); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportError(ex);
            return;
        }
        var view = aiView = new AiView(trees, AiViewIdentity, WriteAiAsync, extensions, WriteAiExtensionsAsync, aiStamp, ExtensionIdentity);
        view.ExpandedChanged += _ => map.ShowAi(view);
        view.CloseClicked += map.HideAi;
        map.ShowAi(aiView);
    }

    // The game's file of trees, read once; null (and told) when it cannot be read.
    private AiTree[]? LoadAiTrees(bool quiet = false)
    {
        if (aiTrees is not null) return aiTrees;
        try
        {
            string folder = FaceLibrary.FindGameDirectory(game is { } identity ? GameMemory.ExecutablePath(identity) : null)
                ?? throw new DirectoryNotFoundException(AiTreeFile.RelativePath);
            byte[] data = File.ReadAllBytes(Path.Combine(folder, AiTreeFile.RelativePath));
            string stamp = AiTreeFile.Stamp(data);
            if (game is { } attached && (AiBuildProfile.IsNovember(attached) || AiViewIdentity() is { ScopedAi: true }) != (stamp == AiBuildProfile.NovemberStock))
                throw new InvalidDataException(L.Ai.TreeChanged);
            var parsed = AiTreeFile.Parse(data);
            _ = AiBuildProfile.Pages(stamp, parsed);
            aiStamp = stamp;
            aiTrees = parsed;
            return aiTrees;
        }
        catch (Exception ex) when (KtglArchive.IsUnreadable(ex))
        {
            if (quiet) AddLog(L.Ai.NoFile(ex.Message));
            else Tell(L.Ai.NoFile(ex.Message), W.MessageBoxImage.Warning);
            return null;
        }
    }

    // A decision's numbers, as raw values, written after the question; then the numbers changed are kept.
    private async Task<bool> WriteAiAsync(string decision, IReadOnlyList<(AiGuideValue Value, int Raw)> requests)
    {
        if (busy || game is not { } reader || aiTrees is not { } trees) return false;
        var identity = ForTrialGroup(reader, AdvancedTrial.Ai);
        if (reader.ReadOnly && !identity.HasPermit(AdvancedTrial.Ai)) return false;
        EditPlan plan;
        try
        {
            plan = await Task.Run(() =>
            {
                AiLiveTree[] live = GameMemory.ReadAiTrees(identity, trees, aiStamp);
                return GameMemory.ReadAi(identity, memory => AiEdits.Plan(memory, trees, live, L.Ai.EditLabel(decision), requests));
            });
        }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ReportError(ex);
            return false;
        }
        if (!plan.Refused && plan.Edits.Count > 0 && !ConfirmWrite(plan.Summary)) return false;
        if (game != reader || ForTrialGroup(reader, AdvancedTrial.Ai) != identity || !ReferenceEquals(aiTrees, trees)) return false;
        if (plan.Refused) { status.Text = plan.Refusal; return false; }
        bool written = plan.Edits.Count == 0 || await WriteAsync([.. plan.Edits]);
        if (written) MergeSnapshot();
        if (written) await KeepAiAsync(requests.SelectMany(r => AiEdits.Slots(trees, r.Value)));
        return written;
    }

    // The numbers the game now holds otherwise than its file, kept for the next time it starts; written are the places
    // just written, whose earlier kept numbers no longer count (AiEdits.Keep).
    private async Task KeepAiAsync(IEnumerable<AiSlot> written)
    {
        if (game is not { } identity || identity.ReadOnly || aiTrees is not { } trees) return;
        string stamp = aiStamp;
        var adjustments = ActiveAiAdjustments;
        try
        {
            (Dictionary<string, int> changed, HashSet<string> keys) = await Task.Run(() =>
            {
                AiGuideValue[] values = [.. AiBuildProfile.Values(AiBuildProfile.Pages(stamp, trees))];
                AiLiveTree[] live = GameMemory.ReadAiTrees(identity, trees, stamp);
                return (GameMemory.ReadAi(identity, memory => AiEdits.Changed(memory, trees, live, values)), AiEdits.Keys(trees, values, written));
            });
            if (game == identity && ReferenceEquals(aiTrees, trees))
                adjustments.Save(stamp, AiEdits.Keep(adjustments.Read(stamp), changed, keys));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException
            or System.ComponentModel.Win32Exception)
        {
            AddLog(L.Ai.KeepFailed(ex.Message));
        }
    }

    private void ScheduleAiRetry()
    {
        if (game is { } identity && IsActiveConnection(identity)) aiRetry.Start();
    }

    // After a connection: the kept numbers go in again where the game holds its file's values (it started over); a
    // number it holds at a third value is left and told. Tried again while the game has not built its trees yet.
    private async Task ReapplyAiAsync()
    {
        aiRetry.Stop();
        if (connectionClosed) return;
        if (aiView?.Pending == true) { ScheduleAiRetry(); return; }
        if (game is not { } identity || !GameCapabilities.Inspect(identity, GameFeature.AiTrees).CanAttempt ||
            LoadAiTrees(quiet: true) is not { } trees) return;
        Dictionary<string, int> kept = ActiveAiAdjustments.Load(aiStamp);
        await TryReapplyAiExtensionsAsync(identity, trees);
        if (kept.Count == 0 || !IsActiveConnection(identity) || !ReferenceEquals(aiTrees, trees)) return;
        EditPlan? plan;
        try { plan = await PlanAiReapplyAsync(identity, trees, kept, aiStamp); }
        catch (Exception ex) when (IsAiReadFailure(ex))
        {
            if (IsActiveConnection(identity)) ScheduleAiRetry();
            return;
        }
        if (plan is null || !IsActiveConnection(identity) || !ReferenceEquals(aiTrees, trees)) return;
        if (plan.Refused) AddLog(plan.Refusal);
        else if (plan.Edits.Count > 0) await WriteAsync([.. plan.Edits]);
    }

    private static bool IsAiReadFailure(Exception error) =>
        error is InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception;

    private async Task TryReapplyAiExtensionsAsync(GameIdentity identity, AiTree[] trees)
    {
        try { if (identity.Verified || AiBuildProfile.IsNovember(identity)) await ReapplyAiExtensionsAsync(identity, trees); }
        catch (Exception ex) when (IsAiReadFailure(ex))
        {
            AddLog(L.AiExtensions.Failed(ex.Message));
            // Startup can precede tree construction; the ordinary AI path uses the same retry timer.
            if (ex is InvalidDataException && !ex.Message.Contains(L.AiExtensions.UnsupportedTree, StringComparison.Ordinal)
                && !ex.Message.Contains(L.AiExtensions.ForeignNode, StringComparison.Ordinal)
                && !ex.Message.Contains(L.AiExtensions.InvalidSettings, StringComparison.Ordinal)) ScheduleAiRetry();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AddLog(L.AiExtensions.Failed(ex.Message)); }
    }

    private async Task<EditPlan?> PlanAiReapplyAsync(GameIdentity identity, AiTree[] trees, Dictionary<string, int> kept, string stamp)
    {
        bool Current() => IsActiveConnection(identity) && ReferenceEquals(aiTrees, trees) && aiStamp == stamp;
        if (AiBuildProfile.IsNovember(identity) && (layout is not { } found ||
            await Task.Run(() => GameMemory.ReadPace(identity, found)) != GamePace.Paused))
        {
            if (Current()) ScheduleAiRetry();
            return null;
        }
        if (!Current()) return null;
        var decided = await Task.Run(() =>
        {
            AiLiveTree[] live = GameMemory.ReadAiTrees(identity, trees, stamp);
            return GameMemory.ReadAi(identity, memory => AiEdits.Reapply(memory, trees, live, kept,
                AiBuildProfile.Values(AiBuildProfile.Pages(stamp, trees))));
        });
        if (!Current()) return null;
        foreach ((AiGuideValue value, int? now, int raw) in decided.Other)
            AddLog(L.Ai.ReapplyOther(value.Label, now is int n ? AiText.Number(value.Shown(n)) : L.AiGuide.Differs, AiText.Number(value.Shown(raw))));
        if (decided.Write.Count == 0) return null;
        EditPlan plan = await Task.Run(() =>
        {
            AiLiveTree[] live = GameMemory.ReadAiTrees(identity, trees, stamp);
            return GameMemory.ReadAi(identity, memory => AiEdits.Plan(memory, trees, live, L.Ai.EditLabel(L.Ai.Title), decided.Write));
        });
        if (!Current()) return null;
        if (!plan.Refused && plan.Edits.Count > 0) AddLog(L.Ai.ReapplyWrote(decided.Write.Count));
        return plan;
    }

    private static bool IsAi(RecordEdit edit) => edit.Kind is RecordKind.AiNode or RecordKind.AiArgs;

    private async Task<bool> WriteAiExtensionsAsync(AiExtensionSettings settings)
    {
        if (busy || layoutRecovering || ExtensionIdentity() is not { } identity || aiTrees is not { } trees || layout is not { } found ||
            !identity.Verified && !AiBuildProfile.IsNovember(identity) && !identity.HasPermit(AdvancedTrial.Extension)) return false;
        SetBusy(true, scanning: false);
        var stamp = aiStamp;
        AiExtensionSettings? before = null;
        try
        {
            before = await Task.Run(() => ReadAiExtensionSettings(identity, trees, stamp).Settings);
            AiExtensionStatus result = await Task.Run(() => ApplyAiExtensionSettings(identity, found, trees, stamp, settings));
            if (identity.Permit is null) ActiveAiExtensions.Save(stamp, settings);
            AddLog(L.AiExtensions.Applied);
            AddLog(L.AiExtensions.Counts(result.Checks, result.RecoveryPlans, result.Returns, result.Holds));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or
            InvalidDataException or System.ComponentModel.Win32Exception or RuntimeRuleRecoveryException)
        {
#if LOCAL_DEVELOPER
            if (ex is GameMemory.AdvancedPermit.SelectorRestartException && identity.DataProfile?.Scope is { } scope)
                HoldSelector(scope.Reader);
#endif
            if (before is not null && identity.Permit is null)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (ReadAiExtensionSettings(identity, trees, stamp).Settings != before)
                            ApplyAiExtensionSettings(identity, found, trees, stamp, before);
                    });
                }
                catch (Exception restore) when (restore is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
                { AddLog(L.AiExtensions.Failed(restore.Message)); }
            }
            ReportError(ex);
            return false;
        }
        finally { SetBusy(false, scanning: false); }
    }

    private async Task ReapplyAiExtensionsAsync(GameIdentity identity, AiTree[] trees)
    {
        if (layout is not { } found) return;
        var stamp = aiStamp;
        AiExtensionSettings settings = ActiveAiExtensions.Load(stamp);
        AiExtensionStatus current = await Task.Run(() => ReadAiExtensionSettings(identity, trees, stamp));
        if (!IsActiveConnection(identity) || !ReferenceEquals(aiTrees, trees) || current.Settings == settings) return;
        if (AiBuildProfile.IsNovember(identity) && await Task.Run(() => GameMemory.ReadPace(identity, found)) != GamePace.Paused)
        { ScheduleAiRetry(); return; }
        if (!IsActiveConnection(identity) || !ReferenceEquals(aiTrees, trees)) return;
        SetBusy(true, scanning: false);
        try
        {
            AiExtensionStatus result = await Task.Run(() => ApplyAiExtensionSettings(identity, found, trees, stamp, settings));
            AddLog(result.Settings.SupplyProtection ? L.AiExtensions.On : L.AiExtensions.Off);
        }
        finally { SetBusy(false, scanning: false); }
    }

    private static AiExtensionStatus ReadAiExtensionSettings(GameIdentity identity, AiTree[] trees, string stamp) =>
        AiBuildProfile.IsNovember(identity) || identity.HasPermit(AdvancedTrial.Extension) ? GameMemory.ReadNovemberAiExtensions(identity, trees, stamp) : GameMemory.ReadAiExtensions(identity, trees);

    private AiExtensionStatus ApplyAiExtensionSettings(GameIdentity identity, GameLayout layout, AiTree[] trees, string stamp, AiExtensionSettings settings) =>
        AiBuildProfile.IsNovember(identity) || identity.HasPermit(AdvancedTrial.Extension)
            ? GameMemory.ApplyNovemberAiExtensions(identity, layout, trees, stamp, settings,
                identity.Permit is null ? null : runtimeRuleFile.ReceiptPath(identity) + ".selector.dpapi")
            : GameMemory.ApplyAiExtensions(identity, trees, settings);
}
