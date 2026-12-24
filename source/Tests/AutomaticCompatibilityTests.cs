namespace San14Tenkazu.Tests;

public sealed class AutomaticCompatibilityTests
{
    private static GameIdentity Reader(bool november = true) =>
        new GameIdentity(-1, DateTime.UnixEpoch, 0x140000000, new string('D', 64), false,
            TestGame.Classes with { DoctrinePanel = 0x7015 })
            .BindReadLayout(l => (l == GameSessionReader.Original) != november);

    private static readonly GameLayout Layout = new(GameBuildProfiles.Current.Layout.Tables(0x100000),
        1, 2, 344, 3, 1001, 4, 5, 110, [6], [7], 8, 0, 9);
    private static readonly string Dataset = new('A', 64);
    private static readonly HashSet<GameFeature> AllRules = CompatibilityReview.Rules.Select(r => r.Feature).ToHashSet();

    private static CompatibilityReview Probe(Func<GameDataGuard, bool>? passes = null, GameSnapshot? second = null) =>
        CompatibilityReview.Inspect(Reader(), Layout, TestGame.CompatibilitySample(), second ?? TestGame.CompatibilitySample(), GameCatalog.Empty, passes ?? (_ => true));

    [Fact]
    public void UniqueSessionIsNotAnApprovalAndOriginalHasNoFieldProof()
    {
        var raw = Reader();
        Assert.True(raw.ReadOnly);
        Assert.Empty(raw.DataProfile!.Fields);
        Assert.Null(CompatibilityReview.Reference(Reader(false)));
        Assert.Null(CompatibilityReview.Reference(raw.BindReadLayout(_ => true)));
        Assert.Null(CompatibilityReview.Reference(raw.BindReadLayout(_ => false)));
        foreach (var edition in GameBuildProfiles.Editions)
        {
            var registered = raw with { ExeHash = edition.Native.ExeSha256, Verified = edition.Data is null };
            Assert.Same(edition, registered.Edition);
            Assert.Null(CompatibilityReview.Reference(registered));
        }
    }

    [Fact]
    public void ApprovalIsLimitedToScalarDataAndIndependentRules()
    {
        var review = Probe().Complete(AllRules, Dataset, null);
        var reader = Reader();
        var id = reader.ForData(review);
        Assert.True(reader.ReadOnly);
        Assert.Null(id.Modules);
        Assert.Null(id.Edition);
        Assert.True(review.Profile.Supports(CityFields.Gold));
        Assert.True(review.Profile.Supports(CountyFields.Population));
        Assert.True(review.Profile.Supports(GateFields.Troops));
        Assert.True(review.Profile.Supports(FacilityFields.Durability));
        Assert.True(review.Profile.Supports(OfficerFields.Merit));
        Assert.True(review.Profile.Supports(OfficerFields.Loyalty));
        Assert.All(OfficerFields.Abilities, f => Assert.True(review.Profile.Supports(f)));
        Assert.False(review.Profile.Supports(OfficerFields.Spouse));
        Assert.False(review.Profile.Supports(CityFields.Governor));
        Assert.False(review.Profile.Supports(PlayRecordFields.Unlocks1));
        Assert.False(review.Profile.Supports(CorpsFields.MilitaryPoints));
        Assert.Equal(CompatibilityHold.Sample, review.FieldResults[UnitFields.Troops]);
        Assert.All(AllRules, f => Assert.True(GameCapabilities.Inspect(id, f).CanAttempt));
        foreach (var feature in new[] { GameFeature.GameCalls, GameFeature.RuntimeAbilities, GameFeature.RuntimeTraits,
            GameFeature.TraitList, GameFeature.AiTrees, GameFeature.Environment, GameFeature.Seasons })
            Assert.False(GameCapabilities.Inspect(id, feature).CanAttempt);
        Assert.False(RuntimeRuleBuildProfile.Supports(id));
        Assert.False(GameCommandProfile.SupportsAny(id));
        Assert.Throws<InvalidDataException>(() => GameMemory.Apply(id,
            [new(RecordKind.Officer, 123, [], "unreviewed", [new(OfficerFields.Spouse, 2)])]));
    }

