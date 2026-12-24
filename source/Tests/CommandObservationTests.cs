namespace San14Tenkazu.Tests;

public sealed class CommandObservationTests
{
    private static TestGame World(int owner = 1, int ruler = 2, int status = 4, int home = 1) =>
        new TestGame().Force(1, 1, 1).Force(2, ruler, 2).City(1, 1, 1).City(2, 2, 2).City(3, owner, status == 6 ? 0 : 3)
            .Officer(1, "one", 1, 1, 1).Officer(2, "two", 2, 2, ruler is 0 or 0xFFFF ? 6 : 1)
            .Officer(3, "three", 1, home, status)
            .Item(1, "item", 1);

    private static GameSnapshot Snap(TestGame g, int player = 1, int hour = 1, ulong session = 30) =>
        g.Build(playerForce: player, hour: hour, session: new(GameSessionPhase.Playing, 1, 0,
            [new(1, 1, "root", 0), new(2, 2, "motor", 0), new(session, 3, "game", 0)]));

    [Fact]
    public void ZeroedPartialOrUnreadableGateTablesCannotProveSurrender()
    {
        var g = World();
        for (int i = GameMemory.GateFirst; i <= GameMemory.GateLast; i++) g.Gate(i, 1);
        var data = Snap(g);
        var slots = data.Gates.Select(gate => gate.Address).ToArray();
        Assert.True(CommandObservation.CompleteGates(slots, data));
        Assert.False(CommandObservation.CompleteGates(null, data));
        Assert.False(CommandObservation.CompleteGates(new ulong[slots.Length], Snap(World())));
        Assert.False(CommandObservation.CompleteGates(slots[..^1], data));
        Assert.False(CommandObservation.CompleteGates(slots, Snap(World().Gate(GameMemory.GateFirst, 1))));
        slots[0] += 8;
        Assert.False(CommandObservation.CompleteGates(slots, data));
        slots[0] -= 8;
        var first = data.Gates[0];
        data.Gates[0] = first with { Id = first.Id + 1 };
        Assert.False(CommandObservation.CompleteGates(slots, data));
        data.Gates[0] = first with { Building = null };
        Assert.False(CommandObservation.CompleteGates(slots, data));
    }

    private static void Verify(GameCommand kind, object target, GameSnapshot before, GameSnapshot after)
    {
        Assert.True(CommandObservation.Confirm(kind, target, before, after, kind == GameCommand.Camera));
        Assert.False(CommandObservation.Confirm(kind, target, before, before, false));
        Assert.False(CommandObservation.Confirm(kind, new object(), before, after, true));
        Assert.False(CommandObservation.Confirm(kind, target, before, Snap(World(), session: 31), true));
    }

    [Fact]
    public void CameraRequiresArrivalInTheSameWorld()
    {
        var before = Snap(World());
        Verify(GameCommand.Camera, 0, before, Snap(World()));
        Assert.False(CommandObservation.Confirm(GameCommand.Camera, GameMemory.TileCount, before, before, true));
        Assert.False(CommandObservation.Confirm(GameCommand.Camera, 0, before, Snap(World(), hour: 2), true));
        Assert.False(CommandObservation.Confirm(GameCommand.Camera, 0, before, Snap(World(), player: 2), true));
    }

    [Fact]
    public void CalendarRequiresTargetAndStableHour()
    {
        var target = new GameCalendarDate(203, 4, 1);
        Verify(GameCommand.Calendar, target, Snap(World()), Snap(World().AtDate(target)));
        Assert.False(CommandObservation.Confirm(GameCommand.Calendar, target, Snap(World()), Snap(World().AtDate(target), hour: 2), false));
    }

    [Fact]
    public void DemoChecksSelectedPlayer() =>
        Verify(GameCommand.Demo, new CommandObservation.Demo(1), Snap(World(), player: 0), Snap(World()));

    [Fact]
    public void BaseRequiresNewOwnerAndRuler() =>
        Verify(GameCommand.GiveBase, new CommandObservation.Grant(3, 2, 2), Snap(World(owner: 0)), Snap(World(owner: 2)));

