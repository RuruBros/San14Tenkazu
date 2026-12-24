#if LOCAL_DEVELOPER
using System.Text.Json;
using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private GameMemory.AdvancedPermit.VisualSession? visualSession;
    private CancellationTokenSource? visualCancellation;
    private bool retryingVisual;
    private sealed record VisualResult(bool Executed, bool OriginalRestored, bool ScreenVerified, bool SessionAccess);
    private readonly Dictionary<AdvancedTrial, VisualResult> visualResults = [];

    private string VisualSummary(GameFeature feature)
    {
        string text = "";
        foreach (var (key, result) in visualResults)
        {
            if (feature != (key == AdvancedTrial.Season ? GameFeature.Seasons : GameFeature.Environment)) continue;
            string label = key switch
            {
                AdvancedTrial.Season => L.Compatibility.ProbeSeason,
                AdvancedTrial.Rain => L.Environment.RainVisual,
                _ => L.Environment.SnowVisual
            };
            string outcome = !result.Executed ? L.Compatibility.LiveFailed :
                !result.OriginalRestored ? L.Compatibility.RecoveryPending :
                !result.ScreenVerified ? L.DeveloperUi.VisualUnconfirmed :
                result.SessionAccess ? L.Compatibility.AdvancedSession : L.DeveloperUi.RoundTripPassed;
            text += $"\n{label} · {outcome}";
        }
        return text;
    }

    private bool CanSelectTrial(AdvancedTrial kind, bool use)
    {
        if (busy || developerChanging || refreshing || HasPendingEdits || RulesPending || environmentChanging ||
            reviewingCompatibility || advancedInspection is not null || layoutRecovering || nativeCommandSuite?.Armed is not null ||
            runtimeRulesChanging || runtimeRulesChecking || rulePolling || environmentChecking || seasonStarting ||
            seasonStopping || seasonClosing || seasonDisconnecting || automaticGameChecking || compatibilityCancellation is not null ||
            developerRenderTrial is not null || developerNoticeDiagnostic is not null || visualSession is not null ||
            heldProvocationReceipt is not null || environmentMenu?.HasPendingChanges == true || aiView?.Pending == true ||
            runtimeRulesWindow?.HasPendingChanges == true ||
            environmentController is not null && environmentController.Status is not { Phase: EnvironmentPhase.Off, Restored: true } ||
            seasonController is not null && seasonController.Status is not { Phase: SeasonPhase.Off, OriginalRestored: true, Requested: false } ||
            game is not { } reader || !IsActiveConnection(reader) || layout is null || PlayState(snapshot) == 0 ||
            snapshot is not { Date: not null, Hour: >= 0 and <= 23, Pace: GamePace.Paused } ||
            !AdvancedTrialPolicy.PlayerEligible(snapshot, kind) ||
            kind == AdvancedTrial.Surrender && !CommandObservation.CompleteSurrenderWorld(layout, snapshot) ||
            AdvancedTrialPolicy.ReloadCommand(kind).HasValue &&
                (nativeCommandSuite is { AwaitingReload: true } suite && suite.Game == reader || pendingCommandReload?.Game == reader) ||
            advancedReview is not { } report || !AdvancedTrialPolicy.Ready(report, kind) ||
            !TrialFingerprint.Current(reader, kind, report))
            return false;
        if (use) return (AdvancedTrialPolicy.IsVisual(kind) || AdvancedTrialPolicy.ReloadCommand(kind).HasValue) && ForTrialGroup(reader, kind).HasPermit(kind);
        return reader.Edition?.Native == GameBuildProfiles.NovemberNative || CandidateAvailable(reader, kind);
    }

    private void UpdateRoundTripControls(DisasterTestWindow window, bool available)
    {
        window.RoundTripChoice.IsEnabled = available && visualSession is null;
        window.RoundTrip.IsEnabled = available && window.SelectedTrial is { } kind && CanSelectTrial(kind, false);
        window.UseVisual.IsEnabled = available && window.SelectedTrial is { } visual && CanSelectTrial(visual, true);
        window.StopVisual.IsEnabled = !retryingVisual && (visualCancellation is { IsCancellationRequested: false } ||
            visualCancellation is null && visualSession is { Recovered: false });
    }

    private async Task StopSelectedVisualAsync()
    {
        if (visualCancellation is { } running)
        {
            running.Cancel();
            UpdateDeveloperControls();
            return;
        }
        if (retryingVisual || visualSession is not { Recovered: false } failed) return;
        retryingVisual = true;
        UpdateDeveloperControls();
        try
        {
            await Task.Run(failed.RecoverAsync);
            visualSession = null;
            developerMenu?.AppendCompatibility(L.DeveloperUi.VisualStopped);
            developerChanging = false;
            SetBusy(false, scanning: false);
        }
        catch (Exception error)
        {
            AddLog("Visual recovery retry failed: " + error);
            developerMenu?.AppendCompatibility(L.Seasons.Unrestored);
        }
        finally { retryingVisual = false; UpdateDeveloperControls(); }
    }

    private async Task RunSelectedRoundTripAsync(DisasterTestWindow window, bool use)
    {
        if (window.SelectedTrial is not { } kind || !CanSelectTrial(kind, use) || game is not { } reader ||
            layout is not { } found || snapshot is not { } expected || advancedReview is not { } baseline) return;
        string question = use ? L.DeveloperUi.VisualUseConfirm : kind switch
        {
            AdvancedTrial.Calendar => L.DeveloperUi.CalendarRoundTripConfirm,
            AdvancedTrial.Camera => L.DeveloperUi.CameraRoundTripConfirm,
            _ => L.DeveloperUi.VisualRoundTripConfirm
        };
        if (!Confirm(question, defaultNo: true) || !CanSelectTrial(kind, use) || game != reader ||
            window.SelectedTrial != kind || layout is not { } current || !current.SameStorage(found) ||
            PlayState(snapshot) != PlayState(expected) || !ReferenceEquals(advancedReview, baseline)) return;
        developerChanging = true;
        SetBusy(true, scanning: false);
        UpdateDeveloperControls();
        try
        {
            string directory = Path.Combine(seasonStorageRoot, "compatibility");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"roundtrip-{kind}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.jsonl");
            using var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            void Record(object row) => output.WriteLine(JsonSerializer.Serialize(row));
            window.AppendCompatibility((use ? L.DeveloperUi.RoundTripUse : L.DeveloperUi.RoundTripRunning) + " " + path);
            try
            {
                if (AdvancedTrialPolicy.IsVisual(kind))
                    await CheckVisualAsync(kind, use, reader, found, expected, baseline, Record);
                else
                    await CheckAndPublishTrialAsync(kind, reader, found, expected, Record,
                        () => GameMemory.VerifyRegisteredCommand(reader, found, expected, baseline, kind, Record));
                window.AppendCompatibility(use ? L.DeveloperUi.VisualStopped : L.DeveloperUi.RoundTripPassed +
                    (reader.ReadOnly ? " " + L.DeveloperUi.RoundTripEnabled : ""));
            }
            catch (Exception error)
            {
                Record(new { stage = "failed", error = error.ToString(), visualSession?.Executed, visualSession?.Confirmed,
                    visualSession?.Recovered, visualSession?.Screen });
                throw;
            }
        }
        catch (Exception error)
        {
            window.AppendCompatibility(L.DeveloperUi.ExecutionFailed + error.Message);
            AddLog($"Round trip {kind}: {error}");
        }
        finally
        {
            visualCancellation?.Dispose();
            visualCancellation = null;
            if (visualSession is not { Recovered: false })
            {
                visualSession = null;
                developerChanging = false;
                SetBusy(false, scanning: false);
            }
            else window.AppendCompatibility(L.Seasons.Unrestored);
            UpdateDeveloperControls();
        }
    }

    private async Task CheckVisualAsync(AdvancedTrial kind, bool use, GameIdentity reader, GameLayout found,
        GameSnapshot expected, AdvancedReview baseline, Action<object> record)
    {
        var review = compatibilityReview;
        var permit = use ? advancedPermits[kind] : null;
        var previous = featureHistory;
        var run = visualSession = new(kind, seasonStorageRoot, environmentSettings,
            id => GameSeasonSources.Read(id, RecordSeason), (id, bytes) => GameSeasonScene.Read(id, bytes, RecordSeason), RecordSeason);
        var cancellation = visualCancellation = new CancellationTokenSource();
        UpdateDeveloperControls();
        GameMemory.AdvancedPermit? result = null;
        bool Matches(AdvancedCheck row) => row.Feature == (kind == AdvancedTrial.Season ? GameFeature.Seasons : GameFeature.Environment);
        try
        {
            BeginFeatureTrial(reader, kind);
            result = await Task.Run(() => run.RunAsync(reader, review, found, expected, baseline, permit, record, cancellation.Token));
            if (use)
            {
                RestoreVisualReceipt(reader, previous, run);
                return;
            }
            if (cancellation.IsCancellationRequested || !IsActiveConnection(reader) ||
                !ReferenceEquals(advancedReview, baseline) || !ReferenceEquals(compatibilityReview, review) ||
                layout is not { } current || !current.SameStorage(found) || PlayState(snapshot) != PlayState(expected) ||
                !run.Confirmed || !run.Executed || run.Screen?.Passed != true ||
                reader.ReadOnly && (result is null || review?.Scope.Matches(reader, current, snapshot?.Session) != true))
                throw new InvalidOperationException(L.Errors.StateMoved);
            if (result is not null) advancedPermits.Add(kind, result);
            SaveFeatureTrial(reader, kind, baseline, 1, result, run);
            visualResults[kind] = new(true, true, true, result is not null);
            RecordLiveResult(reader, Matches, LiveCheckState.Passed, LiveCheckState.Passed);
        }
        catch (OperationCanceledException) when (use && cancellation.IsCancellationRequested && run.Recovered)
        {
            RestoreVisualReceipt(reader, previous, run);
            record(new { stage = "visual-disabled", run.Recovered });
        }
        catch
        {
            result?.Revoke();
            if (advancedPermits.Remove(kind, out var failed)) failed.Revoke();
            if (game == reader && ReferenceEquals(advancedReview, baseline))
                visualResults[kind] = new(run.Executed, run.Confirmed, false, false);
            RecordLiveResult(reader, Matches, run.Executed ? LiveCheckState.Passed : LiveCheckState.Failed,
                run.Confirmed ? LiveCheckState.Passed : LiveCheckState.Unconfirmed);
            throw;
        }
    }
}
#endif
