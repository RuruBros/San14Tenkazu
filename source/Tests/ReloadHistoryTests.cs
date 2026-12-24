namespace San14Tenkazu.Tests;

// No process handles or live permissions. Exercise the exact evidence and
// eligibility rules against successive synthetic title/load boundaries.
public sealed class ReloadHistoryTests
{
    private static readonly GameIdentity Registered = new(17, DateTime.UnixEpoch, 0x1000,
        GameNativeFactsNovember2026.ExeSha256, false, TestGame.Classes with { DoctrinePanel = 0x7015 });
    private static readonly GameIdentity Reader = (Registered with { ExeHash = new string('A', 64) })
        .BindReadLayout(s => s != GameSessionReader.Original);
    private static readonly GameLayout Layout = new(GameBuildProfiles.Current.Layout.Tables(0x100000),
        1, 2, 344, 3, 1001, 4, 5, 110, [6], [7], 8, 0, 0x900000);
    private static readonly AdvancedTrial[] Kinds = Enum.GetValues<AdvancedTrial>()
        .Where(k => AdvancedTrialPolicy.ReloadCommand(k).HasValue).ToArray();

    private static GameSessionObservation Session(ulong play, bool title = false)
    {
        var schema = Reader.SessionLayout!;
        return new(title ? GameSessionPhase.Title : GameSessionPhase.Playing, 88, 0,
            [new(1, schema.Root, "CRootState", 0), new(2, schema.Motor, "CMotorGameState", 0),
                title ? new(9, schema.Title, "CTitleState", 0) : new(play, schema.Game, "CGameState", 0)]);
    }

    private static GameSnapshot Sample(ulong play = 3, int player = 1, GamePace pace = GamePace.Paused) =>
        new TestGame().Force(1, 1, 1).Force(2, 2, 2).Force(38, 0)
            .MilitaryPoints(3, 1, 2, 3, 100).City(1, 1, 1).City(2, 2, 2).City(3, 3, 3).Gate(52, 1)
            .Officer(1, "one", 1, 1, 1).Officer(2, "two", 2, 2, 1).Officer(3, "three", 3, 3, 2)
            .Officer(4, "four", 0, 0, 9).Officer(5, "five", 1, 3, 4)
            .Item(1, "hidden", 0, ItemFields.Hidden, 3)
            .Build(playerForce: player, hour: 1, pace: pace, session: Session(play));

    private static CompatibilityReview Review(ulong play, GameLayout layout)
    {
        var sample = TestGame.CompatibilitySample(play);
        return CompatibilityReview.Inspect(Reader, layout, sample, sample, GameCatalog.Empty, _ => true)
            .Complete(new HashSet<GameFeature>(), null, null);
    }

    private static AdvancedReview Report() => TestGame.Stamped(Reader, new(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026,
        DateTime.UnixEpoch.AddDays(1), Kinds.Select((kind, index) =>
            new AdvancedCheck(GameFeature.GameCalls, AdvancedTrialPolicy.ReloadCommand(kind), false,
                AdvancedState.Matched, new string((char)('1' + index), 64), 4, null)).ToArray()));

    private static ReloadEvidence Confirm(AdvancedTrial kind, ulong original = 3)
    {
        var before = CommandWorld.Capture(Sample(original, kind == AdvancedTrial.Demo ? 0 : 1), GameCatalog.Empty);
        var recovery = new CommandRecovery(Reader, original, before);
        recovery.Observe(Reader, Session(original, true));
        recovery.Observe(Reader, Session(original + 1));
        Assert.True(recovery.Confirm(Reader, original + 1, before, before));
        var missing = Report() with { Fingerprints = Report().Fingerprints.Remove(kind) };
        Assert.Throws<InvalidOperationException>(() => ReloadEvidence.FromRecovery(Reader, kind, recovery, missing, missing));
        return ReloadEvidence.FromRecovery(Reader, kind, recovery, Report(), Report());
    }

    private static ReloadEvidenceSet All()
    {
        var history = ReloadEvidenceSet.Empty;
        for (int i = 0; i < Kinds.Length; ++i)
        {
            var previous = history;
            history = history.Add(Reader, Confirm(Kinds[i], (ulong)i + 3));
            Assert.Equal(i, previous.Checks.Count);
            Assert.Equal(i + 1, history.Checks.Count);
        }
        return history;
    }