    [Fact]
    public void OwnershipChecksTheChangedItem()
    {
        var data = Snap(World());
        var item = data.Items.Single();
        RecordEdit[] edits = [new(RecordKind.Item, item.Address, item.Data, "item", [new(ItemFields.Owner, 2)])];
        Verify(GameCommand.OwnedItems, edits, data, data.With(edits));
        Assert.False(CommandObservation.Confirm(GameCommand.OwnedItems, edits, data, Snap(new TestGame()), false));
    }

    [Fact]
    public void AgreementRequiresBothTargets()
    {
        var data = Snap(World());
        RecordEdit[] edits = [..new[] { 1, 2 }.Select(id =>
        {
            var force = data.ForceRecords[id];
            return new RecordEdit(RecordKind.Force, force.Address, force.Data, "force", [new(ForceFields.Agreement(3 - id), 5)]);
        })];
        Verify(GameCommand.Alliance, edits, data, data.With(edits));
        Assert.False(CommandObservation.Confirm(GameCommand.Alliance, edits, data, data.With([edits[0]]), false));
    }

    [Fact]
    public void UnresolvedOwnershipIsNeitherNeutralNorCaptureEvidence()
    {
        var before = Snap(World());
        var capture = new OfficerCaptivity.Request(3, 2);
        var invalid = Snap(World(status: 6, home: 2).MilitaryPoints(2, 2, 0, 2, 100).Gate(52, 0));
        Assert.Null(invalid.CityOwner(2));
        Assert.Equal(0, OfficerCaptivity.BaseForce(invalid, 2));
        Assert.False(CommandObservation.Confirm(GameCommand.Captivity, capture, before, invalid, false));
        Assert.DoesNotContain(2, ReloadTarget.Sources(invalid, AdvancedTrial.GiveBase));
        Assert.NotNull(BaseGrants.Refusal(invalid, 2, 1));
        Assert.Null(BaseGrants.Refusal(invalid, 52, 1));
        invalid.Gates[0] = invalid.Gates[0] with { Building = null };
        Assert.NotNull(BaseGrants.Refusal(invalid, 52, 1));
        var data = Snap(World().MilitaryPoints(2, 2, 1, 0, 100));
        Assert.Equal(2, data.CityOwner(2));
        Assert.Null(data.ServingForce(data.OfficerById[2]));
        data.CorpsRecords.Remove(2);
        Assert.Null(data.CityOwner(2));
        Assert.DoesNotContain(2, ReloadTarget.Sources(data, AdvancedTrial.GiveBase));
        Assert.False(CommandObservation.Confirm(GameCommand.GiveBase, new CommandObservation.Grant(2, 1, 1),
            data, Snap(World().City(2, 1)), false));
        Assert.Contains(2, ReloadTarget.Sources(Snap(World().City(2, 0)), AdvancedTrial.GiveBase));
    }

    [Fact]
    public void CaptureRequiresTheCaptorBase() =>
        Verify(GameCommand.Captivity, new OfficerCaptivity.Request(3, 2), Snap(World()), Snap(World(status: 6, home: 2)));

    [Fact]
    public void CapturedLeaderRequiresARealSuccessorOrAnEmptyDistrict()
    {
        GameSnapshot District(bool captured, int leader, bool merged = false, int number = 2) => Snap(
            World(status: captured ? 6 : 2, home: captured ? 2 : 3)
                .MilitaryPoints(3, 1, number, leader, 100).With(3, OfficerFields.CorpsField, 3)
                .City(3, merged ? 1 : 3, leader).Officer(4, "four", merged ? 1 : 3, 3, leader == 4 ? 2 : 4));
        var before = District(false, 3);
        object request = new ReloadTarget(AdvancedTrial.Captivity, 3, 2).Prepare(before);
        bool Matches(GameSnapshot state) => CommandObservation.Confirm(GameCommand.Captivity, request, before, state, false);
        Assert.True(Matches(District(true, 4)));
        Assert.True(Matches(District(true, 0, true)));
        Assert.False(Matches(District(true, 0)));
        Assert.False(Matches(District(true, 4, number: 0)));
        Assert.False(Matches(District(true, 2)));
        Assert.False(Matches(District(true, 99)));
        var stillLeader = District(true, 3);
        CityFields.Governor.Encode(4).CopyTo(stillLeader.Cities[3].Data, CityFields.GovernorOffset);
        Assert.False(Matches(stillLeader));
        var unreadable = District(true, 4);
        unreadable.CorpsRecords.Remove(3);
        Assert.False(Matches(unreadable));
    }

