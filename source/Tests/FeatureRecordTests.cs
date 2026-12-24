using System.Text.Json;

namespace San14Tenkazu.Tests;

public sealed class FeatureRecordTests
{
    private static readonly GameLayout Layout = new(GameBuildProfiles.Current.Layout.Tables(0x100000),
        1, 2, 344, 3, 1001, 4, 5, 110, [6], [7], 8, 0, 0x900000);

    private static GameIdentity Reader(ulong module, int pid, char hash = 'A')
    {
        var types = new GameClasses(module+1, module+2, module+3, module+4, module+5, module+6, module+7,
            module+8, module+9, module+10, module+11, module+12, module+13, module+14, module+15, module+16,
            module+17, module+18, module+19, module+20, module+21);
        return new GameIdentity(pid, DateTime.UnixEpoch.AddDays(pid), module, new string(hash, 64), false, types)
            .BindReadLayout(s => s != GameSessionReader.Original);
    }

    private static AdvancedReview Report(char seed)
    {
        AdvancedCheck Row(GameFeature feature, int count = 0, bool extension = false, GameCommand? command = null) =>
            new(feature, command, extension, AdvancedState.Matched, new string(seed, 64), 4, null)
            {
                Verification = new(AdvancedAccess.Blocked, count == 0 ? IsolationResult.Unsupported :
                    new(IsolationState.Restored, count), LiveCheckState.NotRun, LiveCheckState.NotRun)
            };
        return TestGame.Stamped(Reader(0x140000000, 1), new(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026, DateTime.UtcNow,
            [Row(GameFeature.AiTrees, 159), Row(GameFeature.AiTrees, 1, true),
             Row(GameFeature.RuntimeTraits, 6), Row(GameFeature.RuntimeAbilities, 6), Row(GameFeature.TraitList, 3),
             Row(GameFeature.GameCalls, 1, command: GameCommand.Calendar),
             Row(GameFeature.GameCalls, command: GameCommand.Camera), Row(GameFeature.Seasons), Row(GameFeature.Environment)]));
    }

    private static FeatureRecord Record(AdvancedTrial kind) => FeatureRecord.Create(Reader(0x140000000, 1),
        kind, Report('A'), AdvancedTrialPolicy.Expected(kind),
        AdvancedTrialPolicy.IsVisual(kind) ? FeatureRecord.ResourceHash([1], [2]) : null,
        AdvancedTrialPolicy.IsVisual(kind) ? new(20736, 20736, 300, 6, 0, true) : null);

    private static CompatibilityReview Scope(GameIdentity id, ulong world = 3)
    {
        var data = TestGame.CompatibilitySample(world);
        return CompatibilityReview.Inspect(id, Layout, data, data, GameCatalog.Empty, _ => true)
            .Complete(new HashSet<GameFeature>(), null, null);
    }

    private static GameSnapshot State(GamePace pace = GamePace.Paused, bool curve = true,
        RuntimeRuleSettings? rules = null, int player = 1) =>
        new TestGame().Force(1, 1, 1).Officer(1, "one", 1, 1, 1)
            .Build(rules, player, originalAbilityTableVerified: curve, hour: 1, pace: pace,
            session: TestGame.CompatibilitySample().Session);

    [Theory]
    [InlineData("Ai")]
    [InlineData("Extension")]
    [InlineData("Runtime")]
    [InlineData("Calendar")]
    [InlineData("Camera")]
    [InlineData("Season")]
    [InlineData("Rain")]
    [InlineData("Snow")]
    public void RelocationNeedsTwoCurrentSamplesAndCurrentScope(string name)
    {
        var kind = Enum.Parse<AdvancedTrial>(name);
        var old = Record(kind);
        var record = JsonSerializer.Deserialize<FeatureRecord>(JsonSerializer.Serialize(old))!;
        Assert.Equal(old, record);
        var reader = Reader(0x7ff7966d0000, 2);
        var state = State();
        var scope = Scope(reader);
        var live = Report('B');
        bool Accept(AdvancedReview current, GameSnapshot data, CompatibilityReview? review) =>
            record.CanRestore(reader, Layout, data, review, kind, live, current, record.Resources);
        Assert.True(Accept(live, state, scope));
        Assert.False(Accept(Report('A'), state, scope));
        Assert.False(Accept(live, state, null));
        Assert.False(Accept(live, state, Scope(reader, 9)));
        Assert.False(Accept(live, State(GamePace.Running), scope));
        Assert.False(Accept(live, State(player: 0), scope));
        Assert.False(record.Matches(Reader(reader.ModuleBase, 2, 'B'), kind));
        Assert.False(record.Matches(reader with { Classes = reader.Classes with { City = reader.Classes.City + 7 } }, kind));
        Assert.False(record.Matches(reader.ForData(scope), kind));
        Assert.False(reader.HasPermit(kind));
        Assert.False(GameCommandProfile.SupportsAny(reader.ForData(scope)));
        foreach (var row in live.Checks.Where(c => AdvancedTrialPolicy.Includes(kind, c)))
        {
            Assert.False(Accept(live with { Checks = live.Checks.Where(c => c != row).ToArray() }, state, scope));
            var changed = live with { Checks = live.Checks.Select(c => c == row ? c with { Reads = c.Reads + 1 } : c).ToArray() };
            Assert.False(record.CanRestore(reader, Layout, state, scope, kind, changed, changed, record.Resources));
            Assert.False(Accept(live with { Checks = [.. live.Checks, row] }, state, scope));
        }
        foreach (var bad in new[] { record with { Executed = false }, record with { Restored = false },
            record with { Completed = record.Completed - 1 }, record with { Version = 0 }, record with { Fingerprint = null },
            record with { Contract = "" }, record with { ReadShape = "" }, record with { CheckedUtc = DateTime.MaxValue } })
            Assert.False(bad.Matches(reader, kind));
        foreach (var other in Enum.GetValues<AdvancedTrial>().Where(k => k != kind))
            Assert.False(record.Matches(reader, other));
    }