    [Fact]
    public void NineRestoredResultsAccumulateButNeverGrantAccessToTheReader()
    {
        var all = All();
        Assert.Equal(9, all.Checks.Count);
        Assert.Same(all, all.ForProcess(Reader));
        var review = Review(99, Layout);
        foreach (var (kind, proof) in all.Checks)
        {
            var state = Sample(99, kind == AdvancedTrial.Demo ? 0 : 1);
            Assert.Equal(ReloadAvailability.Ready, proof.Inspect(Reader, Layout, state, review, Report()));
            Assert.NotNull(ReloadTarget.FirstPlan(state, kind, default));
            Assert.False(Reader.HasPermit(kind));
            Assert.False(Reader.ForData(review).HasPermit(kind));
            Assert.False(GameCommandProfile.Supports(Reader, proof.Check.Command!.Value));
        }
        Assert.False(GameCommandProfile.SupportsAny(Reader.ForData(review)));
        Assert.Equal(9, all.Add(Reader, Confirm(AdvancedTrial.Transfer)).Checks.Count);
    }

    [Fact]
    public void AnotherSaveMustUseItsOwnLayoutAndPlayState()
    {
        var next = Layout with { State = 0x900018, CityArray = 0x910000 };
        var proof = Confirm(AdvancedTrial.Transfer);
        var stale = Review(3, Layout);
        var valid = Review(21, next);
        Assert.Equal(ReloadAvailability.Unavailable, proof.Inspect(Reader, next, Sample(21), stale, Report()));
        Assert.Equal(ReloadAvailability.Unavailable, proof.Inspect(Reader, Layout, Sample(21), valid, Report()));
        Assert.Equal(ReloadAvailability.Unavailable, proof.Inspect(Reader, next, Sample(3), valid, Report()));
        Assert.Equal(ReloadAvailability.Unavailable, proof.Inspect(Reader, next, Sample(21), null, Report()));
        Assert.Equal(ReloadAvailability.Ready, proof.Inspect(Reader, next, Sample(21), valid, Report()));
    }

    [Fact]
    public void ReusedPidChangedImageBaseClassesAndMissingGameDropEveryResult()
    {
        var all = All();
        foreach (var id in new GameIdentity?[] { null, Registered, Reader with { ProcessId = 31 },
            Reader with { StartTimeUtc = DateTime.UnixEpoch.AddTicks(1) }, Reader with { ModuleBase = 0x150000000 },
            Reader with { ExeHash = new string('F', 64) }, Reader with { Classes = Reader.Classes with { City = 9 } },
            Reader.ForData(Review(3, Layout)) })
            Assert.Same(ReloadEvidenceSet.Empty, all.ForProcess(id));
        var original = Registered with { Verified = true, ExeHash = GameBuildFacts.ExeSha256 };
        Assert.Throws<InvalidOperationException>(() => all.Add(original, Confirm(AdvancedTrial.Alliance)));
        Assert.Throws<InvalidOperationException>(() => all.Add(Reader.ForData(Review(3, Layout)), Confirm(AdvancedTrial.Alliance)));
        Assert.Equal(11, Enum.GetValues<GameCommand>().Count(c => GameCommandProfile.Supports(original, c)));
        Assert.Equal(11, Enum.GetValues<GameCommand>().Count(c => GameCommandProfile.Supports(Registered, c)));
    }

    [Theory]
    [InlineData("OwnedItems")]
    [InlineData("Alliance")]
    [InlineData("GiveBase")]
    [InlineData("Captivity")]
    [InlineData("Transfer")]
    [InlineData("Revival")]
    [InlineData("Independence")]
    [InlineData("Surrender")]
    [InlineData("Demo")]
    public void ChangedCommandOrFailedUseDoesNotInvalidateOtherProofs(string name)
    {
        var changed = Enum.Parse<AdvancedTrial>(name);
        var all = All();
        var review = Review(3, Layout);
        var report = Report();
        var altered = report with { Checks = report.Checks.Select(c => AdvancedTrialPolicy.Includes(changed, c)
            ? c with { Evidence = new string('F', 64) } : c).ToArray() };
        var normal = Sample();
        var demo = Sample(player: 0);
        foreach (var (kind, proof) in all.Checks)
            Assert.Equal(kind == changed ? ReloadAvailability.Changed : ReloadAvailability.Ready,
                proof.Inspect(Reader, Layout, kind == AdvancedTrial.Demo ? demo : normal, review, altered));
        var left = all.Without(changed);
        Assert.Equal(8, left.Checks.Count);
        Assert.DoesNotContain(changed, left.Checks.Keys);
        Assert.Equal(9, all.Checks.Count);
        Assert.Same(left, left.Without(changed));
    }

