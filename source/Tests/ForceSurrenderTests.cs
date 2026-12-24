namespace San14Tenkazu.Tests;

public class ForceSurrenderTests
{
    private static GameSnapshot Game(int secondRuler = 2, int firstRuler = 1, int player = 1) => new TestGame()
        .Force(1, firstRuler, 1).Force(2, secondRuler, 2).Force(3, 3, 3).Force(4, 0, 4).Force(46, 46, 46)
        .City(1, 1).City(2, 2).City(3, 3)
        .Officer(firstRuler, "조조", 1, 1, 1).Officer(secondRuler, "유비", 2, 2, 1)
        .Officer(3, "손권", 3, 3, 1).Officer(46, "이민족", 46, 4, 1).Build(playerForce: player);

    [Fact]
    public void BatchPinsBothRulersAndDeduplicatesSourcesInSelectionOrder()
    {
        var requests = ForceSurrenders.Prepare(Game(), [3, 2, 3], 1);
        Assert.Equal([new ForceSurrenders.Request(3, 3, 1, 1, new(1, 1)), new(2, 2, 1, 1, new(1, 1))], requests);

        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(Game(player: 3), requests[1]));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(45)]
    [InlineData(46)]
    [InlineData(255)]
    public void UnresolvedPlayerCannotSelectOrDispatchSurrender(int player)
    {
        var data = Game(player: player);
        Assert.Null(data.ActivePlayer);
        Assert.False(AdvancedTrialPolicy.PlayerEligible(data, AdvancedTrial.Surrender));
        Assert.Empty(ReloadTarget.Sources(data, AdvancedTrial.Surrender));
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Prepare(data, [2], 1));
        var request = ForceSurrenders.Prepare(Game(), [2], 1).Single();
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(data, request));
    }

    [Fact]
    public void MissingOrContradictoryDistrictCannotIdentifyThePlayerOrEitherRuler()
    {
        var request = ForceSurrenders.Prepare(Game(), [2], 3).Single();
        foreach (int id in new[] { 1, 2, 3 })
        foreach (var fault in new[] { "missing", "number", "force", "vacant", "foreign", "unreadable", "status" })
        {
            var data = Game();
            var record = data.CorpsRecords[id].Data;
            switch (fault)
            {
                case "missing": data.CorpsRecords.Remove(id); break;
                case "number": record[0x11] = 0; break;
                case "force": record[0x10] = 4; break;
                case "vacant": record[0x12] = 0; break;
                case "foreign": record[0x12] = (byte)(id == 1 ? 2 : 1); break;
                case "unreadable": record[0x12] = 77; break;
                case "status": data.OfficerById[id].Data[OfficerFields.StatusOffset] = 6; break;
            }
            Assert.Null(BaseGrants.Ruler(data, id));
            Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(data, request));
            Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Prepare(data, [2], 3));
            if (id != 1) continue;
            Assert.Null(data.ActivePlayer);
            Assert.Empty(ReloadTarget.Sources(data, AdvancedTrial.Surrender));
        }
    }

    [Fact]
    public void PlayerRulerMustRemainActiveInTheSelectedForce()
    {
        var request = ForceSurrenders.Prepare(Game(), [2], 3).Single();
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(Game(firstRuler: 11), request));
        var data = Game();
        OfficerFields.CorpsField.Encode(2).CopyTo(data.OfficerById[1].Data, OfficerFields.CorpsOffset);
        Assert.Null(data.ActivePlayer);
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(data, request));
    }

    [Theory]
    [InlineData(1, 2)] // player force
    [InlineData(2, 2)] // recipient cannot surrender to itself
    [InlineData(4, 1)] // no ruler
    [InlineData(46, 1)] // tribe
    [InlineData(99, 1)] // missing source
    [InlineData(2, 4)] // recipient has no ruler
    [InlineData(2, 46)]
    [InlineData(2, 99)]
    public void InvalidMemberRefusesTheWholeSelection(int source, int target) =>
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Prepare(Game(), [3, source], target));

    [Fact]
    public void EmptySelectionIsRefused() =>
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Prepare(Game(), [], 1));

    [Fact]
    public void ChangedSourceRulerRefusesDispatch()
    {
        var request = ForceSurrenders.Prepare(Game(), [2], 1).Single();
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(Game(secondRuler: 22), request));
    }

    [Fact]
    public void ChangedRecipientRulerRefusesDispatch()
    {
        var request = ForceSurrenders.Prepare(Game(), [2], 1).Single();
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(Game(firstRuler: 11), request));
    }

    [Fact]
    public void SourceBecomingPlayerForceRefusesDispatch()
    {
        var request = ForceSurrenders.Prepare(Game(), [2], 1).Single();
        Assert.Throws<InvalidOperationException>(() => ForceSurrenders.Validate(Game(player: 2), request));
    }
}
