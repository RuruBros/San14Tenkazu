using System.Runtime.InteropServices;
using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu.Tests;

public sealed partial class AdvancedCompatibilityTests
{
    private static (GameIdentity Reader, CompatibilityReview Review, AdvancedReview Report) CandidateFixture()
    {
        var sample = Identity(true, false);
        var reader = sample with { ModuleBase = 0x1000 };
        var review = CompatibilityReview.Inspect(reader, Layout, TestGame.CompatibilitySample(),
            TestGame.CompatibilitySample(), GameCatalog.Empty, _ => true).Complete(new HashSet<GameFeature>(), null, null);
        var memory = RuntimeSamples(true, RuntimeRuleSettings.Original);
        var report = Inspect(sample, (a, n) => memory[(a, n)]);
        return (reader, review, TestGame.Stamped(reader, report));
    }

    private static GameSnapshot Paused(ulong play = 3, bool curve = true, GamePace pace = GamePace.Paused) =>
        new TestGame().Force(1, 1, 1).Officer(1, "one", 1, 1, 1)
            .Build(playerForce: 1, originalAbilityTableVerified: curve, pace: pace, hour: 1,
            session: TestGame.CompatibilitySample(play).Session, unknownRuntime: true);

    [Fact]
    public void SessionEligibilityRequiresTheOriginalProcessLayoutWorldAndCurve()
    {
        var (reader, review, report) = CandidateFixture();
        bool Eligible(GameIdentity id, GameLayout found, GameSnapshot data) =>
            AdvancedTrialPolicy.Candidate(review, id, found, data, report, AdvancedTrial.Runtime);
        var data = Paused();
        Assert.True(Eligible(reader, Layout, data));
        Assert.False(Eligible(reader with { ProcessId = 77 }, Layout, data));
        Assert.False(Eligible(reader with { StartTimeUtc = DateTime.UnixEpoch.AddSeconds(1) }, Layout, data));
        Assert.False(Eligible(reader with { ExeHash = new string('F', 64) }, Layout, data));
        Assert.False(Eligible(reader with { ModuleBase = Module + 1 }, Layout, data));
        Assert.False(Eligible(reader, Layout with { State = 55 }, data));
        Assert.False(Eligible(reader, Layout, Paused(4)));
        Assert.False(Eligible(reader, Layout, Paused(curve: false)));
        Assert.False(Eligible(reader, Layout, Paused(pace: GamePace.Running)));
        Assert.False(Eligible(reader, Layout, Paused(pace: GamePace.Unknown)));
        Assert.False(Eligible(Identity(false, false), Layout, data));
        Assert.False(Eligible(Identity(true, true), Layout, data));
    }

    [Fact]
    public void NoPartialOrDuplicatedRuntimeMatrixCanCompleteACheck()
    {
        var (_, _, report) = CandidateFixture();
        var rows = report.Checks.Where(c => AdvancedTrialPolicy.Includes(AdvancedTrial.Runtime, c)).ToArray();
        Assert.Equal(3, rows.Length);
        Assert.True(AdvancedTrialPolicy.Ready(report, AdvancedTrial.Runtime));
        Assert.Equal(AdvancedTrialPolicy.Expected(AdvancedTrial.Runtime), GameMemory.RuntimeVerificationModes().Length);
        Assert.All(GameMemory.RuntimeVerificationModes(), x => Assert.True(RuntimeRuleBuildProfile.IsScopedChoice(x)));
        foreach (var row in rows)
        {
            AdvancedReview Replace(AdvancedCheck changed) =>
                report with { Checks = rows.Select(c => c == row ? changed : c).ToArray() };
            bool Ready(AdvancedReview next) => AdvancedTrialPolicy.SameEvidence(report, next, AdvancedTrial.Runtime);
            Assert.False(Ready(report with { Checks = rows.Where(c => c != row).ToArray() }));
            Assert.False(Ready(report with { Checks = [..rows, row] }));
            Assert.False(Ready(Replace(row with { Evidence = new string('F', 64) })));
            Assert.False(Ready(Replace(row with { Reads = row.Reads + 1 })));
            Assert.False(Ready(Replace(row with { Verification = row.Verification with { Isolation = new(IsolationState.Restored, 1) } })));
            Assert.False(Ready(Replace(row with { State = AdvancedState.Changed })));
            Assert.False(Ready(report with { Adapter = BuildAdapter.Original }));
        }
    }

    [Fact]
    public void AReportCannotIssueAnIdentityOrPromoteAnotherFeature()
    {
        var (reader, review, report) = CandidateFixture();
        var authorized = reader.ForData(review);
        var logged = report.Observe(_ => true, LiveCheckState.Passed, LiveCheckState.Passed, authorized: AdvancedTrial.Runtime);
        Assert.True(logged.ExecutionTested);
        Assert.NotNull(System.Text.Json.JsonSerializer.Serialize(logged));
        Assert.Null(reader.Permit);
        Assert.Null(authorized.Permit);
        Assert.False(authorized.ScopedAi);
        Assert.False(RuntimeRuleBuildProfile.Supports(authorized));
        Assert.False(GameCommandProfile.SupportsAny(authorized));
        Assert.Null(authorized.Modules);
        Assert.Null(authorized.Edition);
        foreach (var kind in Enum.GetValues<AdvancedTrial>()) Assert.False(authorized.HasPermit(kind));
        foreach (var feature in new[] { GameFeature.AiTrees, GameFeature.RuntimeAbilities, GameFeature.RuntimeTraits,
            GameFeature.TraitList, GameFeature.Environment, GameFeature.Seasons, GameFeature.GameCalls })
            Assert.False(GameCapabilities.Inspect(authorized, feature).CanAttempt);
    }

