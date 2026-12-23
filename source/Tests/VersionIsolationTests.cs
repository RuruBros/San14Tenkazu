using System.Text.Json;

namespace San14Tenkazu.Tests;

public sealed class VersionIsolationTests
{
    [Fact]
    public void BothEditionsUseTheSameTableSchemaButKeepTheirOwnBindings()
    {
        var a = GameBuildProfiles.Current;
        var b = GameBuildProfiles.NovemberNative;
        Assert.Same(a.Layout, b.Layout);
        Assert.NotEqual(a.WorldPointerRva, b.WorldPointerRva);
        Assert.NotEqual(a.UpdateRva, b.UpdateRva);
        Assert.Equal(0x77428UL, a.Layout.Tables(0x10000).Formation - 0x10000);
        Assert.Throws<OverflowException>(() => b.Layout.Tables(ulong.MaxValue));
        using var stream = typeof(GameBuildProfiles).Assembly.GetManifestResourceStream("BuildProfiles.november2026.json")!;
        var memory = System.Text.Json.Nodes.JsonNode.Parse(stream)!["groups"]!["Memory"]!;
        memory["OfficerStride"]!["value"] = 1;
        Assert.Throws<InvalidDataException>(() => GameDataLayout.Resolve(a.LayoutId, JsonSerializer.SerializeToElement(memory)));
    }

    [Fact]
    public void GuardSetsContainOnlyTheirTableAndTheSharedCodec()
    {
        var guards = GameBuildProfiles.FindData(GameSessionTests.UpdateHash)!.RuleGuards;
        var all = guards.Required(null).ToHashSet();
        Assert.Equal(36, all.Count);
        var counts = new Dictionary<GameFeature,int> { [GameFeature.RuleTables]=5, [GameFeature.Tactics]=9,
            [GameFeature.Policies]=6, [GameFeature.Offices]=6, [GameFeature.Ranks]=3, [GameFeature.Doctrines]=3 };
        foreach (var (table, count) in counts)
        {
            var selected = guards.Required(table).ToHashSet();
            Assert.Equal(count + 4, selected.Count);
            Assert.True(selected.IsSubsetOf(all));
            foreach (var other in counts.Keys.Where(f => f != table))
                Assert.Equal(4, selected.Intersect(guards.Required(other)).Count());
        }
        Assert.Throws<InvalidDataException>(() => guards.Required(GameFeature.DataWrite));
        Assert.Throws<InvalidDataException>(() => GameRuleTableProfile.Empty.Required(GameFeature.RuleTables));
    }

