namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private readonly PlateButton runtimeRulesButton = new(L.GameSettingsUi.RuntimeMenu) { ToolTip = L.GameSettingsUi.RuntimeMenuTip };
    private RuntimeRulesWindow? runtimeRulesWindow;
    private bool runtimeRulesChanging;
    private bool runtimeRulesChecking;
    private readonly RuntimeRulePreferenceFile runtimeRuleFile;
    private readonly RuntimeRuleGameAccess runtimeRuleAccess;
    private GameIdentity? runtimeRuleFailure;
    private string runtimeRuleNotice = "";
    private GameIdentity? runtimeRulesIdentity;
    private PlateButton BuildRuntimeRulesMenu()
    {
        runtimeRulesButton.Click += async () =>
        {
            if (runtimeRulesWindow is { } existing) { existing.Activate(); return; }
            if (busy || automaticGameChecking) return;
            try
            {
                var identity = game;
                var connected = identity is { } id ? ForTrialGroup(id, AdvancedTrial.Runtime) : (GameIdentity?)null;
                var state = connected is { } authorized && RuntimeRuleBuildProfile.Supports(authorized)
                    ? await Task.Run(() => runtimeRuleAccess.Read(authorized)) : null;
                if (game != identity || busy || identity is { } reader && connected != ForTrialGroup(reader, AdvancedTrial.Runtime)) return;
                string build = identity?.ExeHash ?? gamePreparationAccess.Build();
                var window = new RuntimeRulesWindow(state, offline: identity is null) { Owner = this, TargetBuild = build };
                window.SessionOnly = connected?.Permit is not null;
                var preference = window.SessionOnly ? null : runtimeRuleFile.ForBuild(build).Read();
                if (preference is not null) { preference.CheckBuild(build); window.ShowSaved(preference, select: true); }
                runtimeRulesWindow = window;
                runtimeRulesIdentity = identity;
                window.Apply.Click += async () => await ChangeRuntimeRules(window, window.Selection);
                window.Restore.Click += async () => await ChangeRuntimeRules(window, RuntimeRuleSettings.Original);
                window.Import.Click += () => { if (game is { } current && RuntimeRuleBuildProfile.Supports(current)) ImportRuntimeSettings(window, current); };
                window.Closing += (_, e) => { if (busy) e.Cancel = true; };
                window.Closed += (_, _) => runtimeRulesWindow = null;
                window.Show();
            }
            catch (Exception error) { ReportError(error); }
        };
        return runtimeRulesButton;
    }

    private async Task ChangeRuntimeRules(RuntimeRulesWindow window, RuntimeRuleSettings settings)
    {
        if (busy || refreshing || runtimeRulesChecking || automaticGameChecking) return;
        if (game is null && runtimeRulesIdentity is null)
        {
            try
            {
                var saved = new RuntimeRulePreference(1, window.TargetBuild, settings, window.ConvertProgress.IsChecked == true);
                saved.CheckBuild(gamePreparationAccess.Build());
                runtimeRuleFile.ForBuild(saved.Build).Save(saved); window.ShowSaved(saved, select: true);
                automaticGameFailure = null;
                window.Status.Text = L.AutomaticSettings.Saved; AddLog(window.Status.Text);
            }
            catch (Exception error) { window.Status.Text = error.Message; ReportError(error); }
            return;
        }
        if (game is not { } identity || !CanOpenRuntime(identity) || layout is null) return;
        if (runtimeRulesIdentity != identity) { window.Status.Text = L.GameSettingsUi.ConnectionChanged; return; }
        if (HasPendingEdits) { window.Status.Text = L.GameSettingsUi.PendingEdits; return; }
        if (identity.ReadOnly)
        {
            await ChangeSessionRuntimeRules(window, ForTrialGroup(identity, AdvancedTrial.Runtime), layout, settings);
            return;
        }
        bool convert = window.ConvertProgress.IsChecked == true;
        var preferences = runtimeRuleFile.For(identity);
        runtimeRulesChanging = true; ++ruleRevision; SetBusy(true, scanning: false); window.SetBusy(true);
        try
        {
            RuntimeRuleBuildProfile.RequireSettings(identity, settings);
            using var importedGuard = window.ImportedSource?.Guard();
            window.ImportedSource?.Archive(Path.Combine(Path.GetDirectoryName(preferences.PathName)!, "settings-history"));
            var preference = new RuntimeRulePreference(1, identity.ExeHash, settings, convert);
            preferences.Save(preference,preservePrevious:window.ImportedSource is not null,expectedStamp:window.ImportedSource is not null?window.ImportTargetStamp:null);
            window.ImportedSource=null; window.ImportTargetStamp=null; window.ShowSaved(preference);
            runtimeRuleFailure = null; runtimeRuleNotice = "";
            string receipt = preferences.ReceiptPath(identity);
            if (await Task.Run(() => runtimeRuleAccess.Pace(identity, layout!)) != GamePace.Paused)
            { window.Status.Text = L.GameSettingsUi.SavedWaitingForPause; AddLog(window.Status.Text); return; }
            var result = await Task.Run(() => runtimeRuleAccess.Apply(identity, settings, receipt, convert, false));
            FollowRuntimeRuleResult(result);
            window.ShowSettings(result.Snapshot.RuntimeRules);
            window.Status.Text = L.GameSettingsUi.SavedAndApplied($"{result.Converted}", $"{receipt}");
            AddLog(L.GameSettingsUi.AppliedLog($"{settings.Slots}", $"{(settings.TraitList9 ? 9 : 5)}", $"{settings.Abilities}", $"{result.Converted}"));
            foreach (string line in RestoreNotices(result)) { window.Status.Text += " " + line; AddLog(line); }
        }
        catch (Exception error) { runtimeRuleFailure = identity; window.Status.Text = error.Message; ReportError(error); }
        finally { runtimeRulesChanging = false; SetBusy(false, scanning: false); window.SetBusy(false); }
    }

    private async Task ChangeSessionRuntimeRules(RuntimeRulesWindow window, GameIdentity id, GameLayout found, RuntimeRuleSettings settings)
    {
        if (!window.SessionOnly || !id.HasPermit(AdvancedTrial.Runtime)) return;
        runtimeRulesChanging = true;
        ++ruleRevision;
        SetBusy(true, scanning: false);
        window.SetBusy(true);
        try
        {
            RuntimeRuleBuildProfile.RequireSettings(id, settings);
            if (await Task.Run(() => runtimeRuleAccess.Pace(id, found)) != GamePace.Paused)
                throw new InvalidOperationException(L.Connection.EditPauseRequired);
            string receipt = runtimeRuleFile.ReceiptPath(id);
            var result = await Task.Run(() => runtimeRuleAccess.Apply(id, settings, receipt, false, false));
            id.Permit!.RequireCurrent(id, result.Layout, result.Snapshot.Session);
            if (result.Snapshot.RuntimeRules != settings) throw new InvalidOperationException(L.RuntimeErrors.TraitRuleStateChanged);
            FollowRuntimeRuleResult(result);
            window.ShowSettings(settings);
            window.Status.Text = L.Compatibility.LiveRuntime;
            AddLog(L.Compatibility.AdvancedSession + " " + receipt + ".runtime.dpapi");
        }
        catch (Exception error)
        {
            window.Status.Text = error.Message;
            ReportError(error);
        }
        finally
        {
            runtimeRulesChanging = false;
            SetBusy(false, scanning: false);
            window.SetBusy(false);
        }
    }

    private static IEnumerable<string> RestoreNotices(RuntimeRuleApplyResult result)
    {
        if (result.Restored > 0) yield return L.GameSettingsUi.AbilitiesRestored($"{result.Restored}");
        if (result.TraitsRestored > 0) yield return L.GameSettingsUi.TraitsRestored($"{result.SaveName}", $"{result.TraitsRestored}");
    }

    private void FollowRuntimeRuleResult(RuntimeRuleApplyResult result)
    {
        layout = result.Layout; snapshot = result.Snapshot;
        // Earlier officer edits may belong to a different growth curve or trait slot count.
        undoHistory.RemoveAll(h => h.Edits.Any(e => e.Changes.Any(c => OfficerFields.Abilities.Contains(c.Field) ||
            OfficerFields.IsExperience(c.Field) || OfficerFields.Personalities.Contains(c.Field))));
        map.SetSnapshot(snapshot); FillLists(); ReopenEditor();
    }

    private void ShowRuntimeRuleNotice(GameIdentity identity, string text)
    {
        if (runtimeRuleNotice != text) { runtimeRuleNotice = text; AddLog(text); }
        if (runtimeRulesWindow is { } window && runtimeRulesIdentity == identity) window.Status.Text = text;
    }

    private async Task<RuntimeRulePreference?> PendingRuntimeRuleChangeAsync(GameIdentity identity, GameLayout currentLayout,
        RuntimeRulePreferenceFile preferences, Func<bool> isCurrent)
    {
        var current = await Task.Run(() => runtimeRuleAccess.Read(identity));
        if (!isCurrent()) return null;
        var preference = preferences.Read();
        if (preference is null)
        {
            preference = preferences.AdoptCommitted(identity, current);
            if (preference is null) return null;
            ShowRuntimeRuleNotice(identity, L.GameSettingsUi.AdoptedCurrentRules);
        }
        preference.CheckBuild(identity.ExeHash);
        RuntimeRuleBuildProfile.RequireSettings(identity, preference.Settings);
        if (current is null)
        {
            ShowRuntimeRuleNotice(identity, L.GameSettingsUi.UnknownRulesDeferred);
            return null;
        }
        if (current != preference.Settings) return preference;

        // A load can reuse storage. Check officer data even when the patch bytes match.
        // Skip the slower pause check when both the settings and the data already agree.
        if (current.Growth || current.Traits9 || current.Expanded)
        {
            bool changed = await Task.Run(() => runtimeRuleAccess.NeedsExperienceReapply?.Invoke(
                identity, currentLayout, current, preferences.ReceiptPath(identity)) ?? false);
            if (!isCurrent() || preferences.Read() != preference) return null;
            if (changed) return preference;
        }
        if (runtimeRulesWindow is { } same && runtimeRulesIdentity == identity)
        {
            same.ShowSettings(current);
            same.ShowSaved(preference);
        }
        runtimeRuleNotice = "";
        return null;
    }

    private async Task ReapplyRuntimeRulesAsync(bool retry = false)
    {
        if (busy || refreshing || runtimeRulesChecking || runtimeRulesChanging || game is not { } identity ||
            !IsActiveConnection(identity) || !RuntimeRuleBuildProfile.Supports(identity) || layout is null) return;
        var preferences = runtimeRuleFile.For(identity);
        if (retry) runtimeRuleFailure = null;
        if (runtimeRuleFailure == identity) return;
        var observed = snapshot;
        var currentLayout = layout;
        bool Current() => !busy && !refreshing && IsActiveConnection(identity) && ReferenceEquals(snapshot, observed)
            && !HasPendingEdits && !RulesPending && runtimeRulesWindow?.HasPendingChanges != true;
        if (!Current()) return;
        bool writing = false;
        runtimeRulesChecking = true;
        try
        {
            var preference = await PendingRuntimeRuleChangeAsync(identity, currentLayout, preferences, Current);
            if (preference is null || !Current()) return;
            // Something is left to write: the paused transaction needs the clock confirmed still.
            var pace = await Task.Run(() => runtimeRuleAccess.Pace(identity, currentLayout));
            if (!Current()) return;
            if (preferences.Read() != preference) return;
            if (pace != GamePace.Paused) { ShowRuntimeRuleNotice(identity, L.GameSettingsUi.WaitingForPause); return; }
            writing = true; runtimeRulesChanging = true; ++ruleRevision; SetBusy(true, scanning: false); runtimeRulesWindow?.SetBusy(true);
            var result = await Task.Run(() => runtimeRuleAccess.Apply(identity, preference.Settings, preferences.ReceiptPath(identity), preference.ConvertExperience, true));
            if (!IsActiveConnection(identity)) return;
            FollowRuntimeRuleResult(result);
            if (runtimeRulesWindow is { } applied && runtimeRulesIdentity == identity)
            { applied.ShowSettings(result.Snapshot.RuntimeRules); applied.ShowSaved(preference); }
            ShowRuntimeRuleNotice(identity, string.Join(" ", new[] { L.GameSettingsUi.Reapplied($"{result.Converted}") }.Concat(RestoreNotices(result))));
        }
        catch (Exception error)
        {
            if (!IsActiveConnection(identity)) return;
            runtimeRuleFailure = identity;
            ShowRuntimeRuleNotice(identity, L.GameSettingsUi.AutomaticApplyFailed + error.Message + L.GameSettingsUi.RetryAfterRefresh);
        }
        finally
        {
            runtimeRulesChecking = false;
            if (writing) { runtimeRulesChanging = false; SetBusy(false, scanning: false); runtimeRulesWindow?.SetBusy(false); }
#if LOCAL_DEVELOPER
            UpdateDeveloperControls();
#endif
        }
    }
}