    [Fact]
    public void CaptivityRejectsEveryRemainingOrUnreadableAppointment()
    {
        TestGame Sample(bool captured) => World(status: captured ? 6 : 3, home: captured ? 2 : 3).Gate(52, 1);
        var before = Snap(Sample(false).Strategist(1, 3).Policy(1, 0, (3, 2)));
        var request = new ReloadTarget(AdvancedTrial.Captivity, 3, 2).Prepare(before);
        bool Matches(GameSnapshot state) => CommandObservation.Confirm(GameCommand.Captivity, request, before, state, false);
        Assert.True(Matches(Snap(Sample(true))));
        Assert.False(Matches(Snap(Sample(true).Strategist(1, 3))));
        Assert.False(Matches(Snap(Sample(true).Policy(1, 1, (3, 0)))));
        Assert.False(Matches(Snap(Sample(true).City(3, 1, 3))));
        foreach (int at in new[] { 0xCA, 0xCC, 0x36, CityFields.GovernorOffset })
        {
            var after = Snap(Sample(true));
            byte[] Record(GameSnapshot s) => at switch
            {
                0x36 => s.Counties.Single().Data,
                CityFields.GovernorOffset => s.Gates.Single().Data,
                _ => s.Cities[3].Data
            };
            Record(before)[at] = 3;
            Record(after)[at] = 3;
            Assert.False(Matches(after));
            Record(after)[at] = 0;
            Assert.True(Matches(after));
        }
        Assert.False(Matches(Snap(World(status: 6, home: 2))));
    }

    [Fact]
    public void CaptivityRejectsTheOriginalBaseIfAnotherForceNowOwnsIt()
    {
        var before = Snap(World());
        var target = new ReloadTarget(AdvancedTrial.Captivity, 3, 2).Prepare(before);
        var after = Snap(World(status: 6, home: 2).City(2, 1).City(4, 2)
            .With(2, OfficerFields.BaseField, 4).With(2, OfficerFields.PlaceField, 4));
        Assert.Contains(OfficerCaptivity.Targets(after), t => t.Force == 2 && t.Base == 4);
        Assert.False(CommandObservation.Confirm(GameCommand.Captivity, target, before, after, false));
    }

    [Fact]
    public void SurrenderNeedsCompleteDistrictReadsIncludingUnusedSlots()
    {
        var game = World();
        for (int i = 3; i < GameBuildFacts.Memory.ForceCount; i++) game.MilitaryPoints(i, 1, 0, 0, 0);
        var data = Snap(game);
        ulong[] slots = [0, .. data.CorpsRecords.OrderBy(r => r.Key).Select(r => r.Value.Address)];
        Assert.True(CommandObservation.CompleteCorps(slots, data));
        Assert.False(CommandObservation.CompleteCorps(null, data));
        Assert.False(CommandObservation.CompleteCorps(slots[..^1], data));
        slots[3] += 8;
        Assert.False(CommandObservation.CompleteCorps(slots, data));
        slots[3] -= 8;
        data.CorpsRecords.Remove(3);
        Assert.False(CommandObservation.CompleteCorps(slots, data));
    }