    [Fact]
    public void FieldPreflightSharesChecksButPreservesIndependentFields()
    {
        var data = GameBuildProfiles.FindData(GameSessionTests.UpdateHash)!;
        byte[] code = [1, 2, 3];
        var valid = new GameDataGuard(1, code.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(code)));
        var invalid = valid with { Rva = 2 };
        var parent = valid with { Dependencies = [invalid] };
        var fields = data.Fields.Clear().Add(CityFields.Food, valid).Add(CityFields.Gold, valid)
            .Add(OfficerFields.Loyalty, parent).Add(OfficerFields.Merit, parent);
        int calls = 0;
        var held = ProfiledEdits.UnavailableFields(data with { Fields = fields }, g =>
        {
            calls++;
            return g.Rva == 1 ? code : [0, 1, 2];
        });
        Assert.Equal(2, calls);
        Assert.True(held.SetEquals([OfficerFields.Loyalty, OfficerFields.Merit]));
    }

    [Fact]
    public void MissingMilitaryEvidenceHoldsOptionalReadAndRefusesWrite()
    {
        var profile = GameBuildProfiles.FindData(GameSessionTests.UpdateHash)!;
        FieldDef[] fields = [CorpsFields.MilitaryPoints];
        Assert.False(ProfiledEdits.HasCode(profile, fields, _ => []));
        Assert.Throws<InvalidDataException>(() => ProfiledEdits.RequireCode(profile, fields, _ => []));
        Assert.False(ProfiledEdits.HasCode(profile, [fields[0] with { Offset=123 }], _ => throw new Exception()));
        Assert.Throws<OperationCanceledException>(() => ProfiledEdits.HasCode(profile, fields, _ => throw new OperationCanceledException()));
        Assert.DoesNotContain(profile.Fields[CityFields.Gold].RequiredCode, g => g == profile.Fields[fields[0]]);
    }

    [Fact]
    public void ReadOnlyWorldRequiresClockAndEvidenceForEachCoreGroup()
    {
        var game = new TestGame().Force(1,1,1).MilitaryPoints(1,1,1,1,100)
            .Officer(1,"장수",1,1,1).With(1,OfficerFields.Birth,170).With(1,OfficerFields.Debut,190)
            .With(1,OfficerFields.Death,230).Gate(52,1);
        for (int i=1; i<=GameMemory.CityCount; i++) game.City(i,1).Castle(i,1000);
        var data = game.Build(hour:1);
        foreach (var city in data.Cities) CityFields.Scale.Encode(2).CopyTo(city.Data,CityFields.Scale.Offset);
        GameChecks.RequireReadableWorld(data);
        Assert.Throws<InvalidDataException>(() => GameChecks.RequireReadableWorld(game.Build(hour:24)));
        foreach (var city in data.Cities) city.Data[CityFields.Scale.Offset]=0;
        Assert.Throws<InvalidDataException>(() => GameChecks.RequireReadableWorld(data));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImportAcrossEditionsKeepsUnverifiedTablesAndTurnsAutoApplyOff(bool reverse)
    {
        var fixture = new TacticFixture();
        var oldBuild = GameBuildFacts.ExeSha256;
        var newBuild = GameNativeFactsNovember2026.ExeSha256;
        var target = fixture.Formations.Snapshot().Baseline(reverse ? oldBuild : newBuild).AddTactics(fixture.Snapshot());
        var formation = target.Defaults.First(d => d.Key.Table == "formation");
        var tactic = TacticRules.Key(1, TacticRules.Field("amount1"));
        var source = (target with { Build = reverse ? newBuild : oldBuild }).WithChanges([
            new(formation.Key, formation.Value, 20), new(tactic, target.Default(tactic), 71)]);
        target = target.WithChanges([new(formation.Key, formation.Value, 25)]);
        var plan = SettingsMigration.PlanRules(source, target, available: table => table == "tactic");
        Assert.Equal([formation.Key], plan.Unavailable);
        Assert.Single(plan.Changes);
        var result = plan.Resolve(new HashSet<RuleKey>());
        Assert.False(result.AutoApply);
        Assert.Equal(71, result.Desired(tactic));
        Assert.Equal(25, result.Desired(formation.Key));
        Assert.Equal(20, source.Desired(formation.Key));
        Assert.Equal(target.Defaults, result.Defaults);
        var partial = RuleProfile.WithoutFormation(target.Build).AddTactics(fixture.Snapshot());
        var held = SettingsMigration.PlanRules(source, partial);
        Assert.Contains(formation.Key, held.Unavailable);
        Assert.Equal(71, held.Resolve(new HashSet<RuleKey>()).Desired(tactic));
    }

    [Fact]
    public void FormationCanReturnWithoutReplacingSavedTacticValues()
    {
        var fixture = new TacticFixture();
        var key = TacticRules.Key(1, TacticRules.Field("amount1"));
        var saved = RuleProfile.WithoutFormation(fixture.Identity.ExeHash).AddTactics(fixture.Snapshot())
            .WithChanges([new(key, 10, 30)]);
        Assert.False(saved.AutoApply);
        Assert.Equal(30, saved.Desired(key));
        saved.Validate();
        Assert.Throws<InvalidDataException>(() => (saved with { Schema = RuleProfile.CurrentSchema }).Validate());
        Assert.Throws<InvalidDataException>(() => RuleProfile.WithoutFormation(saved.Build).Validate());
        var complete = saved.AddFormation(fixture.Formations.Snapshot());
        Assert.Equal(RuleProfile.CurrentSchema, complete.Schema);
        Assert.Equal(30, complete.Desired(key));
        var held = complete.Reapply(fixture.Formations.Snapshot().Values, table => table == "formation");
        Assert.Empty(held.Apply);
        Assert.Empty(held.Conflicts);
        Assert.Single(complete.Reapply(fixture.Snapshot().Values).Apply);
    }
}