    [Fact]
    public void AllSeventeenTrialsAreDisjointAndTheOriginalBuildRemainsRegistered()
    {
        var original = Reader(0x140000000, 1) with { Verified = true, ExeHash = GameBuildFacts.ExeSha256 };
        Assert.Equal(17, Enum.GetValues<AdvancedTrial>().Length);
        Assert.Equal(8, FeatureRecord.Kinds.Length);
        Assert.Equal(8, FeatureRecord.Kinds.Select(kind => Record(kind).Contract).Distinct().Count());
        foreach (var kind in Enum.GetValues<AdvancedTrial>())
            Assert.NotEqual(FeatureRecord.Kinds.Contains(kind), AdvancedTrialPolicy.ReloadCommand(kind).HasValue);
        foreach (var kind in FeatureRecord.Kinds) Assert.False(Record(kind).Matches(original, kind));
        Assert.Equal(11, Enum.GetValues<GameCommand>().Count(c => GameCommandProfile.Supports(original, c)));
    }

    [Fact]
    public void RuntimeRequiresOriginalSettingsAndAbilityTable()
    {
        var reader = Reader(0x150000000, 2);
        var scope = Scope(reader);
        var live = Report('E');
        var record = Record(AdvancedTrial.Runtime);
        foreach (var mode in GameMemory.RuntimeVerificationModes())
            Assert.False(record.CanRestore(reader, Layout, State(rules: mode), scope, AdvancedTrial.Runtime, live, live, null));
        Assert.False(record.CanRestore(reader, Layout, State(curve: false), scope, AdvancedTrial.Runtime, live, live, null));
        Assert.False(record.CanRestore(reader, Layout, State(), Scope(reader with { ProcessId = 4 }),
            AdvancedTrial.Runtime, live, live, null));
    }

    [Theory]
    [InlineData("Season")]
    [InlineData("Rain")]
    [InlineData("Snow")]
    public void VisualHistoryRequiresActualComparisonAndCurrentResources(string name)
    {
        var kind = Enum.Parse<AdvancedTrial>(name);
        var reader = Reader(0x150000000, 2);
        var live = Report('B');
        var record = Record(kind);
        foreach (var invalid in new[] { record with { Screen = null }, record with { Resources = null },
            record with { Screen = record.Screen! with { Passed = false } },
            record with { Screen = record.Screen! with { Residual = 100 } },
            record with { Screen = record.Screen! with { Regions = 3 } } })
            Assert.False(invalid.Matches(reader, kind));
        foreach (var changed in new[] { null, FeatureRecord.ResourceHash([2], [2]), FeatureRecord.ResourceHash([1], [1]) })
            Assert.False(record.CanRestore(reader, Layout, State(), Scope(reader), kind, live, live, changed));
    }

    [Fact]
    public void FailedIsolationAndSharedRendererChangesOnlyBlockTheirDependents()
    {
        var id = Reader(0x150000000, 2);
        var snapshot = State();
        var review = Scope(id);
        var live = Report('C');
        foreach (var failed in live.Checks)
        {
            var altered = live with { Checks = live.Checks.Select(c => c != failed ? c : c with
                { Verification = c.Verification with { Isolation = new(IsolationState.Failed) } }).ToArray() };
            foreach (var kind in FeatureRecord.Kinds)
            {
                var rec = Record(kind);
                Assert.Equal(!AdvancedTrialPolicy.Includes(kind, failed),
                    rec.CanRestore(id, Layout, snapshot, review, kind, altered, altered, rec.Resources));
            }
        }
    }
}
