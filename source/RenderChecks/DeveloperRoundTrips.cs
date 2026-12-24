#if LOCAL_DEVELOPER
using System.IO;
using San14Tenkazu;
using San14Tenkazu.Tests;

internal static partial class RenderChecks
{
    private static void CheckReloadOverview(DisasterTestWindow window)
    {
        var view = window.CommandOverview;
        var names = L.DeveloperUi.ReloadChoices.Split('|');
        Require(view.Pages.SelectedIndex == 0 && view.Pages.Items.Count == 2 &&
            view.OverviewTab.Header.ToString()!.EndsWith("0/9", StringComparison.Ordinal), "Command history must start empty");
        view.Pages.SelectedIndex = 1;
        window.UpdateLayout();
        Require(view.OverviewTab.IsSelected && view.OverviewTab.Content is System.Windows.Controls.ScrollViewer
            { IsVisible: true, ViewportHeight: > 95, ScrollableWidth: 0 }, "Command status table must fit the compatibility panel");
        for (int i = 0; i < names.Length; ++i)
        {
            Require(view.Text(i, 0) == names[i] && view.Text(i, 1) == L.DeveloperUi.ReloadPending &&
                view.Text(i, 2) == L.DeveloperUi.ReloadPending, "Unexpected command status row");
            string current = i == 8 ? L.DeveloperUi.ReloadSpectator : i == 1 ? L.DeveloperUi.ReloadNoTarget : L.DeveloperUi.ReloadGranted;
            view.Show(i, L.DeveloperUi.ReloadPass, L.DeveloperUi.ReloadPass, current);
            view.Stored(i, L.DeveloperUi.ReloadStored, DateTime.UnixEpoch);
            Require(view.Text(i, 4) == L.DeveloperUi.ReloadStored && !window.ReloadClear.IsEnabled,
                "Rendering a stored command enabled a reset offline");
            view.Count(i + 1);
            Require(view.Text(i, 3) == current && view.OverviewTab.Header.ToString()!.EndsWith($"{i + 1}/9", StringComparison.Ordinal),
                "The command count or state was not updated");
        }
        var features = L.DeveloperUi.FeatureNames.Split('|');
        Require(features.Length == 8 && FeatureRecord.Kinds.Length == features.Length, "Missing advanced features");
        for (int i = 0; i < features.Length; i++)
        {
            int row = names.Length + i;
            Require(view.Text(row, 0) == features[i] && !view.CanClear(row) && !view.CanRecover(FeatureRecord.Kinds[i]),
                "Wrong feature row or offline reset");
            view.Stored(row, L.DeveloperUi.ReloadStored, DateTime.UnixEpoch);
            view.Show(row, L.DeveloperUi.ReloadPass, L.DeveloperUi.ReloadPass, L.DeveloperUi.ReloadWait);
            Require(view.Text(row, 3) == L.DeveloperUi.ReloadWait && view.Text(row, 4) == L.DeveloperUi.ReloadStored,
                "Historical and current verification must remain separate");
        }
        view.CountFeatures(8);
        view.Count(9);
        Require(view.OverviewTab.Header.ToString()!.Contains("17/17", StringComparison.Ordinal) &&
            !window.UseVisual.IsEnabled && !window.RoundTrip.IsEnabled, "Stored history enabled a live test");
        Console.WriteLine("PASS feature overview: 17 rows, independent current availability and no offline actions; gameAccess=false");
        Require(!window.ReloadUse.IsEnabled && !window.ReloadTest.IsEnabled, "Displaying successful results enabled a live action");
        view.Pages.SelectedIndex = 0;
        window.UpdateLayout();
        Require(window.CompatibilityLog.IsVisible && window.CompatibilityLog.ActualHeight > 100,
            "Command overview obscured the existing diagnostic log");
        Console.WriteLine("PASS isolated command overview: 9 progress rows, pending modes and log visibility; gameAccess=false");
    }

