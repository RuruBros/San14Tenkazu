#if LOCAL_DEVELOPER
using System.Text.Json;
using T = San14Tenkazu.L.DeveloperUi;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private CancellationTokenSource? reloadCancellation;

    private void StopReload()
    {
        reloadCancellation?.Cancel();
        UpdateDeveloperControls();
    }

    private void UpdateReloadControls(DisasterTestWindow window, bool available)
    {
        ShowReloadOverview(window);
        window.ReloadChoice.IsEnabled = available;
        window.ReloadClear.IsEnabled = available && window.SelectedReload is { } clear && CanClearReceipt(clear);
        window.ReloadTest.IsEnabled = available && window.SelectedReload is { } trial && CanSelectTrial(trial, false);
        window.ReloadUse.IsEnabled = available && window.SelectedReload is { } use && CanSelectTrial(use, true);
        window.ReloadStop.IsEnabled = reloadCancellation is { IsCancellationRequested: false };
        if (reloadCancellation is not null) return;
        window.ReloadHint.Text = window.ReloadUse.IsEnabled ? T.ReloadOnly :
            window.SelectedReload is { } kind && reloadHistory.Checks.ContainsKey(kind) && !window.ReloadTest.IsEnabled
                ? T.ReloadSessionHint + " " + ReloadStatus(kind) :
            window.ReloadTest.IsEnabled ? T.ReloadReady :
            window.SelectedReload == AdvancedTrial.Demo && snapshot?.IsDemoPlay != true ? T.ReloadDemo : T.ReloadHold;
    }

    private ReloadTarget? PickReloadTarget(DisasterTestWindow window, GameSnapshot data, AdvancedTrial kind, bool use)
    {
        string title = window.ReloadChoice.SelectedItem!.ToString()!;
        string description = T.ReloadPlan.Split('|')[window.ReloadChoice.SelectedIndex];
        if (kind == AdvancedTrial.Revival) description += $" {data.Date!.Value.Year + 1}";
        string Name(int id, bool source)
        {
            string name = (kind, source) switch
            {
                (AdvancedTrial.OwnedItems, true) => data.Items.Single(i => i.Index == id).Name,
                (AdvancedTrial.OwnedItems, false) or
                (AdvancedTrial.Captivity or AdvancedTrial.Transfer or AdvancedTrial.Revival, true) => data.OfficerName(id),
                (AdvancedTrial.GiveBase or AdvancedTrial.Independence, true) or
                (AdvancedTrial.Transfer or AdvancedTrial.Revival, false) => data.BaseName(id),
                _ => data.ForceName(id)
            };
            return $"{name} (#{id})";
        }
        int? Pick(IEnumerable<int> eligible, bool source)
        {
            var ids = eligible.Distinct().Order().ToArray();
            if (ids.Length == 0) { window.AppendCompatibility(T.ReloadEmpty); return null; }
            string prompt = description + "\n" + (source ? T.ReloadSource : T.ReloadDestination);
            return PickFromList(title, prompt, T.ReloadSelect, ids.Select(i => Name(i, source)).ToArray(), 0)
                is int index ? ids[index] : null;
        }
        if (Pick(ReloadTarget.Sources(data, kind), true) is not int source) return null;
        var selected = new ReloadTarget(kind, source);
        string pair = Name(source, true);
        if (kind is not (AdvancedTrial.Independence or AdvancedTrial.Demo))
        {
            if (Pick(selected.Destinations(data), false) is not int destination) return null;
            selected = selected with { Destination = destination };
            pair += " → " + Name(destination, false);
        }
        if (selected.Prepare(data) is CityIndependence.Request independence)
        {
            description += $" {independence.NewForce}";
            pair += $" · {data.OfficerName(independence.Governor)} (#{independence.Governor})";
        }
        string prompt = $"{description}\n{pair}\n\n{(use ? T.ReloadUseConfirm : T.ReloadTestConfirm)}";
        return Confirm(prompt, System.Windows.MessageBoxImage.Warning, defaultNo: true, title: title) ? selected : null;
    }

    private async Task RunReloadAsync(DisasterTestWindow window, bool use)
    {
        if (window.SelectedReload is not { } kind || !CanSelectTrial(kind, use) || game is not { } reader ||
            layout is not { } found || snapshot is not { } expected || advancedReview is not { } baseline) return;
        ObserveReloadProcess(reader);
        var original = compatibilityReview;
        var access = use ? advancedPermits[kind] : null;
        bool Matches(AdvancedCheck row) => AdvancedTrialPolicy.Includes(kind, row);
        bool Current() => IsActiveConnection(reader) && ReferenceEquals(compatibilityReview, original) &&
            ReferenceEquals(layout, found) && ReferenceEquals(snapshot, expected) && developerMenu == window;
        GameMemory.AdvancedPermit.ReloadRun? run = null;
        GameMemory.AdvancedPermit.ReloadResult? result = null;
        developerChanging = true;
        SetBusy(true, scanning: false);
        UpdateDeveloperControls();
        try
        {
            if (PickReloadTarget(window, expected, kind, use) is not { } target || !Current()) return;
            run = new(target, reader, found, expected, baseline, original, access, reloadHistory, seasonStorageRoot);
            var cancellation = reloadCancellation = new CancellationTokenSource();
            void Progress(ReloadPhase phase) => Dispatcher.Invoke(() =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                if (!Current()) throw new InvalidOperationException(L.Errors.StateMoved);
                string instruction = phase switch
                {
                    ReloadPhase.AwaitingTitle => T.ReloadTitle,
                    ReloadPhase.AwaitingLoad => T.ReloadLoad,
                    _ => T.ReloadChecking
                };
                if (phase == ReloadPhase.AwaitingLoad)
                {
                    ForgetPermits();
                    ClearReloadAccess();
                    UpdateDeveloperControls();
                }
                window.ReloadHint.Text = instruction;
                window.AppendCompatibility(instruction);
                RecordLiveResult(reader, Matches, LiveCheckState.Passed,
                    phase == ReloadPhase.Loaded ? LiveCheckState.ReloadObserved : LiveCheckState.ReloadRequired);
                ShowReloadOverview(window);
            });
            UpdateDeveloperControls();
            string directory = Path.Combine(seasonStorageRoot, "compatibility");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"reload-{kind}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.jsonl");
            window.ReloadHint.Text = T.RoundTripRunning;
            window.AppendCompatibility(T.RoundTripRunning + " " + path);
            using (var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true })
            {
                void Record(object row) => output.WriteLine(JsonSerializer.Serialize(new { utc = DateTime.UtcNow, row }));
                try
                {
                    result = await Task.Run(() => run.Run(probe => StableRuleTables(ruleAccess, probe), Record, Progress, cancellation.Token));
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (!Current()) throw new InvalidOperationException(L.Errors.StateMoved);
                }
                catch (Exception error)
                {
                    Record(new { stage = "failed", run.Invalidated, run.Attempted, run.Executed, error = error.ToString() });
                    throw;
                }
            }

            if (use)
            {
                AcceptLiveSnapshot(reader, result.Layout, result.State);
                ClearReloadAccess();
                window.AppendCompatibility(T.ReloadUsed);
                reloadHistory = reloadHistory.Save(seasonStorageRoot, run, kind, AddLog);
                return;
            }
            // A title boundary invalidates old addresses even if the game
            // reused the exact same storage for the new world.
            ClearCompatibility();
            ResetRules();
            ReleaseAiView();
            undoHistory.Clear();
            lists.TableDrafts.Clear();
            layout = result.Layout;
            snapshot = result.State;
            catalog = result.Catalog;
            compatibilityReview = result.Review;
            unavailableFields = result.Held;
            checks = GameChecks.Run(snapshot, catalog);
            writesAllowed = !reader.ReadOnly || compatibilityReview is { Profile.Fields.IsEmpty: false };
            foreach (var card in Editors) card.SetDataProfile(EditingProfile);
            map.SetSnapshot(snapshot);
            FillLists();
            ReopenEditor();
            ObservePlayerForce(snapshot);
            if (SupportsRuleTables(reader)) ruleTimer.Start();
            PublishReloadGrants(reader, result.Evidence, result.Grants!, kind);
            window.AppendCompatibility(T.RoundTripPassed + (reader.ReadOnly ? " " + T.ReloadOnly : ""));
            reloadHistory = reloadHistory.Save(seasonStorageRoot, run, kind, AddLog);
            if (advancedReview is { } latest) SaveAdvancedReport(reader, latest);
        }
        catch (Exception error)
        {
            result?.Grants?.Revoke();
            if (run is { Invalidated: true } && game == reader)
            {
                reloadHistory = reloadHistory.Without(kind);
                reloadStates = reloadStates.Remove(kind);
                if (advancedPermits.Remove(kind, out var expired)) expired.Revoke();
                if (run.Attempted)
                {
                    reloadFailures[kind] = run.Executed;
                    RecordLiveResult(reader, Matches, run.Executed ? LiveCheckState.Passed : LiveCheckState.Failed,
                        LiveCheckState.Unconfirmed);
                    undoHistory.Clear();
                    BeginLayoutRecovery(T.ReloadFailed);
                    window.AppendCompatibility(T.ReloadFailed);
                }
            }
            window.AppendCompatibility(error is OperationCanceledException ? T.ReloadStopped : T.ExecutionFailed + error.Message);
            AddLog($"Reload verification {kind}: {error}");
        }
        finally
        {
            reloadCancellation?.Dispose();
            reloadCancellation = null;
            developerChanging = false;
            SetBusy(false, scanning: false);
            UpdateDeveloperControls();
        }
    }
}
#endif
