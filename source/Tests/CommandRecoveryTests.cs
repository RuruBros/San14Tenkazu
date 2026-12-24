namespace San14Tenkazu.Tests;

public sealed class CommandRecoveryTests
{
    private static readonly GameIdentity November = new(57, DateTime.UnixEpoch, 0x140000000,
        GameNativeFactsNovember2026.ExeSha256, false, TestGame.Classes);
    private static readonly GameIdentity Original = November with { ExeHash = GameBuildFacts.ExeSha256, Verified = true };
    private static readonly GameIdentity Reader = (November with { ExeHash = new string('B', 64) })
        .BindReadLayout(s => s != GameSessionReader.Original);

    private static GameSessionObservation Session(GameIdentity game, ulong play = 3, bool title = false)
    {
        var schema = game.SessionLayout!;
        return new(title ? GameSessionPhase.Title : GameSessionPhase.Playing, 88, 0,
            [new(1, schema.Root, "CRootState", 0), new(2, schema.Motor, "CMotorGameState", 0),
                title ? new(7, schema.Title, "CTitleState", 0) : new(play, schema.Game, "CGameState", 0)]);
    }

    private static TestGame World() => new TestGame().Force(1, 1, 1).Force(2, 2, 2).Force(38, 0)
        .MilitaryPoints(3, 1, 2, 3, 100).City(1, 1, 1).City(2, 2, 2).City(3, 3, 3).Gate(52, 1)
        .Officer(1, "one", 1, 1, 1).Officer(2, "two", 2, 2, 1).Officer(3, "three", 3, 3, 2)
        .Officer(4, "four", 0, 0, 9).Officer(5, "five", 1, 3, 4)
        .Item(1, "hidden", 0, ItemFields.Hidden, 3).Item(2, "held", 1);

    private static GameSnapshot State(ulong play = 3, int player = 1, TestGame? data = null) =>
        (data ?? World()).Build(playerForce: player, hour: 1, pace: GamePace.Paused, session: Session(November, play));

    private static CommandWorld Capture(GameSnapshot state) => CommandWorld.Capture(state, GameCatalog.Empty);

    [Theory]
    [InlineData(3)]
    [InlineData(33)]
    public void SameProcessRequiresAnObservedTitleAndTwoMatchingSamples(int loaded)
    {
        var first = Capture(State());
        var after = Capture(State((ulong)loaded));
        Assert.Equal(first, after);
        foreach (var id in new[] { Original, November, Reader })
        {
            var run = new CommandRecovery(id, 3, first);
            run.Observe(id, Session(id));
            run.Observe(id, Session(id) with { Phase = GameSessionPhase.Transition, Error = "Active state stack changed during read" });
            Assert.Equal(ReloadPhase.AwaitingTitle, run.Phase);
            run.Observe(id, Session(id, title: true));
            run.Observe(id, Session(id, title: true));
            Assert.Equal(ReloadPhase.AwaitingLoad, run.Phase);
            run.Observe(id, Session(id, (ulong)loaded));
            Assert.Equal(ReloadPhase.Loaded, run.Phase);
            Assert.True(run.Confirm(id, (ulong)loaded, after, after));
            Assert.False(run.Confirm(id, (ulong)loaded, after, after));
        }
    }

    [Fact]
    public void APlayAddressOrDigestAloneCannotProveReload()
    {
        var before = Capture(State());
        foreach (var session in new[] { Session(Reader), Session(Reader, 40), Session(Reader) with { Phase = GameSessionPhase.Title },
            Session(Reader, title: true) with { Stack = 0 }, Session(Reader, title: true) with { Pending = 1 },
            Session(Reader, title: true) with { Error = "read failed" }, Session(Reader, title: true) with { Entries = [] },
            Session(Reader, title: true) with { Phase = GameSessionPhase.Unknown } })
        {
            var run = new CommandRecovery(Reader, 3, before);
            run.Observe(Reader, session);
            run.Observe(Reader, Session(Reader));
            Assert.False(run.Confirm(Reader, 3, before, before));
            run.Observe(Reader, Session(Reader, title: true));
            Assert.Equal(ReloadPhase.Failed, run.Phase);
        }
    }

    [Fact]
    public void ReconnectingOrChangingWorldWhileReadingFailsClosed()
    {
        var before = Capture(State());
        foreach (var other in new[] { Reader with { ProcessId = 58 }, Reader with { StartTimeUtc = DateTime.UtcNow },
            Reader with { ModuleBase = 2 }, Reader with { ExeHash = new string('D', 64) }, November })
        {
            var run = new CommandRecovery(Reader, 3, before);
            run.Observe(Reader, Session(Reader, title: true));
            run.Observe(other, Session(Reader));
            Assert.False(run.Confirm(Reader, 3, before, before));
        }
        var swapped = new CommandRecovery(Reader, 3, before);
        swapped.Observe(Reader, Session(Reader, title: true));
        swapped.Observe(Reader, Session(Reader, 50));
        swapped.Observe(Reader, Session(Reader, 51));
        Assert.False(swapped.Confirm(Reader, 50, before, before));
    }