    [Fact]
    public void SurrenderRejectsSurvivingDistrictsAndServingOfficersIndependently()
    {
        var before = Snap(World().MilitaryPoints(3, 2, 2, 3, 10).With(3, OfficerFields.CorpsField, 3)
            .With(3, OfficerFields.StatusField, 2));
        var request = new ReloadTarget(AdvancedTrial.Surrender, 2, 1).Prepare(before);
        bool Matches(GameSnapshot state) => CommandObservation.Confirm(GameCommand.Surrender, request, before, state, false);
        TestGame Received(int leader = 0, int status = 6, int corps = 3) =>
            World(ruler: 0, status: status).City(2, 1).MilitaryPoints(3, 2, 2, leader, 0)
                .With(3, OfficerFields.CorpsField, corps);
        Assert.True(Matches(Snap(Received())));
        Assert.True(Matches(Snap(Received(status: 5, corps: 0))));
        Assert.True(Matches(Snap(Received(status: 4, corps: 1))));
        Assert.False(Matches(Snap(Received(3, 2))));
        Assert.False(Matches(Snap(Received(99, 5, 0))));
        Assert.False(Matches(Snap(Received(status: 4))));
        Assert.False(Matches(Snap(Received(status: 4, corps: 0))));
        Assert.False(Matches(Snap(Received().City(4, 5))));
        var partial = Snap(Received());
        partial.CorpsRecords.Remove(3);
        Assert.False(Matches(partial));
    }

    [Fact]
    public void SurrenderChecksCountyOwnershipEvenWithAStaleGateCorps()
    {
        var before = Snap(World().Gate(52, 2));
        var request = new ReloadTarget(AdvancedTrial.Surrender, 2, 1).Prepare(before);
        TestGame Received() => World(ruler: 0).City(2, 1);
        bool Matches(GameSnapshot state) => CommandObservation.Confirm(GameCommand.Surrender, request, before, state, false);
        Assert.False(Matches(Snap(Received())));
        Assert.False(Matches(Snap(Received().Gate(52, 0))));
        var gate = Snap(Received().Gate(52, 2));
        Assert.False(Matches(gate));
        var county = gate.County(gate.TileCounties[gate.Gates.Single().Tile])!;
        gate.TileOwners[county.CenterTile] = 1;
        Assert.True(Matches(gate));
        gate.TileOwners[county.CenterTile] = 3;
        Assert.False(Matches(gate));
        gate.TileCounties[gate.Gates.Single().Tile] = 0;
        Assert.False(Matches(gate));
    }

    [Fact]
    public void TransferSelectionAndPlanRequireTheActualGateOwnerAndActiveDistrict()
    {
        var data = Snap(World(status: 2, home: 3).MilitaryPoints(3, 1, 2, 3, 0)
            .With(3, OfficerFields.CorpsField, 3).City(3, 3, 3).Gate(52, 1));
        var target = new ReloadTarget(AdvancedTrial.Transfer, 3, 52);
        var gate = data.Gates.Single();
        var county = data.County(data.TileCounties[gate.Tile])!;
        bool Offered() => Transfers.Targets(data).Any(t => t.Bases.Any(b => b.Base == 52));
        EditPlan Plan() => Transfers.Plan(data, data.OfficerById[3], Transfer.Move, 52);
        Assert.True(Offered());
        Assert.False(Plan().Refused);
        Assert.IsType<CommandObservation.Move>(target.Prepare(data));
        void Rejected()
        {
            Assert.False(Offered());
            Assert.True(Plan().Refused);
            Assert.DoesNotContain(52, target.Destinations(data));
            Assert.Throws<InvalidOperationException>(() => target.Prepare(data));
        }
        data.TileOwners[county.CenterTile] = 2;
        Rejected();
        data.TileOwners[county.CenterTile] = 0;
        Rejected();
        data.TileOwners[county.CenterTile] = 1;
        data.TileCounties[gate.Tile] = 0;
        Rejected();
        data.TileCounties[gate.Tile] = (ushort)county.Index;
        data.CorpsRecords[1].Data[0x11] = 0;
        Rejected();
    }