    [Fact]
    public void SurrenderSelectionAndRevalidationBothRejectAnUnresolvedPlayer()
    {
        const AdvancedTrial kind = AdvancedTrial.Surrender;
        var proof = Confirm(kind);
        var review = Review(3, Layout);
        var report = Report();
        Assert.True(AdvancedTrialPolicy.Candidate(review, Reader, Layout, Sample(), report, kind));
        Assert.Equal([2], ReloadTarget.Sources(Sample(), kind));
        foreach (var player in new[] { 0, 3, 46, 255 })
        {
            var sample = Sample(player: player);
            Assert.False(AdvancedTrialPolicy.Candidate(review, Reader, Layout, sample, report, kind));
            Assert.Empty(ReloadTarget.Sources(sample, kind));
            Assert.Equal(ReloadAvailability.NeedsPlayer, proof.Inspect(Reader, Layout, sample, review, report));
        }
    }

    [Fact]
    public void SpectatorModeAndMissingTargetsRemainSeparateFromFailedEvidence()
    {
        var all = All();
        var report = Report();
        var review = Review(3, Layout);
        var demo = Sample(player: 0);
        var regular = Sample();
        var empty = new TestGame().Build(playerForce: 1, hour: 1, pace: GamePace.Paused, session: Session(3));
        foreach (var (kind, proof) in all.Checks)
        {
            Assert.Equal(kind == AdvancedTrial.Demo ? ReloadAvailability.Ready : ReloadAvailability.NeedsPlayer,
                proof.Inspect(Reader, Layout, demo, review, report));
            Assert.Equal(kind == AdvancedTrial.Demo ? ReloadAvailability.NeedsDemo : ReloadAvailability.Ready,
                proof.Inspect(Reader, Layout, regular, review, report));
            Assert.Null(ReloadTarget.FirstPlan(empty, kind, default));
            Assert.Equal(ReloadAvailability.Unavailable,
                proof.Inspect(Reader, Layout, Sample(3, 1, GamePace.Running), review, report));
        }
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => ReloadTarget.FirstPlan(regular, AdvancedTrial.Transfer, cancel.Token));
    }

    [Fact]
    public void NoProofFromTitleOnlyMismatchedStateChangedReadsOrUnrelatedRows()
    {
        var state = CommandWorld.Capture(Sample(), GameCatalog.Empty);
        var run = new CommandRecovery(Reader, 3, state);
        var report = Report();
        var kind = AdvancedTrial.Alliance;
        run.Observe(Reader, Session(3, true));
        Assert.Throws<InvalidOperationException>(() => ReloadEvidence.FromRecovery(Reader, kind, run, report, report));
        run.Observe(Reader, Session(4));
        Assert.True(run.Confirm(Reader, 4, state, state));
        Assert.Throws<InvalidOperationException>(() => ReloadEvidence.FromRecovery(Registered, kind, run, report, report));
        Assert.Throws<InvalidOperationException>(() => ReloadEvidence.FromRecovery(Reader, AdvancedTrial.Camera, run, report, report));
        foreach (var rows in new[] { Array.Empty<AdvancedCheck>(), report.Checks.Concat(report.Checks).ToArray(),
            report.Checks.Select(c => c with { Reads = c.Reads + 1 }).ToArray(),
            report.Checks.Select(c => c with { State = AdvancedState.Different }).ToArray() })
            Assert.Throws<InvalidOperationException>(() => ReloadEvidence.FromRecovery(Reader, kind, run, report, report with { Checks = rows }));
        Assert.False(run.Confirm(Reader, 4, state, state));
        Assert.Throws<InvalidOperationException>(() => ReloadEvidence.FromRecovery(Reader, kind, run, report, report));
    }
}