    [Fact]
    public void SameDatePlayerAndRulersDoNotHideChangesInEitherRead()
    {
        var data = State();
        var before = Capture(data);
        var changed = new List<CommandWorld>
        {
            Capture(State(player: 2)), Capture(State(data: World().With(5, OfficerFields.Loyalty, 61))),
            Capture(State(data: World().City(3, 2))), Capture(State(data: World().AtDate(new(203, 3, 3)))),
            Capture(State(data: World().Item(4, "another", 2))),
            CommandWorld.Capture(data, GameCatalog.Empty with { Policies = [new(1, "policy", "")] })
        };
        data.TileOwners[1] ^= 1;
        changed.Add(Capture(data));
        foreach (var value in changed)
        {
            Assert.NotEqual(before, value);
            foreach (bool first in new[] { false, true })
            {
                var run = new CommandRecovery(Reader, 3, before);
                run.Observe(Reader, Session(Reader, title: true));
                run.Observe(Reader, Session(Reader));
                Assert.False(run.Confirm(Reader, 3, first ? value : before, first ? before : value));
            }
        }
        Assert.Throws<InvalidDataException>(() => Capture(State(0)));
        Assert.Throws<InvalidDataException>(() => Capture(State(data: World().WithoutDate())));
        Assert.Throws<InvalidDataException>(() => Capture(State(data: new TestGame())));
    }

    [Theory]
    [InlineData("OwnedItems", 1, 3)]
    [InlineData("Alliance", 1, 2)]
    [InlineData("GiveBase", 4, 1)]
    [InlineData("Captivity", 5, 2)]
    [InlineData("Transfer", 3, 1)]
    [InlineData("Revival", 4, 2)]
    [InlineData("Independence", 3, 0)]
    [InlineData("Surrender", 2, 1)]
    [InlineData("Demo", 1, 0)]
    public void OnlyTheChosenConcreteRouteIsEligible(string name, int source, int destination)
    {
        var kind = Enum.Parse<AdvancedTrial>(name);
        var target = new ReloadTarget(kind, source, destination);
        Assert.Equal(Enum.Parse<GameCommand>(name), target.Command);
        var state = State(player: kind == AdvancedTrial.Demo ? 0 : 1);
        object request = target.Prepare(state);
        Assert.False(CommandObservation.Confirm(target.Command, request, state, state, false));
        Assert.Throws<InvalidOperationException>(() => (target with { Source = 9999 }).Prepare(state));
        Assert.Throws<InvalidOperationException>(() => (target with { Destination = 9999 }).Prepare(state));
        if (request is RecordEdit[] edits)
        {
            Assert.Equal(kind == AdvancedTrial.Alliance ? 2 : 1, edits.Length);
            ProfiledEdits.RequireFields(November.DataProfile!, edits);
            Assert.True(CommandObservation.Confirm(target.Command, request, state, state.With(edits), false));
        }
        if (request is CommandObservation.Move)
            Assert.True(Transfers.RequiresNative(state, state.OfficerById[source], Transfer.Move));
        if (request is OfficerRevival.Request revival)
        {
            Assert.Equal(RevivalMode.Free, revival.Mode);
            Assert.Equal(state.Date!.Value.Year + 1, revival.DeathYear);
        }
    }

    [Fact]
    public void CannotSubstituteAnAlreadyListedItemOrdinaryMovePlayerSurrenderOrAnotherAction()
    {
        var state = State();
        foreach (var target in new ReloadTarget[]
        {
            new(AdvancedTrial.OwnedItems, 2, 2), new(AdvancedTrial.Alliance, 1, 1), new(AdvancedTrial.Transfer, 5, 1),
            new(AdvancedTrial.Surrender, 1, 2), new(AdvancedTrial.Demo, 1), new(AdvancedTrial.GiveBase, 1, 2),
            new(AdvancedTrial.Captivity, 1, 2), new(AdvancedTrial.Camera, 1), new(AdvancedTrial.Revival, 1, 2)
        }) Assert.Throws<InvalidOperationException>(() => target.Prepare(state));
    }

    [Fact]
    public void EachCommandNeedsItsOwnUnchangedEvidenceAndAReportIsNotAPermit()
    {
        var groups = Enum.GetValues<AdvancedTrial>().Where(k => AdvancedTrialPolicy.ReloadCommand(k).HasValue).ToArray();
        Assert.Equal(9, groups.Length);
        var checks = groups.Select(k => new AdvancedCheck(GameFeature.GameCalls, AdvancedTrialPolicy.ReloadCommand(k),
            false, AdvancedState.Matched, new string('A', 64), 4, null)).ToArray();
        var report = new AdvancedReview(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026, DateTime.UtcNow, checks);
        foreach (var kind in groups)
        {
            var row = Assert.Single(checks, c => AdvancedTrialPolicy.Includes(kind, c));
            Assert.True(AdvancedTrialPolicy.Ready(report, kind));
            Assert.False(AdvancedTrialPolicy.Ready(report with { Checks = [.. checks, row] }, kind));
            foreach (var bad in new[] { row with { Reads = 0 }, row with { Reads = 7 }, row with { Evidence = new string('F', 64) },
                row with { Failure = "missing" }, row with { State = AdvancedState.Changed },
                row with { Verification = row.Verification with { Isolation = IsolationResult.Skipped } } })
                Assert.False(AdvancedTrialPolicy.SameEvidence(report, report with { Checks = [bad] }, kind));
            foreach (var pending in new[] { LiveCheckState.Unconfirmed, LiveCheckState.ReloadRequired, LiveCheckState.ReloadObserved })
                Assert.All(report.Observe(_ => true, LiveCheckState.Passed, pending, kind).Checks,
                    c => Assert.Equal(AdvancedAccess.Blocked, c.Verification.Access));
            var observed = report.Observe(_ => true, LiveCheckState.Passed, LiveCheckState.Passed, kind);
            Assert.Equal(row.Command, Assert.Single(observed.Checks, c => c.Verification.Access == AdvancedAccess.SessionChecks).Command);
            Assert.False(Reader.HasPermit(kind));
            Assert.False(GameCommandProfile.Supports(Reader, row.Command!.Value));
            Assert.Null(GameCommandProfile.ForDispatch(Reader));
            Assert.True(GameCommandProfile.Supports(November, row.Command.Value));
            Assert.True(GameCommandProfile.Supports(Original, row.Command.Value));
        }
    }
}
