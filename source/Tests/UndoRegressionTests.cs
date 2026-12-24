namespace San14Tenkazu.Tests;

public sealed class UndoRegressionTests
{
    private static GameIdentity November => new(111, DateTime.UnixEpoch, 0x140000000,
        GameNativeFactsNovember2026.ExeSha256, false, TestGame.Classes);

    [Fact]
    public void FirstWriteBoundaryFollowsValidationAndRunsOnlyOnce()
    {
        var data = new TestGame().Build();
        var city = data.Cities[1];
        var memory = new FakeMemory(data);
        var edit = new RecordEdit(RecordKind.City, city.Address, city.Data, "city",
            [new(CityFields.Gold, 200), new(CityFields.Food, 500)]);
        int calls = 0;
        void Begin()
        {
            Assert.Equal(city.Data, memory[city.Address]);
            calls++;
        }
        GameMemory.ApplyTracked(memory, TestGame.Classes, [], beforeChange: Begin);
        memory.Remove(city.Address);
        Assert.Throws<System.ComponentModel.Win32Exception>(() =>
            GameMemory.ApplyTracked(memory, TestGame.Classes, [edit], beforeChange: Begin));
        Assert.Equal(0, calls);
        memory = new FakeMemory(data);
        Assert.Throws<OperationCanceledException>(() => GameMemory.ApplyTracked(memory, TestGame.Classes, [edit],
            beforeChange: () => throw new OperationCanceledException()));
        Assert.Equal(city.Data, memory[city.Address]);
        GameMemory.ApplyTracked(memory, TestGame.Classes, [edit], beforeChange: Begin);
        Assert.Equal(1, calls);
        Assert.Equal(500, CityFields.Food.Read(memory[city.Address]!));
    }

    [Fact]
    public void UndoUsesTheValueActuallyOverwritten()
    {
        var data = new TestGame().Build();
        var city = data.Cities[1];
        var gold = CityFields.Gold;
        gold.Encode(100).CopyTo(city.Data, gold.Offset);
        var edit = new RecordEdit(RecordKind.City, city.Address, city.Data, "city", [new(gold, 200)]);
        var memory = new FakeMemory(data);
        memory.Set(city.Address, gold, 105);
        var result = GameMemory.ApplyTracked(memory, TestGame.Classes, [edit]);
        Assert.Single(result.Overwritten);
        Assert.Equal(100, gold.Read(edit.Expected));
        var undo = Undo.Of(result.Written);
        var check = Undo.Compare(undo, e => memory[e.Address]);
        Assert.Empty(check.Moved);
        GameMemory.Apply(memory, TestGame.Classes, check.Edits);
        Assert.Equal(105, gold.Read(memory[city.Address]!));
    }

    [Fact]
    public void ConfirmedOverwriteUsesTheObservedValueAndRejectsLaterDrift()
    {
        var data = new TestGame().Build();
        var city = data.Cities[1];
        var gold = CityFields.Gold;
        gold.Encode(100).CopyTo(city.Data, gold.Offset);
        var edit = new RecordEdit(RecordKind.City, city.Address, city.Data, "city", [new(gold, 200)]);
        var undo = Undo.Of([edit]);
        var memory = new FakeMemory(data);
        var now = data.With([edit with { Changes = [new(gold, 205)] }]);
        var confirm = Undo.Compare(undo, e => now.DataAt(e.Kind, e.Address));
        Assert.Single(confirm.Moved);
        Assert.Empty(confirm.KeepingMoved());
        ProfiledEdits.RequireFields(November.DataProfile!, confirm.Edits);
        ProfiledEdits.RequireCurrentRecords(now, confirm.Edits);
        Assert.Equal(200, gold.Read(undo.Single().Expected));
        memory.Set(city.Address, gold, 206);
        var changed = data.With([edit with { Changes = [new(gold, 206)] }]);
        Assert.Throws<StaleEditException>(() => ProfiledEdits.RequireCurrentRecords(changed, confirm.Edits));
        Assert.Throws<StaleEditException>(() => GameMemory.Apply(memory, TestGame.Classes, confirm.Edits));
        Assert.Equal(206, gold.Read(memory[city.Address]!));
        memory.Set(city.Address, gold, 205);
        GameMemory.Apply(memory, TestGame.Classes, confirm.Edits);
        Assert.Equal(100, gold.Read(memory[city.Address]!));
    }

