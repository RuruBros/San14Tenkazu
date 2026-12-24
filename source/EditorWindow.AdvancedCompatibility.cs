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
#if LOCAL_DEVELOPER
        trialsDiscovered = false;
        visualResults.Clear();
        featureStates.Clear();
        ClearReloadAccess();
#endif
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
#if LOCAL_DEVELOPER
        ObserveReloadProcess(identity);
        var history = reloadHistory;
        var binding = compatibilityReview;
        var initial = snapshot;
        bool discover = CanDiscover(identity);
        bool recheck = history.Count > 0 && reloadStates.IsEmpty && (!identity.ReadOnly || binding is not null);
        bool features = !recheck && CanReviewFeatures(identity);
        if (advancedReview is not null && !discover && !recheck && !features) return;
#else
        if (advancedReview is not null) return;
#endif
        ulong play = PlayState(snapshot);
        if (play == 0) return;

        using var pending = new CancellationTokenSource();
        advancedInspection = pending;
        bool Current() => !pending.IsCancellationRequested && IsActiveConnection(identity) &&
            layout is { } current && found.SameStorage(current) && PlayState(snapshot) == play && snapshot?.Pace == GamePace.Paused;
        try
        {
#if LOCAL_DEVELOPER
            if (discover)
            {
                var priorFeatures = featureHistory;
                var previous = advancedReview;
                string journal = runtimeRuleFile.ReceiptPath(identity);
                var foundTrials = await Task.Run(() =>
                {
                    var live = GameMemory.ReviewAdvanced(identity, found, play, pending.Token);
                    var commands = history.Discover(seasonStorageRoot, identity, live, pending.Token);
                    var extra = priorFeatures.Discover(seasonStorageRoot, identity, live, pending.Token);
                    // A cleared receipt does not clear the retained allocation.
                    // Report a known conflict even before a new trial is selected.
                    bool restart = false;
                    if (!extra.Records.ContainsKey(AdvancedTrial.Extension) &&
                        TrialFingerprint.Current(identity, AdvancedTrial.Extension, live))
                    {
                        try { GameMemory.AdvancedPermit.InspectSelector(identity, journal); }
                        catch (GameMemory.AdvancedPermit.SelectorRestartException) { restart = true; }
                        catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
                        {
                            // This optional check cannot grant access or suppress unrelated receipts.
                            // A trial always repeats it before withdrawing evidence.
                        }
                    }
                    return (live, commands, extra, restart);
                });
                if (!Current() || !CanDiscover(identity) || reloadHistory != history || featureHistory != priorFeatures ||
                    !ReferenceEquals(compatibilityReview, binding) || !ReferenceEquals(advancedReview, previous) ||
                    snapshot is not { } current || current.Date != initial.Date || current.Hour != initial.Hour ||
                    current.PlayerForce != initial.PlayerForce || current.DemoFlag != initial.DemoFlag) return;
                (advancedReview, reloadHistory, featureHistory) = (foundTrials.live, foundTrials.commands, foundTrials.extra);
                if (foundTrials.restart) HoldSelector(identity);
                trialsDiscovered = true;
                // These are candidates only. The next paused reviews must build
                // fresh command/feature grants through their ordinary paths.
                SaveAdvancedReport(identity, foundTrials.live);
                return;
            }
            if (features)
            {
                await ReviewFeaturesAsync(identity, found, initial, binding, pending.Token, Current);
                return;
            }
            if (recheck)
            {
                var result = await Task.Run(() => GameMemory.AdvancedPermit.ReviewReloads(
                    history, identity, found, initial, binding, pending.Token));
                if (!Current() || busy || reloadHistory != history || !ReferenceEquals(binding, compatibilityReview) ||
                    snapshot is null || snapshot.Date != initial.Date || snapshot.Hour != initial.Hour ||
                    snapshot.PlayerForce != initial.PlayerForce || snapshot.DemoFlag != initial.DemoFlag)
                {
                    result.Grants.Revoke();
                    return;
                }
                PublishReloadGrants(identity, result.Report, result.Grants);
                return;
            }
#endif
            var review = await Task.Run(() => GameMemory.ReviewAdvanced(identity, found, play, pending.Token));
            if (!Current()) return;
            advancedReview = review;
            SaveAdvancedReport(identity, review);
#if LOCAL_DEVELOPER
            UpdateDeveloperControls();
#endif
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
#if LOCAL_DEVELOPER
            if (!connectionClosed) UpdateDeveloperControls();
#endif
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
#if LOCAL_DEVELOPER
            visualTrials = visualResults,
            fingerprintFailures = review.FingerprintFailures,
            featureTrials = FeatureRecord.Kinds.Select(kind => new
            {
                kind, receipt = featureHistory.Status(kind), origin = featureHistory.Records.GetValueOrDefault(kind)?.ExeHash,
                fingerprint = review.Fingerprints.GetValueOrDefault(kind),
                verifiedUtc = featureHistory.Records.GetValueOrDefault(kind)?.CheckedUtc,
                recheck = featureStates.TryGetValue(kind, out var state) ? state.ToString() : null
            }),
            reloadTrials = DisasterTestWindow.ReloadKinds.Select(kind => new
            {
                kind, origin = reloadHistory.Source(kind), receipt = reloadHistory.Status(kind),
                fingerprint = review.Fingerprints.GetValueOrDefault(kind),
                CheckedUtc = reloadHistory.Checks.GetValueOrDefault(kind)?.CheckedUtc ?? reloadHistory.SavedAt(kind),
                Evidence = reloadHistory.Checks.GetValueOrDefault(kind)?.Check.Evidence,
                Reads = reloadHistory.Checks.GetValueOrDefault(kind)?.Check.Reads,
                recheck = reloadStates.TryGetValue(kind, out var current) ? current.ToString() : null
            }),
#endif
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
#if LOCAL_DEVELOPER
        if (featureHistory.Records.Count != 0) hint = L.DeveloperUi.ReloadHistory;
#endif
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
#if LOCAL_DEVELOPER
            if (item.Command is { } command && ReloadSummary(command) is { } summary) details += "\n" + summary;
            string visuals = VisualSummary(item.Feature);
            if (visuals.Length != 0) details = visuals;
            if (game is { ReadOnly: true } reader)
            {
                if (item.Feature == GameFeature.Environment)
                {
                    if (ForTrialGroup(reader, AdvancedTrial.Rain).HasPermit(AdvancedTrial.Rain) ||
                        ForTrialGroup(reader, AdvancedTrial.Snow).HasPermit(AdvancedTrial.Snow))
                        access = L.DeveloperUi.FeatureSeparate;
                }
                else if (FeatureRecord.Kinds.Any(kind => FeatureRow(kind, item) && ForTrialGroup(reader, kind).HasPermit(kind)))
                    access = T.AdvancedSession;
            }
            details += FeatureSummary(item);
#endif
            yield return new(name, status, $"{evidence}\n{isolation} · {access}{details}");
        }
    }
}