    [Fact]
    public void IndependentGuardFailureDoesNotContaminateUnrelatedFields()
    {
        var reference = CompatibilityReview.Reference(Reader())!;
        var guard = reference.Fields[CityFields.Gold];
        var dependency = reference.Fields[OfficerFields.Merit].Dependencies.First();
        var review = Probe(g => g != guard && g != dependency);
        Assert.Equal(CompatibilityHold.Code, review.FieldResults[CityFields.Food]);
        Assert.Equal(CompatibilityHold.Code, review.FieldResults[OfficerFields.Loyalty]);
        Assert.Equal(CompatibilityHold.None, review.FieldResults[CountyFields.Population]);
        Assert.Equal(CompatibilityHold.None, review.FieldResults[CityFields.Scale]);
    }

    [Fact]
    public void ChangingFieldAndMissingCurveAreHeldWithoutBlockingOtherValues()
    {
        var second = TestGame.CompatibilitySample(curve: false);
        CityFields.Food.Encode(500).CopyTo(second.Cities[1].Data, CityFields.Food.Offset);
        var review = Probe(second: second);
        Assert.Equal(CompatibilityHold.Sample, review.FieldResults[CityFields.Food]);
        Assert.Equal(CompatibilityHold.None, review.FieldResults[CityFields.Gold]);
        Assert.Equal(CompatibilityHold.None, review.FieldResults[OfficerFields.Loyalty]);
        Assert.All(OfficerFields.Abilities, f => Assert.Equal(CompatibilityHold.Curve, review.FieldResults[f]));
    }

    [Fact]
    public void ChangedSessionProcessClockOrStorageCannotReuseAnApproval()
    {
        Assert.Throws<InvalidOperationException>(() => Probe(second: TestGame.CompatibilitySample(4)));
        Assert.Throws<InvalidOperationException>(() => Probe(second: TestGame.CompatibilitySample(pace: GamePace.Running)));
        var inspection = Probe();
        var reader = Reader();
        Assert.Throws<InvalidDataException>(() => (reader with { ProcessId = 23 }).ForData(inspection));
        Assert.Throws<InvalidDataException>(() => (reader with { ExeHash = new string('A', 64) }).ForData(inspection));
        var review = inspection.Complete(AllRules, Dataset, null);
        Assert.False(review.Scope.Matches(reader, Layout with { State = 45 }, TestGame.CompatibilitySample().Session));
        Assert.False(review.Scope.Matches(reader, Layout, TestGame.CompatibilitySample(7).Session));
        Assert.False(review.Scope.Matches(reader with { StartTimeUtc = DateTime.Now }, Layout, TestGame.CompatibilitySample().Session));
        Assert.Throws<InvalidOperationException>(() => review.Complete(AllRules, Dataset, null));
        Assert.Throws<InvalidDataException>(() => GameMemory.Apply(reader.ForData(inspection),
            [new(RecordKind.City, 123, [], "probe", [new(CityFields.Gold, 2)])], expectedLayout: Layout));
    }

    [Fact]
    public void AbilityRequiresStablePairedExperienceAndCurrentGrowth()
    {
        var second = TestGame.CompatibilitySample();
        var f = OfficerFields.ExperienceOf(OfficerFields.Strength);
        var bytes = second.Officers[0].Data;
        f.Encode(f.Read(bytes) + 1).CopyTo(bytes, f.Offset);
        var review = Probe(second: second);
        Assert.False(review.Profile.Supports(OfficerFields.Strength));
        Assert.False(review.Profile.Supports(f));
        Assert.True(review.Profile.Supports(OfficerFields.Leadership));
    }