    [Fact]
    public void ProfiledTraitDeletionIsRecordedOnlyAfterValidationAndUndoRetiresIt()
    {
        string root = Directory.CreateTempSubdirectory("trait-undo-").FullName;
        try
        {
            var settings = new RuntimeRuleSettings(true);
            var game = new TestGame().Officer(2, "fixture", 0, 1, 5).With(2, OfficerFields.Ideology, 1);
            for (int i = 0; i < 6; i++) game.With(2, OfficerFields.Personalities[i], i + 1);
            var data = game.Build(settings, originalAbilityTableVerified: true);
            var officer = data.OfficerById[2];
            var layout = new GameLayout(new(0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0), 0,0,0,
                officer.Address - GameMemory.OfficerStride, 2,0,0,0,[],[],0,0,0x1000);
            var file = new RuntimeRulePreferenceFile(root);
            var path = SaveRestoreEdits.PathFor(file.For(November).ReceiptPath(November));
            var memory = new FakeMemory(data);
            var edits = OfficerEdits.Plan(data, 2, new(OfficerFields.Personalities
                .Select(f => new FieldChange(f, 0)).ToList(), null, null, [])).Edits;
            ProfiledEdits.RequireFields(November.DataProfile!, edits);
            ProfiledEdits.RequireCurrentRecords(data, edits);
            Assert.Throws<InvalidOperationException>(() => GameMemory.ApplyWithHistory(memory, November,
                edits, layout, file, () => throw new InvalidOperationException("session changed")));
            Assert.False(File.Exists(path));
            Assert.Equal(officer.Data, memory[officer.Address]);
            var result = GameMemory.ApplyWithHistory(memory, November, edits, layout, file, () => { });
            var history = new SaveRestoreEdits(path, November, layout);
            var cleared = memory[officer.Address]!;
            Assert.True(history.PreservesTraits(officer.Address, cleared));
            Assert.False(File.Exists(SaveRestoreEdits.PathFor(file.ReceiptPath(November))));
            var stream = new byte[GameSaveFile.RecordSize];
            foreach (var (at, offset, length) in GameSaveFile.Segments)
                officer.Data.AsSpan(offset, length).CopyTo(stream.AsSpan(at));
            var saved = new SaveOfficer(1, 2, new byte[5], new int[5], [1,2,3,4,5,6,0,0,0], stream);
            Assert.Single(SaveRestore.Plan(cleared, officer.Address, saved, settings));
            Assert.Empty(SaveRestore.Plan(cleared, officer.Address, saved, settings, history.PreservesTraits(officer.Address, cleared)));
            GameMemory.ApplyWithHistory(memory, November, Undo.Of(result.Written), layout, file, () => { });
            Assert.False(new SaveRestoreEdits(path, November, layout).PreservesTraits(officer.Address, cleared));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KeepingMovedPreservesTheWholeAbilityPairButUndoesOtherChanges(bool growth)
    {
        var settings = new RuntimeRuleSettings(false, growth ? AbilityRuleMode.Growth200 : AbilityRuleMode.Original);
        var data = new TestGame().Officer(1, "fixture", 0, 1, 3).Build(settings, originalAbilityTableVerified: true);
        var officer = data.Officers[0];
        var ability = OfficerFields.Leadership;
        var experience = OfficerFields.ExperienceOf(ability);
        var before = OfficerFields.ExperienceFor(officer.Data, ability, 70, growth);
        before.Field.Encode(before.Value).CopyTo(officer.Data, before.Field.Offset);
        ability.Encode(70).CopyTo(officer.Data, ability.Offset);
        var changes = OfficerEdits.WithExperience([new RecordEdit(RecordKind.Officer, officer.Address,
            officer.Data, "fixture", [new(ability, 80), new(OfficerFields.Loyalty, 95)])], growth);
        var written = data.With(changes);
        var gained = experience.Read(written.Officers[0].Data) + 1;
        var now = written.With([changes.Single() with { Changes = [new(experience, gained)] }]);
        var check = Undo.Compare(Undo.Of(changes), e => now.DataAt(e.Kind, e.Address));
        Assert.Single(check.Moved);
        var kept = check.KeepingMoved();
        Assert.Equal(OfficerFields.Loyalty, Assert.Single(Assert.Single(kept).Changes).Field);
        ProfiledEdits.RequireCurrentRecords(now, kept);
        var memory = new FakeMemory(now);
        GameMemory.Apply(memory, TestGame.Classes, kept);
        var record = memory[officer.Address]!;
        Assert.Equal(80, ability.Read(record));
        Assert.Equal(gained, experience.Read(record));
        Assert.Equal(90, OfficerFields.Loyalty.Read(record));
        Assert.True(OfficerFields.FitsExperience(record, ability, growth));
        ProfiledEdits.RequireCurrentRecords(now, check.Edits);
        var overwrite = new FakeMemory(now);
        GameMemory.Apply(overwrite, TestGame.Classes, check.Edits);
        Assert.Equal(officer.Data, overwrite[officer.Address]);
    }
}
