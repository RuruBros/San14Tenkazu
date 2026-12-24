using System.IO;
using System.Text.Json;
using San14Tenkazu;
using San14Tenkazu.Tests;
using W = System.Windows;
using WC = System.Windows.Controls;

internal static partial class RenderChecks
{
    private static void CheckNovemberEditors(string output)
    {
        Directory.CreateDirectory(output);
        var passed = new List<string>();
        void Check(bool condition, string message) { Require(condition, message); passed.Add(message); }
        static object? Call(object target, string method, params object?[] args) =>
            target.GetType().GetMethod(method, Hidden)!.Invoke(target, args);
        static T Field<T>(object target, string field) => (T)target.GetType().GetField(field, Hidden)!.GetValue(target)!;
        static IEnumerable<W.DependencyObject> Descendants(W.DependencyObject root)
        {
            yield return root;
            foreach (var child in W.LogicalTreeHelper.GetChildren(root).OfType<W.DependencyObject>())
                foreach (var nested in Descendants(child)) yield return nested;
        }
        var identity = new GameIdentity(123, DateTime.UnixEpoch, 0x140000000, GameNativeFactsNovember2026.ExeSha256,
            false, TestGame.Classes with { DoctrinePanel = 0x7015 });
        var data = EditorCoverageFixture.Snapshot();
        var storage = Path.GetFullPath(Path.Combine(output, "storage"));
        var ruleAccess = new RuleGameAccess(_ => throw new InvalidOperationException("Unexpected rule read"),
            (_, _) => throw new InvalidOperationException("Unexpected pace read"),
            (_, _, _) => throw new InvalidOperationException("Unexpected rule write"));
        var editor = OfflineEditor(() => false, storage, storage, storage, ruleAccess);
        try
        {
            void Set(string field, object? value) => typeof(EditorWindow).GetField(field, Hidden)!.SetValue(editor, value);
            Set("game", identity); Set("snapshot", data); Set("writesAllowed", true);
            Set("checks", GameChecks.Run(data, GameCatalog.Empty));
            var force = Field<ForceEditorCard>(editor, "forceEditor");
            force.Open((ForceEditorCard.View)Call(editor, "ForceView", data, 1)!);
            Call(editor, "UpdateControls");
            foreach (string name in new[] { "cityEditor", "gateEditor", "facilityEditor", "officerEditor", "unitEditor",
                "forceEditor", "itemEditor", "personalityEditor" })
            {
                var card = Field<EditorCard>(editor, name);
                card.SetDataProfile(identity.DataProfile);
                var apply = (PlateButton)typeof(EditorCard).GetField("apply", Hidden)!.GetValue(card)!;
                Check(apply.IsEnabled, "profile-apply-available-" + name);
                foreach (var input in Descendants(card).OfType<WC.TextBox>().Where(box => box.Tag is FieldDef))
                {
                    var field = (FieldDef)input.Tag;
                    Check(identity.DataProfile!.Supports(field) && !input.IsReadOnly, $"writable-{name}-{field.Record}-{field.Offset:X}");
                }
            }
            Check(force.CitiesTable.EditingEnabled && force.GatesTable.EditingEnabled && force.UnitsTable.EditingEnabled,
                "force-nested-tables-remain-editable");
            Check(Field<PlateButton>(force, "heal").IsEnabled && Field<PlateButton>(force, "morale").IsEnabled,
                "unit-fill-buttons-use-registered-unit-fields");
            Check(Field<PlateButton>(editor, "unlockButton").IsEnabled, "play-record-enables-unlock");
            var members = Field<OfficerTables>(force, "members");
            Check(Field<bool>(members, "fillsEnabled"), "loyalty-fill-available");
            Set("checks", GameChecks.Run(data, GameCatalog.Empty).Append(new GameChecks.Check(GameChecks.Unit, "invalid-unit", 0, 10, 1)).ToList());
            Call(editor, "UpdateControls");
            Check(!Field<PlateButton>(force, "heal").IsEnabled && Field<bool>(members, "fillsEnabled"),
                "unit-self-check-does-not-disable-independent-loyalty-fill");
            Set("checks", GameChecks.Run(data, GameCatalog.Empty));

            var formation = new FormationFixture().Snapshot();
            var baseline = formation.Baseline(identity.ExeHash);
            var target = new RuleProfileFile(Path.Combine(storage, "rule_profiles.json")).ForBuild(identity.DataProfile!);
            var kept = target.Save(baseline, "");
            Set("ruleSnapshot", formation); Set("ruleKept", kept);
            Call(editor, "UpdateControls");
            Check(Field<PlateButton>(editor, "rulesImportButton").IsEnabled, "november-rule-import-enabled");
            string legacyPath = Path.Combine(storage, "rule_profiles.json");
            File.WriteAllText(legacyPath, "preserve-other-build");
            string sourcePath = Path.Combine(output, "import-source.json");
            var key = baseline.Defaults[0].Key;
            File.WriteAllText(sourcePath, JsonSerializer.Serialize(baseline.WithChanges([new(key, baseline.Default(key), baseline.Default(key) + 1)])));
            Call(editor, "SaveImportedRules", SettingsImportSource.Read(sourcePath), identity, baseline, kept.Stamp, null);
            Check(target.Read().Profile!.Desired(key) == baseline.Default(key) + 1 && File.ReadAllText(legacyPath) == "preserve-other-build",
                "import-writes-only-november-target-profile");
            var officer = Field<EditorCard>(editor, "officerEditor");
            var inputs = Descendants(officer).OfType<WC.TextBox>().Where(input => input.Tag is FieldDef).ToArray();
            var held = new HashSet<FieldDef> { (FieldDef)inputs.First().Tag };
            officer.SetDataProfile(identity.DataProfile, held);
            Check(inputs.Any(i => !i.IsReadOnly) && inputs.All(i => i.IsReadOnly == held.Contains((FieldDef)i.Tag)),
                "field-guard-disables-only-affected-inputs");
            officer.SetDataProfile(identity.DataProfile);
            Check(inputs.All(i => !i.IsReadOnly), "field-guard-restores-inputs-after-recheck");
            Set("busy", true); Call(editor, "UpdateControls");
            Check(!Field<PlateButton>(force, "heal").IsEnabled && !Field<PlateButton>(editor, "unlockButton").IsEnabled,
                "busy-blocks-all-new-actions");
            Set("busy", false);
            var reader = (identity with { ExeHash = new string('D', 64) }).BindReadLayout(layout => layout == identity.SessionLayout);
            Set("game", reader); Set("writesAllowed", false);
            Call(editor, "ResetRules"); Call(editor, "UpdateControls");
            Check(reader.ReadOnly && Field<PlateButton>(editor, "reloadButton").IsEnabled &&
                new[] { "runtimeRulesButton", "environmentButton", "rulesImportButton", "unlockButton", "playButton", "undoButton" }
                    .All(name => !Field<PlateButton>(editor, name).IsEnabled) &&
                !((PlateButton)typeof(EditorCard).GetField("apply", Hidden)!.GetValue(officer)!).IsEnabled,
                "unregistered-reader-permits-refresh-without-writes-or-version-settings");
            var sample = TestGame.CompatibilitySample();
            var storageLayout = new GameLayout(GameBuildProfiles.NovemberNative.Layout.Tables(0x100000),
                1, 2, 344, 3, 1001, 4, 5, 110, [6], [7], 8, 0, 9);
            var probe = CompatibilityReview.Inspect(reader, storageLayout, sample, TestGame.CompatibilitySample(),
                GameCatalog.Empty, g => g != identity.DataProfile!.Fields[CityFields.Scale]);
            var tables = new TacticFixture();
            var readAccess = ruleAccess with
            {
                Read = _ => tables.Formations.Snapshot(),
                ReadTactics = _ => tables.Snapshot()
            };
            var stable = EditorWindow.StableRuleTables(readAccess, reader.ForData(probe));
            Check(stable.SetEquals([GameFeature.RuleTables, GameFeature.Tactics]) && tables.Writes == 0,
                "automatic-table-review-uses-only-stable-reads");
            int calls = 0;
            var changed = EditorWindow.StableRuleTables(readAccess with { ReadTactics = _ =>
            {
                if (++calls == 2) { tables.Array = tables.Vectors + 0x1000000; tables.Load(); }
                return tables.Snapshot();
            } }, reader.ForData(probe));
            Check(changed.SetEquals([GameFeature.RuleTables]) && tables.Writes == 0, "automatic-table-review-holds-only-moved-tactics");
            var approval = probe.Complete(stable, new string('A', 64), null);
            Set("compatibilityReview", approval); Set("snapshot", sample); Set("layout", storageLayout);
            Set("checks", GameChecks.Run(sample, GameCatalog.Empty)); Set("writesAllowed", true);
            Call(editor, "UpdateControls");
            Check(Call(editor, "FieldWriteBlock", (object)new[] { CityFields.Gold }) is null &&
                Call(editor, "FieldWriteBlock", (object)new[] { CityFields.Scale }) is string &&
                Call(editor, "FieldWriteBlock", (object)new[] { OfficerFields.Spouse }) is string,
                "automatic-approval-limits-editing-to-checked-fields");
            Check(new[] { "runtimeRulesButton", "environmentButton", "unlockButton", "playButton" }
                .All(name => !Field<PlateButton>(editor, name).IsEnabled) && !Field<PlateButton>(editor, "batchSurrenderButton").IsEnabled,
                "automatic-approval-does-not-enable-native-or-runtime-actions");
            var passive = GameMemory.InspectAdvanced(reader, storageLayout, (_, _) => throw new IOException(),
                (_, _, _) => { }, () => throw new FileNotFoundException());
            var display = passive.Checks.Select((c, i) => c with { State = (AdvancedState)(i % 4) }).ToArray();
            int clock = Array.FindIndex(display, c => c.Command == GameCommand.Calendar);
            display[clock] = display[clock] with
            {
                State = AdvancedState.Matched,
                Verification = display[clock].Verification with { Isolation = new(IsolationState.Restored, 1) }
            };
            Set("advancedReview", passive with { Checks = display });
            Call(editor, "UpdateControls");
            var rows = ((IEnumerable<CompatibilityRow>)Call(editor, "CompatibilityRows")!).ToArray();
            var advanced = rows.TakeLast(18).ToArray();
            Check(advanced.Select(r => r.Name).Distinct().Count() == 18 &&
                advanced.All(r => r.Status != L.Compatibility.Allowed && !string.IsNullOrEmpty(r.Detail)) &&
                advanced[0].Status == L.Compatibility.ProbeMatch && advanced[1].Status == L.Compatibility.ProbeDifferent &&
                advanced[2].Status == L.Compatibility.ProbeUnavailable && advanced[3].Status == L.Compatibility.ProbeChanged &&
                !Field<PlateButton>(editor, "batchSurrenderButton").IsEnabled &&
                !Field<PlateButton>(editor, "runtimeRulesButton").IsEnabled,
                "advanced-review-displays-evidence-without-granting-execution");
            Check(advanced[clock].Detail.Contains(L.Compatibility.IsolationRestored(1)) &&
                advanced.All(r => r.Detail.Contains(L.Compatibility.AdvancedBlocked)) &&
                rows.Any(r => r.Detail == L.Compatibility.AdvancedHint),
                "isolated-rollback-never-grants-live-access");
            var report = new CompatibilityWindow(reader.ExeHash, rows, true);
            report.Measure(new W.Size(740, 610)); report.Arrange(new W.Rect(0, 0, 740, 610)); report.UpdateLayout();
            Check(rows.Any(r => r.Name == L.Compatibility.FieldCity && r.Status == L.Compatibility.Allowed) &&
                rows.Any(r => r.Name == L.Compatibility.FieldCity && r.Status == L.Compatibility.Held) &&
                rows.Any(r => r.Name == L.Compatibility.Extra && r.Status == L.Compatibility.Held) &&
                report.Content is WC.DockPanel, "compatibility-window-shows-accepted-and-held-groups");
            report.Close();
            var live = (passive with { Checks = display }).Observe(c => c.Command == GameCommand.Calendar,
                LiveCheckState.Passed, LiveCheckState.ReloadRequired);
            Set("advancedReview", live);
            Call(editor, "UpdateControls");
            var observed = ((IEnumerable<CompatibilityRow>)Call(editor, "CompatibilityRows")!).Single(r => r.Name == L.Compatibility.CmdCalendar);
            Check(observed.Detail.Contains(L.Compatibility.LivePassed) && observed.Detail.Contains(L.Compatibility.ReloadRequired) &&
                observed.Detail.Contains(L.Compatibility.AdvancedBlocked) && !Field<PlateButton>(editor, "calendarButton").IsEnabled,
                "reload-required-never-authorizes-commands");
            var scoped = new RuntimeRulesWindow(RuntimeRuleSettings.Original, offline: false) { SessionOnly = true };
            scoped.SetBusy(true); scoped.SetBusy(false);
            Check(scoped.Apply.IsEnabled && scoped.Restore.IsEnabled && !scoped.HasPendingChanges &&
                !scoped.ConvertProgress.IsEnabled && scoped.ConvertProgress.IsChecked == false && !scoped.Import.IsEnabled,
                "scoped-runtime-options-exclude-settings-and-officer-writes");
            scoped.ShowSettings(null);
            Check(!scoped.Apply.IsEnabled && !scoped.Restore.IsEnabled, "unknown-runtime-cannot-apply-or-restore");
            scoped.Close();
            Call(editor, "ClearCompatibility"); Call(editor, "UpdateControls");
            Check(Field<AdvancedReview?>(editor, "advancedReview") is null, "lost-review-clears-advanced-evidence");
            Check(Call(editor, "FieldWriteBlock", (object)new[] { CityFields.Gold }) is string, "lost-review-revokes-field-access");
            Set("game", identity); Set("writesAllowed", true);
            Set("snapshot", null); Call(editor, "UpdateControls");
            Check(!Field<PlateButton>(editor, "unlockButton").IsEnabled && !Field<PlateButton>(editor, "rulesImportButton").IsEnabled,
                "disconnected-actions-stay-blocked");
        }
        finally { editor.Close(); }
        var startIdentity = identity with { StartTimeUtc = DateTime.UtcNow };
        var state = RuntimeRuleSettings.Original;
        int launches = 0, writes = 0;
        var startupStorage = Path.Combine(storage, "startup");
        var preferences = new RuntimeRulePreferenceFile(Path.Combine(startupStorage, "runtime-rules"));
        var access = new GamePreparationAccess(() => false,
            () => { launches++; startIdentity = startIdentity with { StartTimeUtc = DateTime.UtcNow }; },
            () => startIdentity, _ => state,
            (_, wanted, _) =>
            {
                Require(preferences.ForBuild(identity.ExeHash).Read()?.Settings == wanted, "November intent must be saved before startup preparation");
                writes++; state = wanted;
            }, () => identity.ExeHash);
        var startupEditor = OfflineEditor(() => false, startupStorage, startupStorage, startupStorage, gamePreparationAccess: access);
        var window = new GamePreparationWindow(null) { Build = identity.ExeHash };
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(window.Dispatcher));
        try
        {
            window.Traits.IsChecked = true;
            var task = (Task)Call(startupEditor, "PrepareGameAsync", window)!;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Require(watch.Elapsed < TimeSpan.FromSeconds(10), "November preparation fixture timed out");
                var frame = new System.Windows.Threading.DispatcherFrame();
                window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
            task.GetAwaiter().GetResult();
            Check(launches == 1 && writes == 1 && window.Status.Text == L.Preparation.Ready,
                "november-startup-ui-prepares-and-verifies-once");
            Check(!File.Exists(preferences.PathName) && preferences.ForBuild(identity.ExeHash).Read()!.Build == identity.ExeHash,
                "november-startup-preference-does-not-overwrite-legacy-file");
        }
        finally
        {
            window.Close(); startupEditor.Close(); SynchronizationContext.SetSynchronizationContext(previousContext);
        }
        File.WriteAllText(Path.Combine(output, "checks.json"), JsonSerializer.Serialize(new { gameAccess = false, passed }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"PASS November editor WPF {passed.Count} checks; gameAccess=false");
    }
}