    [Fact]
    public void OnlyTheTestedSupplyToggleCanBeUsedForAnUnregisteredSelector()
    {
        for (ulong flags = 0; flags <= 8; flags++)
            Assert.Equal(flags is 4 or 5, AdvancedTrialPolicy.VerifiedSelectorFlags(flags));
    }

    [Fact]
    public void AnAiReceiptNeverEnablesTheSelectorOrRuntime()
    {
        var (_, _, report) = CandidateFixture();
        var rows = report.Checks.Select(c => c.Feature != GameFeature.AiTrees ? c : c with
        {
            State = AdvancedState.Matched, Reads = 1, Failure = null, Evidence = new string('A', 64),
            Verification = c.Verification with { Isolation = new(IsolationState.Restored, c.Extension ? 1 : 159) }
        }).ToArray();
        report = report with { Checks = rows };
        foreach (var kind in new[] { AdvancedTrial.Ai, AdvancedTrial.Extension })
        {
            Assert.True(AdvancedTrialPolicy.Ready(report, kind));
            bool Pick(AdvancedCheck c) => AdvancedTrialPolicy.Includes(kind, c);
            var result = report.Observe(Pick, LiveCheckState.Passed, LiveCheckState.Passed, kind);
            Assert.Single(result.Checks, c => c.Verification.Access == AdvancedAccess.SessionChecks && Pick(c));
            Assert.All(result.Checks.Where(c => !Pick(c)), c => Assert.Equal(AdvancedAccess.Blocked, c.Verification.Access));
            foreach (var state in Enum.GetValues<LiveCheckState>().Where(s => s != LiveCheckState.Passed))
            {
                var next = result.Observe(Pick, LiveCheckState.Passed, state, kind);
                Assert.All(next.Checks, c => Assert.Equal(AdvancedAccess.Blocked, c.Verification.Access));
                next = result.Observe(Pick, state, LiveCheckState.Passed, kind);
                Assert.All(next.Checks, c => Assert.Equal(AdvancedAccess.Blocked, c.Verification.Access));
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LiveObservationsDoNotReplaceRegisteredGuards(bool november)
    {
        var id = Identity(november, true);
        var memory = RuntimeSamples(november, new());
        var original = Inspect(id, (a, n) => memory[(a, n)]);
        var result = original.Observe(_ => true, LiveCheckState.Failed, LiveCheckState.Unconfirmed);
        Assert.All(result.Checks, c => Assert.Equal(AdvancedAccess.RegisteredChecks, c.Verification.Access));
        Assert.Equal(original.Checks.Select(c => c.Verification.Isolation), result.Checks.Select(c => c.Verification.Isolation));
        Assert.True(RuntimeRuleBuildProfile.Supports(id));
        Assert.True(GameCommandProfile.SupportsAny(id));
    }

    [Fact]
    public void RenderingRequiresBothLiveGenerationsAndIndependentRestoration()
    {
        Assert.True(SeasonDate.TryCreate(203, 3, 2, out var date));
        Assert.True(SeasonDate.TryCreate(203, 3, 3, out var next));
        var on = new SeasonStatus(SeasonPhase.On, date, 7, false, Requested: true);
        const EnvironmentEffects visuals = EnvironmentEffects.RainVisual | EnvironmentEffects.SnowVisual;
        var reply = new EnvironmentProtocol.Reply
        {
            Magic = EnvironmentProtocol.Magic, Version = EnvironmentProtocol.Version,
            Size = (uint)Marshal.SizeOf<EnvironmentProtocol.Reply>(), Flags = (uint)visuals,
            Generation = 8, Applied = 2, Sequence = 3, Frames = 4
        };
        var weather = new EnvironmentStatus(EnvironmentPhase.On, visuals, visuals, false, reply);
        var evidence = Assert.IsType<RenderObservation>(RenderObservation.Capture(on, weather, date));
        Assert.Null(RenderObservation.Capture(on with { Scope = SeasonScope.Weather }, weather, date));
        Assert.Null(RenderObservation.Capture(on, weather with { Receipt = null }, date));
        Assert.Null(RenderObservation.Capture(on, weather with { Receipt = reply with { Error = 1 } }, date));
        Assert.Null(RenderObservation.Capture(on, weather with { Receipt = reply with { Applied = 4 } }, date));
        Assert.Null(RenderObservation.Capture(on, weather with { Receipt = reply with { Frames = 0 } }, date));
        Assert.Null(RenderObservation.Capture(on, weather, next));
        Assert.True(evidence.Continues(evidence with { Frames = 5 }));
        Assert.False(evidence.Continues(evidence with { Season = 8 }));
        Assert.False(evidence.Continues(evidence with { Environment = 7 }));
        Assert.False(evidence.Continues(evidence with { Frames = 3 }));
        var off = new SeasonStatus(SeasonPhase.Off, null, 7, true);
        var stopped = new EnvironmentStatus(EnvironmentPhase.Off, EnvironmentEffects.None, EnvironmentEffects.None, true);
        Assert.True(evidence.SeasonRecovered(off));
        Assert.True(evidence.EnvironmentRecovered(stopped, 8));
        Assert.False(evidence.SeasonRecovered(off with { Generation = 9 }));
        Assert.False(evidence.SeasonRecovered(off with { OriginalRestored = false }));
        Assert.False(evidence.EnvironmentRecovered(stopped, 9));
        Assert.False(evidence.EnvironmentRecovered(stopped with { Restored = false }, 8));
    }
}