    [Fact]
    public void ApprovedEditsAndUndoPreserveUnrelatedBytesInMemoryFixture()
    {
        var data = TestGame.CompatibilitySample(units: true);
        var review = CompatibilityReview.Inspect(Reader(), Layout, data, TestGame.CompatibilitySample(units: true),
            GameCatalog.Empty, _ => true).Complete(AllRules, Dataset, null);
        var city = data.Cities[1];
        var unit = data.Units[0];
        var officer = data.Officers[0];
        var ability = OfficerFields.Strength;
        RecordEdit[] edits =
        [
            new(RecordKind.City, city.Address, city.Data, "city", [new(CityFields.Gold, 100)]),
            new(RecordKind.Unit, unit.Address, unit.Data, "unit", [new(UnitFields.Troops, 1200)]),
            new(RecordKind.Officer, officer.Address, officer.Data, "officer",
                [new(ability, 60), OfficerFields.ExperienceFor(officer.Data, ability, 60)])
        ];
        ProfiledEdits.RequireFields(review.Profile, edits);
        ProfiledEdits.RequireCurrentRecords(data, edits);
        var memory = new FakeMemory(data);
        GameMemory.Apply(memory, TestGame.Classes, edits);
        foreach (var edit in edits)
        {
            var expected = (byte[])edit.Expected.Clone();
            foreach (var change in edit.Changes) change.Field.Encode(change.Value).CopyTo(expected, change.Field.Offset);
            Assert.Equal(expected, memory[edit.Address]);
        }
        var undo = Undo.Of(edits);
        ProfiledEdits.RequireFields(review.Profile, undo);
        ProfiledEdits.RequireCurrentRecords(data.With(edits), undo);
        GameMemory.Apply(memory, TestGame.Classes, undo);
        foreach (var edit in edits) Assert.Equal(edit.Expected, memory[edit.Address]);
    }

    [Fact]
    public void SharedCodecAndIndividualTableChangesHaveDifferentScopes()
    {
        var guards = CompatibilityReview.Reference(Reader())!.RuleGuards;
        var formation = guards.Required(GameFeature.RuleTables);
        var tactics = guards.Required(GameFeature.Tactics);
        var shared = formation.Intersect(tactics).First();
        Assert.True(Probe(g => g != shared).Profile.RuleGuards.IsDefaultOrEmpty);
        var local = formation.Except(tactics).First();
        var review = Probe(g => g != local).Complete(AllRules, Dataset, null);
        Assert.False(review.Profile.RuleGuards.Supports(GameFeature.RuleTables));
        Assert.True(review.Profile.RuleGuards.Supports(GameFeature.Tactics));
        Assert.Equal(tactics, review.Profile.RuleGuards.Required(GameFeature.Tactics));
        Assert.True(Probe().Complete(AllRules, null, "no dataset").Profile.RuleGuards.IsDefaultOrEmpty);
    }

    [Fact]
    public void RuleOnlyApprovalAndSettingsImportNeverGrantRuntimeOrOtherTables()
    {
        var fields = CompatibilityReview.Reference(Reader())!.Fields.Values.ToHashSet();
        var review = Probe(g => !fields.Contains(g)).Complete(new HashSet<GameFeature> { GameFeature.Tactics }, Dataset, null);
        var id = Reader().ForData(review);
        Assert.False(GameCapabilities.Inspect(id, GameFeature.DataWrite).CanAttempt);
        Assert.True(GameCapabilities.Inspect(id, GameFeature.Tactics).CanAttempt);
        Assert.False(GameCapabilities.Inspect(id, GameFeature.RuleTables).CanAttempt);
        var policy = SettingsMigrationPolicy.ForRules(review);
        var fixture = new TacticFixture();
        var target = fixture.Formations.Snapshot().Baseline(id.ExeHash).AddTactics(fixture.Snapshot());
        var formation = target.Defaults.First(d => d.Key.Table == "formation");
        var tactic = TacticRules.Key(1, TacticRules.Field("amount1"));
        foreach (var edition in GameBuildProfiles.Editions)
        {
            var source = (target with { Build = edition.Native.ExeSha256 }).WithChanges([
                new(formation.Key, formation.Value, 20), new(tactic, target.Default(tactic), 71)]);
            Assert.Throws<InvalidDataException>(() => SettingsMigration.PlanRules(source, target));
            var plan = SettingsMigration.PlanRules(source, target, policy);
            Assert.Contains(formation.Key, plan.Unavailable);
            Assert.Throws<InvalidDataException>(() => plan.Resolve());
            var result = plan.Resolve(new HashSet<RuleKey>());
            Assert.False(result.AutoApply);
            Assert.Equal(71, result.Desired(tactic));
            Assert.Equal(formation.Value, result.Desired(formation.Key));
            Assert.Throws<InvalidDataException>(() => policy.Require(source.Build, target.Build, true));
            Assert.Throws<InvalidDataException>(() => policy.Require(target.Build, source.Build, false));
        }
    }
}