    private static void CheckRoundTripAvailability()
    {
        string path = Path.Combine(Path.GetTempPath(), "San14Tenkazu-round-trip-" + Guid.NewGuid().ToString("N"));
        var editor = OfflineEditor(() => false, path, path, path);
        void Set(string key, object? value) => typeof(EditorWindow).GetField(key, Hidden)!.SetValue(editor, value);
        bool Can(AdvancedTrial kind, bool use) => (bool)typeof(EditorWindow).GetMethod("CanSelectTrial", Hidden)!
            .Invoke(editor, [kind, use])!;
        int checks = 0;
        void Check(bool valid, string test) { Require(valid, test); ++checks; }
        var layout = new GameLayout(GameBuildProfiles.Current.Layout.Tables(0x100000),
            1, 2, 344, 3, 1001, 4, 5, 110, [6], [7], 8, 0, 0x900000);
        var sample = TestGame.CompatibilitySample();
        var world = new TestGame().Force(1, 1, 1).Officer(1, "one", 1, 1, 1);
        for (int i = 2; i < GameBuildFacts.Memory.ForceCount; i++) world.MilitaryPoints(i, 1, 0, 0, 0);
        var missingGates = world.Build(playerForce: 1, pace: GamePace.Paused, hour: 1, session: sample.Session, unknownRuntime: true);
        for (int i = GameMemory.GateFirst; i <= GameMemory.GateLast; i++) world.Gate(i, 1);
        var snapshot = world.Build(playerForce: 1, pace: GamePace.Paused, hour: 1, session: sample.Session, unknownRuntime: true);
        layout = layout with { Gates = snapshot.Gates.Select(g => g.Address).ToArray(),
            Corps = [0, .. snapshot.CorpsRecords.OrderBy(p => p.Key).Select(p => p.Value.Address)] };
        var november = new GameIdentity(-1, DateTime.UnixEpoch, 0x1000, GameNativeFactsNovember2026.ExeSha256,
            false, TestGame.Classes with { DoctrinePanel = 0x7015 });
        var original = november with { Verified = true, ExeHash = GameBuildFacts.ExeSha256 };
        var reader = (november with { ExeHash = new string('C', 64) }).BindReadLayout(l => l != GameSessionReader.Original);
        var review = CompatibilityReview.Inspect(reader, layout, sample, sample, GameCatalog.Empty, _ => true)
            .Complete(new HashSet<GameFeature>(), null, null);
        AdvancedCheck Evidence(GameFeature feature, GameCommand? command = null) =>
            new(feature, command, false, AdvancedState.Matched, new string('B', 64), 3, null)
            {
                Verification = new(AdvancedAccess.Blocked, command == GameCommand.Calendar
                    ? new(IsolationState.Restored, 1) : IsolationResult.Unsupported, LiveCheckState.NotRun, LiveCheckState.NotRun)
            };
        var report = new AdvancedReview(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026, DateTime.UtcNow,
            [Evidence(GameFeature.GameCalls, GameCommand.Camera), Evidence(GameFeature.GameCalls, GameCommand.Calendar),
             Evidence(GameFeature.Seasons), Evidence(GameFeature.Environment)]);
        try
        {
            Set("layout", layout);
            Set("snapshot", snapshot);
            foreach (var game in new[] { original, november, reader })
            {
                Set("game", game);
                Set("compatibilityReview", game == reader ? review : null);
                foreach (var kind in new[] { AdvancedTrial.Calendar, AdvancedTrial.Camera, AdvancedTrial.Season,
                    AdvancedTrial.Rain, AdvancedTrial.Snow })
                {
                    Set("advancedReview", game == original ? report : TestGame.Stamped(game, report));
                    Check(Can(kind, false) == (game != original), $"Unexpected trial availability for {game.ExeHash}/{kind}");
                    Check(!Can(kind, true), $"A passive report enabled {kind}");
                    Set("busy", true);
                    Check(!Can(kind, false), $"Busy editor enabled {kind}");
                    Set("busy", false);
                    Set("advancedReview", report with
                    { Checks = report.Checks.Where(r => !AdvancedTrialPolicy.Includes(kind, r)).ToArray() });
                    Check(!Can(kind, false), $"Missing evidence enabled {kind}");
                }
                Check(GameMemory.SupportsCalendar(game) == (game != reader), "Base calendar route changed");
                Check(GameCommandProfile.Supports(game, GameCommand.Camera) == (game != reader), "Base camera route changed");
                Check(Enum.GetValues<GameCommand>().Count(c => GameCommandProfile.Supports(game, c)) ==
                    (game == reader ? 0 : 11), "Base command eligibility changed");
            }
            Console.WriteLine($"PASS isolated command and visual availability: {checks} checks; gameAccess=false");
            checks = 0;
            var demo = new TestGame().Build(playerForce: 0, pace: GamePace.Paused, hour: 1,
                session: sample.Session, unknownRuntime: true);
            var reload = Enum.GetValues<AdvancedTrial>().Where(t => AdvancedTrialPolicy.ReloadCommand(t).HasValue).ToArray();
            Check(reload.Length == 9, "Unexpected reload command count");
            var commands = report with { Checks = reload.Select(t => Evidence(GameFeature.GameCalls, AdvancedTrialPolicy.ReloadCommand(t))).ToArray() };
            foreach (var game in new[] { original, november, reader })
            {
                Set("game", game);
                Set("compatibilityReview", game == reader ? review : null);
                foreach (var kind in reload)
                {
                    var current = game == original ? commands : TestGame.Stamped(game, commands);
                    Set("advancedReview", current);
                    if (kind == AdvancedTrial.Surrender && game != original)
                    {
                        Set("snapshot", missingGates);
                        Check(!Can(kind, false), "An incomplete gate table enabled surrender");
                        Set("snapshot", snapshot);
                        var slot = snapshot.CorpsRecords[2];
                        snapshot.CorpsRecords.Remove(2);
                        Check(!Can(kind, false), "An unreadable district enabled surrender");
                        snapshot.CorpsRecords[2] = slot;
                    }
                    Set("snapshot", kind == AdvancedTrial.Demo ? demo : snapshot);
                    Check(Can(kind, false) == (game != original), $"Unexpected reload availability for {game.ExeHash}/{kind}");
                    Check(!Can(kind, true), $"Inspection enabled {kind}");
                    Set("advancedReview", current.Observe(_ => true, LiveCheckState.Passed, LiveCheckState.Passed, kind));
                    Check(!Can(kind, true), $"A report granted {kind}");
                    Set("busy", true);
                    Check(!Can(kind, false), $"Busy editor enabled {kind}");
                    Set("busy", false);
                    Set("snapshot", kind == AdvancedTrial.Demo ? snapshot : demo);
                    Check(!Can(kind, false), $"Wrong player state enabled {kind}");
                    Set("snapshot", kind == AdvancedTrial.Demo ? demo : snapshot);
                    Set("advancedReview", current with
                    { Checks = commands.Checks.Where(r => !AdvancedTrialPolicy.Includes(kind, r)).ToArray() });
                    Check(!Can(kind, false), $"Another command enabled {kind}");
                }
            }
            Console.WriteLine($"PASS isolated reload availability: {checks} checks; gameAccess=false");
            var history = GameMemory.AdvancedPermit.ReloadHistory.Empty;
            foreach (var kind in reload)
            {
                var trial = new GameMemory.AdvancedPermit.ReloadRun(new(kind, 1), reader, layout, snapshot, commands, review, null, history, path);
                bool rejected = false;
                try { history.Remember(trial); }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected && !trial.Attempted && !trial.Executed && history.Checks.IsEmpty,
                    "An incomplete command was accepted as verified");
            }
            Console.WriteLine("PASS command history rejected 9 unexecuted trials; gameAccess=false");
            CheckReloadStore(path, reader, commands, reload);
            Set("snapshot", snapshot);
            var journal = new RuntimeRulePreferenceFile(Path.Combine(path, "runtime-rules")).ReceiptPath(reader);
            bool Recover(AdvancedTrial kind) => (bool)typeof(EditorWindow).GetMethod("CanRestoreOwned", Hidden)!
                .Invoke(editor, [kind])!;
            var extension = AdvancedTrial.Extension;
            var runtime = AdvancedTrial.Runtime;
            Require(!Recover(extension) && !Recover(runtime), "Recovery without ownership was enabled");
            GameMemory.AdvancedPermit.RecordSelectorOwner(journal + ".selector.dpapi", reader, 0x110000, 0x130000,
                AiExtensionSettings.Default.Flags | 1);
            var rules = new RuntimeRuleJournal(journal) { Scoped = true };
            var applied = new RuntimeRuleSettings(true);
            var profile = RuntimeRuleBuildProfile.ForReview(CompatibilityReview.ReaderEdition(reader)!);
            rules.Save(new(reader.ProcessId, reader.StartTimeUtc, reader.ModuleBase, reader.ExeHash,
                RuntimeRuleSettings.Original, applied, "committed",
                RuntimeRulePatches.Plan(reader.ModuleBase, RuntimeRuleSettings.Original, applied, profile).ToArray()));
            typeof(EditorWindow).GetMethod("ClearAdvancedReview", Hidden)!.Invoke(editor, null);
            Require(Recover(extension) && Recover(runtime) && !Recover(AdvancedTrial.Ai) &&
                !reader.HasPermit(runtime) && !reader.HasPermit(extension), "Recovery depends on general use permission");
            Set("busy", true);
            Require(!Recover(extension) && !Recover(runtime), "Concurrent recovery enabled");
            Set("busy", false);
            Set("snapshot", new TestGame().Force(1, 1, 1).Officer(1, "one", 1, 1, 1).Build(playerForce: 1, pace: GamePace.Paused, hour: 1,
                session: TestGame.CompatibilitySample(500).Session, unknownRuntime: true));
            Require(!Recover(extension) && !Recover(runtime), "Stale world allowed recovery");
            Set("snapshot", snapshot);
            Set("compatibilityReview", null);
            Require(!Recover(extension) && !Recover(runtime), "Missing scope allowed recovery");
            Set("compatibilityReview", review);
            Require(Recover(extension) && Recover(runtime), "A transient read failure discarded ownership");
            string selector = journal + ".selector.dpapi";
            var owner = GameMemory.AdvancedPermit.ReadSelectorOwner(selector, reader, 0x110000)!;
            GameMemory.AdvancedPermit.RecordDetachedSelector(selector, owner);
            typeof(EditorWindow).GetMethod("HoldSelector", Hidden)!.Invoke(editor, [reader]);
            string Status(AdvancedTrial kind) => (string)typeof(EditorWindow).GetMethod("FeatureStatus", Hidden)!
                .Invoke(editor, [kind])!;
            Require(Status(extension) == L.DeveloperUi.SelectorRestart && !Recover(extension) &&
                Recover(runtime) && Status(runtime) != L.DeveloperUi.SelectorRestart,
                "A detached selector conflict must show restart without requesting another restore");
            Console.WriteLine("PASS detached selector UI: restart notice isolated to extension, no second restore; gameAccess=false");
            Console.WriteLine("PASS manual recovery availability after refresh, busy state, world change and reconnection; gameAccess=false");
        }
        finally
        {
            Set("game", null);
            Set("layout", null);
            Set("snapshot", null);
            Set("advancedReview", null);
            Set("compatibilityReview", null);
            editor.Close();
        }
    }
}
#endif
