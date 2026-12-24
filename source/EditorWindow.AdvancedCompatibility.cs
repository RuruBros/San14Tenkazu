using System.Text.Json;
using System.Text.Json.Serialization;
using T = San14Tenkazu.L.Compatibility;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private AdvancedReview? advancedReview;
    private CancellationTokenSource? advancedInspection;
    private DateTime nextAdvancedUtc;

    private static ulong PlayState(GameSnapshot? data) =>
        data?.Session is { IsPlaying: true, Entries.Length: >= 3 } session ? session.Entries[2].Address : 0;

    private void ClearAdvancedReview()
    {
        ForgetPermits();
        advancedInspection?.Cancel();
        advancedInspection = null;
        advancedReview = null;
        nextAdvancedUtc = default;
    }

    private async Task ReviewAdvancedAsync(GameIdentity identity)
    {
        if (advancedInspection is not null || !IsActiveConnection(identity) ||
            liveReads != LiveGameReads.Live || busy || refreshing || reviewingCompatibility || rulePolling ||
            layout is not { } found || snapshot?.Pace != GamePace.Paused || DateTime.UtcNow < nextAdvancedUtc ||
            (identity.Edition is null && CompatibilityReview.ReaderEdition(identity) is null)) return;
        if (advancedReview is not null) return;
        ulong play = PlayState(snapshot);
        if (play == 0) return;

        using var pending = new CancellationTokenSource();
        advancedInspection = pending;
        bool Current() => !pending.IsCancellationRequested && IsActiveConnection(identity) &&
            layout is { } current && found.SameStorage(current) && PlayState(snapshot) == play && snapshot?.Pace == GamePace.Paused;
        try
        {
            var review = await Task.Run(() => GameMemory.ReviewAdvanced(identity, found, play, pending.Token));
            if (!Current()) return;
            advancedReview = review;
            SaveAdvancedReport(identity, review);
        }
        catch (OperationCanceledException) when (pending.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!Current()) return;
            if (nextAdvancedUtc == default) AddLog(T.AdvancedRetry + " " + error.Message);
            nextAdvancedUtc = DateTime.UtcNow.AddSeconds(10);
        }
        finally
        {
            if (advancedInspection == pending) advancedInspection = null;
        }
    }

    private void SaveAdvancedReport(GameIdentity identity, AdvancedReview review) => Keep(() =>
    {
        string directory = Path.Combine(seasonStorageRoot, "compatibility", "reviews");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, identity.ExeHash + ".advanced.json");
        var report = new
        {
            identity.ExeHash, identity.ProcessId, identity.StartTimeUtc, registered = identity.Edition is not null,
            readOnlyInspection = !review.ExecutionTested, review.ReferenceId, review.Adapter, review.CheckedUtc,
            review.ExecutionTested, review.Checks
        };
        File.WriteAllText(path, JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true, Converters = { new JsonStringEnumConverter() }
        }));
    }, T.LogFailed);

    private static string LiveSummary(AdvancedVerification v)
    {
        if (v.LiveExecution == LiveCheckState.NotRun) return "";
        string execution = v.LiveExecution == LiveCheckState.Passed ? T.LivePassed : T.LiveFailed;
        string recovery = v.LiveRecovery switch
        {
            LiveCheckState.Passed => T.RecoveryPassed,
            LiveCheckState.Failed => T.RecoveryFailed,
            LiveCheckState.ReloadRequired => T.ReloadRequired,
            LiveCheckState.ReloadObserved => T.ReloadObserved,
            _ => T.RecoveryPending
        };
        return $"\n{execution} · {recovery}";
    }

    private IEnumerable<CompatibilityRow> AdvancedRows()
    {
        if (advancedReview is not { } report)
        {
            yield return new(T.Advanced, T.Awaiting, nextAdvancedUtc == default ? T.AdvancedWait : T.AdvancedRetry);
            yield break;
        }
        string hint = T.AdvancedHint;
        yield return new(T.Advanced, report.CheckedUtc.ToLocalTime().ToString("HH:mm:ss"), hint);
        foreach (var item in report.Checks)
        {
            string name = item.Command switch
            {
                GameCommand.Demo => T.CmdDemo, GameCommand.Surrender => T.CmdSurrender,
                GameCommand.GiveBase => T.CmdBase, GameCommand.OwnedItems => T.CmdItems,
                GameCommand.Alliance => T.CmdAlliance, GameCommand.Revival => T.CmdRevival,
                GameCommand.Captivity => T.CmdCaptivity, GameCommand.Independence => T.CmdIndependence,
                GameCommand.Transfer => T.CmdTransfer, GameCommand.Calendar => T.CmdCalendar,
                GameCommand.Camera => T.CmdCamera,
                _ => item.Feature switch
                {
                    GameFeature.AiTrees => item.Extension ? T.ProbeAiExtension : T.ProbeAi,
                    GameFeature.RuntimeTraits => T.ProbeTraits, GameFeature.RuntimeAbilities => T.ProbeAbilities,
                    GameFeature.TraitList => T.ProbeList, GameFeature.Seasons => T.ProbeSeason,
                    GameFeature.Environment => T.ProbeEnvironment, _ => T.Advanced
                }
            };
            string status = item.State switch
            {
                AdvancedState.Matched => T.ProbeMatch, AdvancedState.Different => T.ProbeDifferent,
                AdvancedState.Changed => T.ProbeChanged, _ => T.ProbeUnavailable
            };
            string evidence = item.Feature switch
            {
                GameFeature.GameCalls when item.Command == GameCommand.Calendar =>
                    report.Adapter == BuildAdapter.Original ? T.ClockEvidence : T.ClockCodeEvidence,
                GameFeature.GameCalls => report.Adapter == BuildAdapter.Original ? T.PrefixEvidence : T.HashEvidence,
                GameFeature.AiTrees => item.Extension ? T.ExtensionEvidence : T.TreeEvidence,
                GameFeature.RuntimeTraits or GameFeature.RuntimeAbilities => T.PatchEvidence,
                GameFeature.TraitList => T.ListEvidence,
                GameFeature.Seasons => T.SeasonEvidence,
                _ => T.EnvironmentEvidence
            };
            var trial = item.Verification.Isolation;
            string isolation = trial.State switch
            {
                IsolationState.Restored => T.IsolationRestored(trial.Completed),
                IsolationState.NotMatched => T.IsolationSkipped,
                IsolationState.MissingInput => T.IsolationMissing,
                IsolationState.Changed => T.IsolationChanged,
                IsolationState.OriginalRequired => T.IsolationActive,
                IsolationState.Failed => T.IsolationFailed,
                _ => T.IsolationUnknown
            };
            string access = item.Verification.Access switch
            {
                AdvancedAccess.RegisteredChecks => T.AdvancedRegistered,
                AdvancedAccess.SessionChecks => T.AdvancedSession,
                _ => T.AdvancedBlocked
            };
            string details = LiveSummary(item.Verification);
            yield return new(name, status, $"{evidence}\n{isolation} · {access}{details}");
        }
    }
}
