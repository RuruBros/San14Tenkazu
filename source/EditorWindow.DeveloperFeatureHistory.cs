#if LOCAL_DEVELOPER
using T = San14Tenkazu.L.DeveloperUi;
using Receipt = San14Tenkazu.GameMemory.AdvancedPermit.ReceiptState;
using Features = San14Tenkazu.GameMemory.AdvancedPermit.FeatureHistory;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private Features featureHistory = Features.Empty;
    private readonly Dictionary<AdvancedTrial, ReloadAvailability> featureStates = [];

    private void ObserveFeatureProcess(GameIdentity? current)
    {
        featureStates.Clear();
        featureHistory = current is { } reader && liveReads == LiveGameReads.Live
            ? Features.Open(seasonStorageRoot, reader, AddLog) : Features.Empty;
    }

    private void BeginFeatureTrial(GameIdentity reader, AdvancedTrial kind)
    {
        ObserveReloadProcess(reader);
        if (featureHistory.For(reader))
            featureHistory = featureHistory.Withdraw(seasonStorageRoot, reader, kind);
        featureStates.Remove(kind);
    }

    private void SaveFeatureTrial(GameIdentity reader, AdvancedTrial kind, AdvancedReview? baseline, int count,
        GameMemory.AdvancedPermit? issued, GameMemory.AdvancedPermit.VisualSession? visual,
        AdvancedReview? registeredConfirmation = null)
    {
        if (game != reader || !featureHistory.For(reader)) return;
        featureHistory = featureHistory.Save(seasonStorageRoot, reader, kind, baseline, count, issued, visual, AddLog, registeredConfirmation);
        featureStates[kind] = ReloadAvailability.Ready;
    }

    private void RestoreVisualReceipt(GameIdentity reader, Features previous, GameMemory.AdvancedPermit.VisualSession run)
    {
        if (!run.Recovered || !IsActiveConnection(reader) || !previous.For(reader) ||
            !ForTrialGroup(reader, run.Kind).HasPermit(run.Kind)) return;
        featureHistory = previous.RestoreAfterUse(seasonStorageRoot, reader, run, AddLog);
        if (previous.Status(run.Kind) == Receipt.Previous && featureHistory.Status(run.Kind) != Receipt.Previous)
        {
            if (advancedPermits.Remove(run.Kind, out var failed)) failed.Revoke();
            featureStates[run.Kind] = ReloadAvailability.Changed;
            visualResults.Remove(run.Kind);
            return;
        }
        featureStates[run.Kind] = ReloadAvailability.Ready;
    }

    private bool CanReviewFeatures(GameIdentity reader) =>
        featureHistory.For(reader) && featureHistory.Records.Keys.Any(k => !featureStates.ContainsKey(k)) &&
        snapshot is { ActivePlayer: not null, Pace: GamePace.Paused } && (!reader.ReadOnly || compatibilityReview is not null) && CanInspectHistory();

    private bool CanInspectHistory() =>
        !busy && !layoutRecovering && !reviewingCompatibility && !HasPendingEdits && !developerChanging &&
        !seasonStarting && !seasonStopping && !seasonClosing && !seasonDisconnecting && !environmentChanging &&
        !runtimeRulesChanging && runtimeRulesWindow?.HasPendingChanges != true && aiView?.Pending != true &&
        visualSession is null && reloadCancellation is null && developerRenderTrial is null && developerNoticeDiagnostic is null;

    private async Task ReviewFeaturesAsync(GameIdentity reader, GameLayout found, GameSnapshot initial,
        CompatibilityReview? binding, CancellationToken token, Func<bool> current)
    {
        var history = featureHistory;
        var baseline = advancedReview;
        string Resources()
        {
            token.ThrowIfCancellationRequested();
            var materials = GameSeasonSources.Read(reader);
            token.ThrowIfCancellationRequested();
            var scene = GameSeasonScene.Read(reader, materials);
            token.ThrowIfCancellationRequested();
            return FeatureRecord.ResourceHash(materials, scene);
        }
        string journal = runtimeRuleFile.ReceiptPath(reader);
        var results = await Task.Run(() => GameMemory.AdvancedPermit.ReviewFeatures(
            history, reader, found, initial, binding, Resources, token, seasonStorageRoot, journal));
        var added = new List<AdvancedTrial>();
        try
        {
            if (!current() || history != featureHistory || !CanReviewFeatures(reader) ||
                !ReferenceEquals(binding, compatibilityReview) || !ReferenceEquals(advancedReview, baseline) ||
                layout is not { } layoutNow || snapshot is not { } data || data.Date != initial.Date ||
                data.Hour != initial.Hour || !data.SamePlayerAs(initial))
            {
                results.Revoke();
                return;
            }
            foreach (var (kind, permit) in results.Permits)
            {
                if (!reader.ReadOnly || permit.Testing || !permit.Allows(permit.Identity, kind) ||
                    !ReferenceEquals(permit.Identity.DataProfile, binding?.Profile) ||
                    !history.Records.ContainsKey(kind) || results.States[kind] != ReloadAvailability.Ready)
                    throw new InvalidOperationException(L.Errors.StateMoved);
                permit.RequireCurrent(permit.Identity, layoutNow, data.Session);
            }
            foreach (var (kind, permit) in results.Permits)
            {
                if (featureStates.ContainsKey(kind) || advancedPermits.ContainsKey(kind)) { permit.Revoke(); continue; }
                advancedPermits.Add(kind, permit);
                added.Add(kind);
            }
            if (added.Contains(AdvancedTrial.Runtime) && runtimeRulesWindow is { } window)
            {
                window.SetOffline(false);
                window.ShowSettings(RuntimeRuleSettings.Original);
                window.SessionOnly = true;
            }
            if (added.Any(k => k is AdvancedTrial.Ai or AdvancedTrial.Extension)) ReleaseAiView();
            foreach (var (kind, state) in results.States) featureStates.TryAdd(kind, state);
            foreach (string message in results.Diagnostics) AddLog(message);
            // Preserve command observations and the distinction between an
            // old live trial and the current process's read-only inspection.
            advancedReview = baseline is null ? results.Report : results.Report with
            {
                Fingerprints = baseline.Fingerprints.RemoveRange(results.States.Keys)
                    .SetItems(results.Report.Fingerprints.Where(pair => results.States.ContainsKey(pair.Key))),
                FingerprintFailures = baseline.FingerprintFailures.RemoveRange(results.States.Keys)
                    .SetItems(results.Report.FingerprintFailures.Where(pair => results.States.ContainsKey(pair.Key))),
                Checks = results.Report.Checks.Select(row =>
                    results.States.Keys.Any(k => AdvancedTrialPolicy.Includes(k, row)) ? row :
                    baseline.Checks.Single(c => c.Feature == row.Feature && c.Command == row.Command &&
                        c.Extension == row.Extension)).ToArray()
            };
            SaveAdvancedReport(reader, advancedReview);
            UpdateControls();
        }
        catch
        {
            results.Revoke();
            foreach (var kind in added) { advancedPermits.Remove(kind); featureStates.Remove(kind); }
            throw;
        }
    }

    private bool CanRestoreOwned(AdvancedTrial kind) =>
        kind is AdvancedTrial.Runtime or AdvancedTrial.Extension && CanInspectHistory() &&
        !refreshing && !rulePolling && !runtimeRulesChecking && !automaticGameChecking &&
        heldProvocationReceipt is null && advancedInspection is null && compatibilityCancellation is null &&
        environmentMenu?.HasPendingChanges != true &&
        game is { ReadOnly: true } reader && IsActiveConnection(reader) &&
        snapshot is { Pace: GamePace.Paused, PlayerForce: > 0 } && layout is { } found &&
        compatibilityReview is { Scope.InspectionOnly: false } review && review.Scope.Matches(reader, found, snapshot.Session) &&
        GameMemory.AdvancedPermit.PendingRecovery(reader, kind, runtimeRuleFile.ReceiptPath(reader));

    private async Task RestoreOwnedAsync(DisasterTestWindow window, AdvancedTrial kind)
    {
        if (!CanRestoreOwned(kind) || game is not { } reader || layout is not { } found ||
            compatibilityReview is not { } review) return;
        string label = T.FeatureNames.Split('|')[FeatureRecord.Kinds.IndexOf(kind)];
        if (!Confirm(label + "\n\n" + T.RecoverConfirm, defaultNo: true) || !CanRestoreOwned(kind) ||
            window != developerMenu || game != reader || review != compatibilityReview) return;
        developerChanging = true;
        SetBusy(true, scanning: false);
        try
        {
            var journal = runtimeRuleFile.ReceiptPath(reader);
            await Task.Run(() => GameMemory.AdvancedPermit.RestoreOwned(reader, review, found, kind, journal));
            if (game != reader || review != compatibilityReview) return;
            ClearCompatibility();
            if (kind == AdvancedTrial.Extension) ReleaseAiView();
            else runtimeRulesWindow?.ShowSettings(null, preserveSelection: true);
            window.AppendCompatibility(label + " · " + T.RecoverDone);
        }
        catch (Exception error)
        {
            AddLog($"Manual recovery failed for {kind}: {error}");
            window.AppendCompatibility(T.RecoverFailed + " " + error.Message);
        }
        finally
        {
            developerChanging = false;
            SetBusy(false, scanning: false);
            UpdateDeveloperControls();
        }
    }

    private bool CanClearFeature(AdvancedTrial kind) =>
        !busy && !developerChanging && !layoutRecovering && !HasPendingEdits && !runtimeRulesChanging &&
        aiView?.Pending != true && runtimeRulesWindow?.HasPendingChanges != true &&
        advancedInspection is null && reloadCancellation is null && visualSession is null &&
        game is { } reader && featureHistory.For(reader) && IsActiveConnection(reader) &&
        (featureHistory.Status(kind) != Receipt.None || featureStates.ContainsKey(kind) || advancedPermits.ContainsKey(kind));

    private async Task ClearFeatureReceiptAsync(DisasterTestWindow window, int index)
    {
        var kind = FeatureRecord.Kinds[index];
        string label = T.FeatureNames.Split('|')[index];
        var history = featureHistory;
        if (!CanClearFeature(kind) || !Confirm($"{label}\n\n{T.FeatureClearConfirm}", defaultNo: true) ||
            history != featureHistory || game is not { } reader || developerMenu != window || !CanClearFeature(kind)) return;
        try
        {
            // Retain the ability to restore an installed selector or patch.
            if (reader.ReadOnly && advancedPermits.ContainsKey(kind) &&
                kind is AdvancedTrial.Runtime or AdvancedTrial.Extension)
            {
                if (layout is not { } found || snapshot?.Pace != GamePace.Paused)
                {
                    window.AppendCompatibility(T.ReloadPause);
                    return;
                }
                ulong play = PlayState(snapshot);
                var report = await Task.Run(() => GameMemory.ReviewAdvanced(reader, found, play, CancellationToken.None));
                if (!AdvancedTrialPolicy.Ready(report, kind))
                {
                    window.AppendCompatibility(T.FeatureClearActive);
                    return;
                }
                if (history != featureHistory || !CanClearFeature(kind) || developerMenu != window ||
                    game != reader || layout is not { } live || !live.SameStorage(found) || PlayState(snapshot) != play) return;
            }
            featureHistory = history.Withdraw(seasonStorageRoot, reader, kind);
        }
        catch (Exception error)
        {
            AddLog($"Failed to remove feature receipt for {kind}: {error.Message}");
            window.AppendCompatibility(T.ReloadClearFailed);
            return;
        }
        if (advancedPermits.Remove(kind, out var permit)) permit.Revoke();
        featureStates.Remove(kind);
        visualResults.Remove(kind);
        if (kind is AdvancedTrial.Ai or AdvancedTrial.Extension && reader.ReadOnly) ReleaseAiView();
        if (kind == AdvancedTrial.Runtime && reader.ReadOnly)
            runtimeRulesWindow?.ShowSettings(null, preserveSelection: true);
        if (advancedReview is { } reportNow)
        {
            advancedReview = reportNow.Observe(row => FeatureRow(kind, row), LiveCheckState.NotRun, LiveCheckState.NotRun);
            SaveAdvancedReport(reader, advancedReview);
        }
        window.AppendCompatibility(T.FeatureCleared + " " + label);
        UpdateControls();
        UpdateDeveloperControls();
    }

    private static bool FeatureRow(AdvancedTrial kind, AdvancedCheck row) =>
        kind is AdvancedTrial.Rain or AdvancedTrial.Snow
            ? row.Feature == GameFeature.Environment : AdvancedTrialPolicy.Includes(kind, row);

    private bool SelectorRestartRequired => featureStates.GetValueOrDefault(AdvancedTrial.Extension) == ReloadAvailability.RestartRequired;

    private void HoldSelector(GameIdentity reader)
    {
        if (game != reader) return;
        if (advancedPermits.Remove(AdvancedTrial.Extension, out var permit)) permit.Revoke();
        featureStates[AdvancedTrial.Extension] = ReloadAvailability.RestartRequired;
        UpdateDeveloperControls();
    }

    private string FeatureStatus(AdvancedTrial kind)
    {
        if (kind == AdvancedTrial.Extension && SelectorRestartRequired) return T.SelectorRestart;
        if (TransferHold(featureHistory.Status(kind)) is { } held) return held;
        if (featureHistory.Status(kind) == Receipt.Rejected) return T.ReloadRejected;
        if (featureHistory.Status(kind) == Receipt.None && !featureStates.ContainsKey(kind)) return T.ReloadPending;
        if (game is not { } reader || layoutRecovering || PlayState(snapshot) == 0) return T.ReloadWait;
        if (snapshot?.Pace != GamePace.Paused) return T.ReloadPause;
        if (snapshot.ActivePlayer is null) return T.ReloadPlayer;
        if (!featureStates.TryGetValue(kind, out var state))
            return advancedInspection is not null ? T.ReloadBusy : T.ReloadWait;
        if (state == ReloadAvailability.Changed) return T.ReloadNotMatched;
        if (state != ReloadAvailability.Ready) return T.ReloadUnavailable;
        if (!reader.ReadOnly) return T.ReloadRegistered;
        if (!ForTrialGroup(reader, kind).HasPermit(kind)) return T.ReloadWait;
        return featureHistory.Status(kind) == Receipt.Previous ? T.TransferReady : T.ReloadGranted;
    }

    private string FeatureSummary(AdvancedCheck row)
    {
        var names = T.FeatureNames.Split('|');
        return string.Concat(FeatureRecord.Kinds.Select((kind, i) =>
            FeatureRow(kind, row) && featureHistory.Status(kind) != Receipt.None
                ? $"\n{names[i]} · {StoredText(featureHistory.Status(kind))} · {FeatureStatus(kind)}" : ""));
    }

    private void ShowFeatureOverview(ReloadOverview view)
    {
        view.EnableRecovery(AdvancedTrial.Runtime, CanRestoreOwned(AdvancedTrial.Runtime));
        view.EnableRecovery(AdvancedTrial.Extension, CanRestoreOwned(AdvancedTrial.Extension));
        int offset = DisasterTestWindow.ReloadKinds.Length;
        for (int i = 0; i < offset; i++) view.EnableClear(i, CanClearReceipt(DisasterTestWindow.ReloadKinds[i]));
        int verified = 0;
        for (int i = 0; i < FeatureRecord.Kinds.Length; i++)
        {
            var kind = FeatureRecord.Kinds[i];
            var receipt = featureHistory.Status(kind);
            bool passed = receipt is Receipt.Stored or Receipt.Previous || featureStates.GetValueOrDefault(kind, ReloadAvailability.Unavailable)
                == ReloadAvailability.Ready;
            if (passed) ++verified;
            bool failed = AdvancedTrialPolicy.IsVisual(kind)
                ? visualResults.TryGetValue(kind, out var result) && !result.ScreenVerified
                : advancedReview?.Checks.Any(row => FeatureRow(kind, row) &&
                    row.Verification.LiveExecution == LiveCheckState.Failed) == true;
            string trial = passed ? T.ReloadPass : failed ? T.ReloadFail : T.ReloadPending;
            view.Show(offset + i, trial, trial, FeatureStatus(kind));
            var entry = featureHistory.Records.GetValueOrDefault(kind);
            view.Stored(offset + i, StoredText(receipt), entry?.CheckedUtc, entry?.ExeHash, receipt == Receipt.Previous);
            view.EnableClear(offset + i, CanClearFeature(kind));
        }
        view.CountFeatures(verified);
    }
}
#endif
