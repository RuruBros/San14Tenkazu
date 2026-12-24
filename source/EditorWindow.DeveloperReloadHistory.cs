#if LOCAL_DEVELOPER
using System.Collections.Immutable;
using T = San14Tenkazu.L.DeveloperUi;
using Receipt = San14Tenkazu.GameMemory.AdvancedPermit.ReceiptState;
using History = San14Tenkazu.GameMemory.AdvancedPermit.ReloadHistory;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private History reloadHistory = History.Empty;
    private ImmutableDictionary<AdvancedTrial, ReloadAvailability> reloadStates =
        ImmutableDictionary<AdvancedTrial, ReloadAvailability>.Empty;
    private readonly Dictionary<AdvancedTrial, bool> reloadFailures = [];
    private GameIdentity? reloadProcess;
    private bool trialsDiscovered;
    private bool CanDiscover(GameIdentity reader) =>
        !trialsDiscovered && reader.ReadOnly && featureHistory.For(reader) && compatibilityReview is { Scope.InspectionOnly: false } &&
        advancedPermits.Count == 0 && reloadStates.IsEmpty && CanInspectHistory();

    private static string? TransferHold(Receipt status) => status switch
    {
        Receipt.LayoutChanged => T.TransferLayout,
        Receipt.CodeChanged => T.TransferCode,
        Receipt.RulesChanged => T.TransferRules,
        Receipt.Incomplete => T.TransferMissing,
        _ => null
    };

    private static string StoredText(Receipt status) => status switch
    {
        Receipt.Previous => T.TransferPrior,
        Receipt.Stored => T.ReloadStored,
        Receipt.Rejected => T.ReloadRejected,
        Receipt.SaveFailed => T.ReloadSaveFailed,
        _ => T.ReloadNotStored
    };


    private void ObserveReloadProcess(GameIdentity? current)
    {
        if (reloadProcess == current) return;
        reloadProcess = current;
        trialsDiscovered = false;
        ObserveFeatureProcess(current);
        reloadHistory = current is { } reader && liveReads == LiveGameReads.Live
            ? History.Open(seasonStorageRoot, reader, AddLog) : History.Empty;
        reloadFailures.Clear();
        ClearReloadAccess();
    }

    private void ClearReloadAccess()
    {
        if (reloadStates.IsEmpty) return;
        foreach (var kind in reloadStates.Keys)
            if (advancedPermits.Remove(kind, out var permit)) permit.Revoke();
        reloadStates = reloadStates.Clear();
        if (advancedReview is { } report)
            advancedReview = report with { Checks = report.Checks.Select(row =>
                row.Command is not (null or GameCommand.Camera or GameCommand.Calendar) &&
                row.Verification.Access == AdvancedAccess.SessionChecks
                    ? row with { Verification = row.Verification with { Access = AdvancedAccess.Blocked } } : row).ToArray() };
    }

    private void PublishReloadGrants(GameIdentity reader, AdvancedReview fresh,
        GameMemory.AdvancedPermit.ReloadGrants grants, AdvancedTrial? completed = null)
    {
        try
        {
            if (!IsActiveConnection(reader) || layout is not { } current || snapshot is not { Pace: GamePace.Paused } data ||
                grants.History.ForProcess(reader) != grants.History || grants.States.Count != grants.History.Count)
                throw new InvalidOperationException(L.Errors.StateMoved);
            foreach (var (kind, permit) in grants.Permits)
            {
                if (!reader.ReadOnly || permit.Testing || !permit.Allows(permit.Identity, kind) ||
                    grants.States[kind] != ReloadAvailability.Ready ||
                    !ReferenceEquals(permit.Identity.DataProfile, compatibilityReview?.Profile))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                permit.RequireCurrent(permit.Identity, current, data.Session);
            }
            ClearReloadAccess();
            // Current-world rechecks do not count as a new live execution.
            // Retain unrelated observations until their own scope changes.
            var report = advancedReview is not { } prior ? fresh : prior with
            {
                Fingerprints = prior.Fingerprints.RemoveRange(grants.States.Keys)
                    .SetItems(fresh.Fingerprints.Where(pair => grants.States.ContainsKey(pair.Key))),
                FingerprintFailures = prior.FingerprintFailures.RemoveRange(grants.States.Keys)
                    .SetItems(fresh.FingerprintFailures.Where(pair => grants.States.ContainsKey(pair.Key))),
                Checks = prior.Checks.Select(old => old.Command is { } command &&
                    grants.States.Keys.Any(kind => AdvancedTrialPolicy.ReloadCommand(kind) == command)
                        ? fresh.Checks.Single(c => c.Command == command) : old).ToArray()
            };
            if (completed is { } tested)
                report = report.Observe(row => AdvancedTrialPolicy.Includes(tested, row),
                    LiveCheckState.Passed, LiveCheckState.Passed, reader.ReadOnly ? tested : null);
            reloadHistory = grants.History;
            reloadStates = grants.States;
            if (completed is { } success) reloadFailures.Remove(success);
            foreach (var (kind, permit) in grants.Permits) advancedPermits.Add(kind, permit);
            advancedReview = report with
            {
                Checks = report.Checks.Select(row => grants.Permits.Keys.Any(k => AdvancedTrialPolicy.Includes(k, row))
                    ? row with { Verification = row.Verification with { Access = AdvancedAccess.SessionChecks } } : row).ToArray()
            };
            SaveAdvancedReport(reader, advancedReview);
        }
        catch
        {
            grants.Revoke();
            ClearReloadAccess();
            throw;
        }
    }

    private bool CanClearReceipt(AdvancedTrial kind) =>
        !busy && !developerChanging && advancedInspection is null && reloadCancellation is null &&
        game is { } reader && reader == reloadProcess && IsActiveConnection(reader) &&
        (reloadHistory.Status(kind) != Receipt.None || reloadHistory.Checks.ContainsKey(kind));

    private void ClearReceipt(DisasterTestWindow window)
    {
        if (window.SelectedReload is not { } kind || !CanClearReceipt(kind)) return;
        var history = reloadHistory;
        if (!Confirm($"{window.ReloadChoice.SelectedItem}\n\n{T.ReloadClearConfirm}", defaultNo: true) ||
            history != reloadHistory || !CanClearReceipt(kind) || game is not { } reader ||
            window != developerMenu || window.SelectedReload != kind) return;
        try { history.Withdraw(seasonStorageRoot, reader, kind); }
        catch (Exception error)
        {
            AddLog($"Failed to remove command receipt for {kind}: {error.Message}");
            window.AppendCompatibility(T.ReloadClearFailed);
            return;
        }
        if (advancedPermits.Remove(kind, out var permit)) permit.Revoke();
        reloadHistory = history.Without(kind);
        reloadFailures.Remove(kind);
        reloadStates = reloadStates.Remove(kind);
        if (advancedReview is { } report)
        {
            advancedReview = report.Observe(row => AdvancedTrialPolicy.Includes(kind, row),
                LiveCheckState.NotRun, LiveCheckState.NotRun);
            SaveAdvancedReport(reader, advancedReview);
        }
        window.AppendCompatibility(T.ReloadCleared + " " + window.ReloadChoice.SelectedItem);
        UpdateDeveloperControls();
    }

    private string ReloadStatus(AdvancedTrial kind)
    {
        if (reloadFailures.ContainsKey(kind)) return T.ReloadFail;
        if (reloadHistory.Status(kind) == Receipt.Rejected) return T.ReloadRejected;
        if (TransferHold(reloadHistory.Status(kind)) is { } held) return held;
        if (reloadHistory.Status(kind) is not (Receipt.Stored or Receipt.Previous) && !reloadHistory.Checks.ContainsKey(kind)) return T.ReloadPending;
        if (game is not { } reader || layoutRecovering || PlayState(snapshot) == 0) return T.ReloadWait;
        if (snapshot?.Pace != GamePace.Paused) return T.ReloadPause;
        if (!reloadStates.TryGetValue(kind, out var state))
            return advancedInspection is not null ? T.ReloadBusy : T.ReloadWait;
        return state switch
        {
            ReloadAvailability.Ready when !reader.ReadOnly => T.ReloadRegistered,
            ReloadAvailability.Ready when !ForTrialGroup(reader, kind).HasPermit(kind) => T.ReloadWait,
            ReloadAvailability.Ready => reloadHistory.Status(kind) == Receipt.Previous ? T.TransferReady : T.ReloadGranted,
            ReloadAvailability.NeedsDemo => T.ReloadSpectator,
            ReloadAvailability.NeedsPlayer => T.ReloadPlayer,
            ReloadAvailability.NoTarget => T.ReloadNoTarget,
            ReloadAvailability.Changed => T.ReloadNotMatched,
            _ => T.ReloadUnavailable
        };
    }

    private string? ReloadSummary(GameCommand command)
    {
        foreach (var kind in DisasterTestWindow.ReloadKinds)
            if (AdvancedTrialPolicy.ReloadCommand(kind) == command &&
                (reloadHistory.Status(kind) != Receipt.None || reloadHistory.Checks.ContainsKey(kind)))
                return StoredText(reloadHistory.Status(kind)) + " · " + ReloadStatus(kind);
        return null;
    }

    private void ShowReloadOverview(DisasterTestWindow window)
    {
        var view = window.CommandOverview;
        ShowFeatureOverview(view);
        view.Count(reloadHistory.Count);
        for (int i = 0; i < DisasterTestWindow.ReloadKinds.Length; ++i)
        {
            var kind = DisasterTestWindow.ReloadKinds[i];
            var disk = reloadHistory.Status(kind);
            bool passed = disk is Receipt.Stored or Receipt.Previous || reloadHistory.Checks.ContainsKey(kind);
            bool failed = reloadFailures.TryGetValue(kind, out bool executed);
            bool running = reloadCancellation is not null && window.SelectedReload == kind;
            var active = running ? advancedReview?.Checks.SingleOrDefault(c => AdvancedTrialPolicy.Includes(kind, c)) : null;
            string execution = passed || executed || active?.Verification.LiveExecution == LiveCheckState.Passed
                ? T.ReloadPass : failed ? T.ReloadFail : running ? T.ReloadBusy : T.ReloadPending;
            string recovery = passed ? T.ReloadPass : failed ? T.ReloadFail : running ? T.ReloadBusy : T.ReloadPending;
            string saved = StoredText(disk);
            view.Show(i, execution, recovery, running ? T.ReloadBusy : ReloadStatus(kind));
            view.Stored(i, running ? T.ReloadBusy : saved, running ? null : reloadHistory.SavedAt(kind),
                running ? null : reloadHistory.Source(kind), disk == Receipt.Previous);
        }
    }
}
#endif