    [Fact]
    public void LeaderMoveRequiresSuccessionOrAConfirmedMergeAndReleaseOfTheOldPost()
    {
        GameSnapshot District(bool moved, int leader, int owner, int governor) => Snap(
            new TestGame().Force(1, 1, 1, 3).MilitaryPoints(1, 1, 1, 1, 100).MilitaryPoints(3, 1, 2, leader, 100)
                .City(1, 1, 1).City(3, owner, governor).Officer(1, "one", 1, 1, 1)
                .Officer(3, "three", moved ? 1 : 3, moved ? 1 : 3, moved ? 4 : 2)
                .Officer(4, "four", owner, 3, leader == 4 ? 2 : 4));
        var before = District(false, 3, 3, 3);
        var request = new ReloadTarget(AdvancedTrial.Transfer, 3, 1).Prepare(before);
        bool Matches(GameSnapshot state) => CommandObservation.Confirm(GameCommand.Transfer, request, before, state, false);
        Assert.True(Matches(District(true, 0, 1, 0)));
        Assert.True(Matches(District(true, 4, 3, 4)));
        Assert.False(Matches(District(true, 3, 3, 0)));
        Assert.False(Matches(District(true, 4, 3, 3)));
        Assert.False(Matches(District(true, 0, 3, 0)));
        Assert.False(Matches(District(true, 99, 3, 0)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0xFFFF)]
    public void SurrenderRequiresAnInactiveSourceAndEveryCityTransferred(int vacant)
    {
        var request = new ForceSurrenders.Request(2, 2, 1, 1, new(1, 1));
        var before = Snap(World(owner: 2));
        var after = Snap(World(ruler: vacant).City(2, 1).MilitaryPoints(2, 2, 0, 0, 0));
        Verify(GameCommand.Surrender, request, before, after);
        bool Matches(GameSnapshot state) => CommandObservation.Confirm(GameCommand.Surrender, request, before, state, false);
        Assert.False(Matches(Snap(World(owner: 2, ruler: 3).Officer(3, "three", 2, 2, 1))));
        Assert.False(Matches(Snap(World(ruler: 3).City(2, 1))));
        Assert.False(Matches(Snap(World(ruler: vacant))));
        Assert.False(Matches(Snap(World(ruler: vacant).City(2, 0))));
        Assert.False(Matches(Snap(World(ruler: vacant).Force(3, 3, 3).City(2, 3))));
        Assert.False(Matches(Snap(World(ruler: vacant).City(2, 1).Force(1, 3, 1))));
        Assert.False(Matches(Snap(World(ruler: vacant).City(2, 1).City(4, 2))));
        var noCity = Snap(World().City(2, 1));
        Assert.DoesNotContain(2, ReloadTarget.Sources(noCity, AdvancedTrial.Surrender));
        Assert.False(CommandObservation.Confirm(GameCommand.Surrender, request, noCity, after, false));
    }

    [Fact]
    public void RevivalMatchesThePlan()
    {
        var data = Snap(World(status: 9));
        var request = new OfficerRevival.Request(3, RevivalMode.Free, 1, 245);
        var plan = OfficerRevival.Plan(data, request);
        Assert.False(plan.Refused);
        Verify(GameCommand.Revival, request, data, data.With(plan.Edits));
    }

    [Fact]
    public void TransferMatchesTheOfficerAndDestination()
    {
        var data = Snap(World());
        var plan = Transfers.Plan(data, data.OfficerById[3], Transfer.Move, 3);
        Assert.False(plan.Refused);
        Verify(GameCommand.Transfer, new CommandObservation.Move(3, "Move", 3), data, data.With(plan.Edits));
    }

    [Fact]
    public void IndependenceChecksTheRulerAndOtherCities()
    {
        var before = Snap(World(status: 3, home: 3));
        var after = Snap(World(owner: 3, status: 1, home: 3).Force(3, 3, 3).With(3, OfficerFields.CorpsField, 3));
        var differentOfficer = Snap(World(owner: 3, status: 3, home: 3).Force(3, 3, 3).Officer(3, "three", 3, 3, 1));
        Assert.Equal(before.OfficerById[3].Address, after.OfficerById[3].Address);
        Assert.NotEqual(before.OfficerById[3].Address, differentOfficer.OfficerById[3].Address);
        var request = new CityIndependence.Request(3, 3, 1, 3, before.Cities[3].Address, before.OfficerById[3].Address);
        Verify(GameCommand.Independence, request, before, after);
        Assert.False(CommandObservation.Confirm(GameCommand.Independence, request, before, differentOfficer, false));
    }
}
