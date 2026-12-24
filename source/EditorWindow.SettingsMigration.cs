namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private PlateButton? rulesImportButton;
    private RuleReadState VisibleRules() => new(ruleSnapshot, tacticRuleSnapshot, policyRuleSnapshot,
        officeRuleSnapshot, rankRuleSnapshot, doctrineRuleSnapshot);

    private static bool CanImportTable(GameIdentity identity, RuleReadState state, string table)
    {
        if (!state.Has(table)) return false;
        var feature = table switch
        {
            "formation" => GameFeature.RuleTables, "tactic" => GameFeature.Tactics,
            "policy" or "policyeffect" => GameFeature.Policies, "office" => GameFeature.Offices,
            "rank" => GameFeature.Ranks, "doctrine" => GameFeature.Doctrines,
            _ => throw new InvalidDataException(L.Rules.BadProfile)
        };
        return GameCapabilities.Inspect(identity, feature).CanAttempt;
    }
    private HashSet<string> ImportTables(GameIdentity identity, RuleReadState state, RuleProfile baseline) =>
        baseline.Catalogs!.Select(c => c.Table).Where(t => CanImportTable(DataIdentity(identity), state, t)).ToHashSet();

    private void ImportRuntimeSettings(RuntimeRulesWindow window, GameIdentity identity)
    {
        if (busy || game != identity) return;
        var preferences=runtimeRuleFile.For(identity);
        string targetStamp=preferences.Stamp();
        var dialog=new Microsoft.Win32.OpenFileDialog { Filter="JSON|*.json", Title=L.Compatibility.Import };
        if (dialog.ShowDialog(window)!=true) return;
        try
        {
            var source=SettingsImportSource.Read(dialog.FileName); using var guard=source.Guard();
            if(source.PathName.Equals(Path.GetFullPath(preferences.PathName),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException(L.Compatibility.MigrationUnsupported);
            var migrated=SettingsMigration.Runtime(source.Parse<RuntimeRulePreference>(), identity.ExeHash);
            if(preferences.Stamp()!=targetStamp)throw new IOException(L.Rules.ProfileMoved);
            window.ImportTargetStamp=targetStamp;
            window.LoadImported(migrated,source);
        }
        catch(Exception error){window.Status.Text=error.Message;ReportError(error);}
    }
    private PlateButton BuildRulesImportMenu()
    {
        var button=new PlateButton(L.Compatibility.ImportRules);
        rulesImportButton=button;button.IsEnabled=false;
        button.Click+=()=>
        {
            if(busy||RulesPending||game is not { } identity||!SupportsRuleTables(identity)||ruleKept is not {Profile:{} baseline} kept) return;
            var dialog=new Microsoft.Win32.OpenFileDialog { Filter=L.FileComparison.ProfileFilter, Title=L.Compatibility.ImportRules,
                InitialDirectory=RuleFileFor(identity).StorageDirectory };
            if(dialog.ShowDialog(this)!=true)return;
            try
            {
                var state = VisibleRules();
                var tables = ImportTables(identity, state, baseline);
                if (tables.Count == 0) throw new InvalidDataException(L.Rules.NotReady);
                var source=SettingsImportSource.Read(dialog.FileName);
                var plan = SettingsMigration.PlanRules(source.Parse<RuleProfile>(), baseline, ImportPolicy(identity), available: tables.Contains);
                HashSet<RuleKey>? selected = null;
                if (plan.Conflicts.Length > 0 || plan.Unavailable.Length > 0)
                {
                    var choices = new RuleImportDialog(plan, state.Name) { Owner = this };
                    if (choices.ShowDialog() != true) return;
                    selected = choices.TakeIncoming;
                }
                else if (!Confirm(L.Compatibility.ImportConfirm, System.Windows.MessageBoxImage.Question, defaultNo: true)) return;
                if (!state.SameStorage(VisibleRules())) throw new IOException(L.Rules.ProfileMoved);
                SaveImportedRules(source, identity, baseline, kept.Stamp, selected);
            }
            catch(Exception error){ReportError(error);}
        };
        return button;
    }
    private void SaveImportedRules(SettingsImportSource source,GameIdentity identity,RuleProfile baseline,string stamp, IReadOnlySet<RuleKey>? selected)
    {
        if(busy||RulesPending||game!=identity||ruleKept?.Stamp!=stamp)throw new IOException(L.Rules.ProfileMoved);
        var tables = ImportTables(identity, VisibleRules(), baseline);
        if (tables.Count == 0) throw new InvalidDataException(L.Rules.NotReady);
        ++ruleRevision;
        ruleKept=WithRuleDataset(identity, () => RuleFileFor(identity).Import(source,baseline,stamp,ImportPolicy(identity),takeIncoming: selected, available: tables.Contains));
        FillLists();RefreshEditor();UpdateControls();AddLog(L.Compatibility.ImportSaved);
    }
}
