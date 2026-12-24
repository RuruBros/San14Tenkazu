using System.Runtime.InteropServices;
using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu.Tests;

public sealed partial class AdvancedCompatibilityTests
{
    private static AdvancedReview SimulatedEvidence(AdvancedReview report) => report with
    {
        Checks = report.Checks.Select(c => c with
        {
            State = AdvancedState.Matched, Evidence = new string('A', 64), Reads = 2, Failure = null,
            Verification = c.Verification with
            {
                Isolation = c.Command == GameCommand.Calendar ? new(IsolationState.Restored, 1) : IsolationResult.Unsupported
            }
        }).ToArray()
    };

    [Theory]
    [InlineData("Calendar")]
    [InlineData("Camera")]
    [InlineData("Season")]
    [InlineData("Rain")]
    [InlineData("Snow")]
    public void EveryTrialNeedsItsOwnStableEvidenceAndCannotAuthorizeFromAReport(string group)
    {
        var kind = Enum.Parse<AdvancedTrial>(group);
        var (reader, review, incomplete) = CandidateFixture();
        var report = SimulatedEvidence(incomplete);
        bool Allowed(AdvancedReview candidate) => AdvancedTrialPolicy.Candidate(review, reader, Layout, Paused(), candidate, kind);
        Assert.True(Allowed(report));
        Assert.False(Allowed(incomplete));
        Assert.False(Allowed(report with { Adapter = BuildAdapter.Original }));
        Assert.False(Allowed(report with { ReferenceId = GameBuildProfiles.Current.Id }));
        Assert.False(AdvancedTrialPolicy.Candidate(review, reader, Layout, Paused(7), report, kind));
        Assert.False(AdvancedTrialPolicy.Candidate(review, reader, Layout, Paused(pace: GamePace.Running), report, kind));
        var rows = report.Checks.Where(c => AdvancedTrialPolicy.Includes(kind, c)).ToArray();
        Assert.Equal(kind is AdvancedTrial.Rain or AdvancedTrial.Snow ? 2 : 1, rows.Length);
        foreach (var row in rows)
        {
            AdvancedReview Change(AdvancedCheck replacement) => report with
            { Checks = report.Checks.Select(x => x == row ? replacement : x).ToArray() };
            Assert.False(Allowed(report with { Checks = [..report.Checks, row] }));
            Assert.False(Allowed(report with { Checks = report.Checks.Except([row]).ToArray() }));
            Assert.False(Allowed(Change(row with { Failure = "bad guard" })));
            Assert.False(Allowed(Change(row with { State = AdvancedState.Changed })));
            Assert.False(Allowed(Change(row with { Reads = 0 })));
            Assert.False(Allowed(Change(row with { Verification = row.Verification with { Isolation = new(IsolationState.Failed) } })));
            Assert.False(AdvancedTrialPolicy.SameEvidence(report, Change(row with { Evidence = new string('B', 64) }), kind));
        }
        var shown = report.Observe(_ => true, LiveCheckState.Passed, LiveCheckState.Passed, kind);
        Assert.Equal(AdvancedTrialPolicy.IsVisual(kind) ? 0 : 1,
            shown.Checks.Count(c => c.Verification.Access == AdvancedAccess.SessionChecks));
        foreach (var command in Enum.GetValues<GameCommand>())
            Assert.False(GameCommandProfile.Supports(reader.ForData(review), command));
        Assert.Throws<InvalidDataException>(() => GameBuildProfiles.RequireVisual(reader.ForData(review)));
        Assert.False(reader.ForData(review).HasPermit(kind));
        Assert.All(report.Observe(_ => true, LiveCheckState.Passed, LiveCheckState.Unconfirmed, kind).Checks,
            row => Assert.Equal(AdvancedAccess.Blocked, row.Verification.Access));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(11013)]
    [InlineData(GameMemory.TileCount - 1)]
    public void CameraMustHaveAUniqueCenterAndReturnToItsOriginalPose(int tile)
    {
        RoundTripChecks.Camera origin = new(0, 7, 0, -90000, 100);
        var center = origin.Center(tile);
        origin = origin with { X = center.X, Z = center.Z };
        var route = origin.Route();
        Assert.Equal(tile, route.Origin);
        Assert.InRange(route.Destination, 0, GameMemory.TileCount - 1);
        Assert.Equal(GameMemory.MapColumns, Math.Abs(route.Destination - tile));
        Assert.True(origin.Same(origin));
        Assert.False(origin.Same(origin with { Height = origin.Height + 0.1 }));
        Assert.False(origin.Same(origin with { BaseZ = 0 }));
        Assert.False(origin.At(route.Destination));
        Assert.Throws<InvalidDataException>(() => (origin with { X = origin.X + 0.1 }).Route());
        Assert.Throws<InvalidDataException>(() => (origin with { Z = double.NaN }).Route());
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 4)]
    [InlineData(false, 8)]
    public void WeatherNeedsTheSelectedPrecipitationAndBothOriginalGenerations(bool rain, int code)
    {
        var kind = rain ? AdvancedTrial.Rain : AdvancedTrial.Snow;
        var flag = VisualEvidence.Effect(kind);
        Assert.True(SeasonDate.TryCreate(203, 3, 2, out var date));
        var on = new SeasonStatus(SeasonPhase.On, date, 7, false, Scope: SeasonScope.Weather, Requested: true);
        var reply = new EnvironmentProtocol.Reply
        {
            Magic = EnvironmentProtocol.Magic, Version = EnvironmentProtocol.Version,
            Size = (uint)Marshal.SizeOf<EnvironmentProtocol.Reply>(), Flags = (uint)flag,
            Generation = 8, Applied = 2, Sequence = 3, Frames = 4, Values = EnvironmentValues.Default,
            Date = 203 | (3u << 16) | (2u << 24), Weather = new byte[EnvironmentProtocol.CitySlots], AvailableCities = 1
        };
        reply.Weather[0] = (byte)code;
        RenderObservation? Capture(EnvironmentProtocol.Reply r) => VisualEvidence.Capture(kind, on,
            new(EnvironmentPhase.On, flag, flag, false, r), date, EnvironmentValues.Default);
        var evidence = Assert.IsType<RenderObservation>(Capture(reply));
        var off = new SeasonStatus(SeasonPhase.Off, null, 7, true);
        var clear = new EnvironmentStatus(EnvironmentPhase.Off, EnvironmentEffects.None, EnvironmentEffects.None, true);
        Assert.True(VisualEvidence.Restored(kind, evidence, off, clear, 8));
        Assert.False(VisualEvidence.Restored(kind, evidence, off, clear, 9));
        Assert.False(VisualEvidence.Restored(kind, evidence, off with { Generation = 8 }, clear, 8));
        Assert.False(VisualEvidence.Restored(kind, evidence, off, clear with { Restored = false }, 8));
        Assert.False(VisualEvidence.Restored(kind, evidence, off, clear with { Actual = flag }, 8));
        Assert.False(VisualEvidence.Restored(kind, evidence, off, clear with { Error = "failed" }, 8));
        Assert.False(VisualEvidence.Restored(AdvancedTrial.Season, evidence, off, clear, 8));
        Assert.False(evidence.Continues(Capture(reply with { Generation = 9 })));
        Assert.False(evidence.Continues(Capture(reply with { Frames = 1 })));
        Assert.Null(Capture(reply with { AvailableCities = 0 }));
        Assert.Null(Capture(reply with { UnavailableCities = 1 }));
        Assert.Null(Capture(reply with { Applied = 4 }));
        Assert.Null(Capture(reply with { Slowed = 1 }));
        Assert.Null(Capture(reply with { LastEvent = 1 }));
        Assert.Null(Capture(reply with { Date = 0 }));
        Assert.Null(Capture(reply with { Flags = (uint)EnvironmentEffects.All }));
        Assert.Null(Capture(reply with { Weather = [] }));
        reply.Weather[0] = rain ? (byte)4 : (byte)1;
        Assert.Null(Capture(reply));
        Assert.Null(VisualEvidence.Capture(AdvancedTrial.Season, on, null, date, default));
        var full = on with { Scope = SeasonScope.Full };
        Assert.NotNull(VisualEvidence.Capture(AdvancedTrial.Season, full, null, date, default));
        Assert.Null(VisualEvidence.Capture(AdvancedTrial.Season, full, new(EnvironmentPhase.On, flag, flag, false, reply), date, default));
        Assert.Null(VisualEvidence.Capture(AdvancedTrial.Season, full with { Phase = SeasonPhase.PartialOn }, null, date, default));
    }

    [Theory]
    [InlineData("Season")]
    [InlineData("Rain")]
    [InlineData("Snow")]
    public void ScreenEvidenceRejectsMissingStaticMovingAndUnrestoredScenes(string group)
    {
        var kind = Enum.Parse<AdvancedTrial>(group);
        int size = VisualEvidence.Width * VisualEvidence.Height * 3;
        byte[][] frames = Enumerable.Range(0, 9).Select(_ => new byte[size]).ToArray();
        bool Passed() => VisualEvidence.Compare(kind, frames).Passed;
        Assert.False(Passed());
        Assert.False(VisualEvidence.BaselineReady(frames[..3]));
        Assert.Throws<InvalidDataException>(() => VisualEvidence.Compare(kind, frames[..8]));
        foreach (var frame in frames)
            for (int i = 0; i < size; ++i) frame[i] = (byte)(i % 129);
        Assert.False(Passed());
        for (int i = 0; i < size; i += 39)
        {
            frames[3][i] += 40;
            frames[4][i] += kind == AdvancedTrial.Season ? (byte)40 : (byte)0;
            frames[5][i] += 40;
        }
        Assert.True(VisualEvidence.BaselineReady(frames[..3]));
        Assert.True(Passed());
        Assert.False(VisualEvidence.Compare(kind == AdvancedTrial.Season ? AdvancedTrial.Snow : AdvancedTrial.Season, frames).Passed);
        frames[6] = frames[7] = frames[8] = frames[3];
        Assert.False(Passed());
        frames[6] = frames[7] = frames[8] = frames[0];
        frames[2] = new byte[size];
        Assert.False(VisualEvidence.BaselineReady(frames[..3]));
        frames[2] = frames[3];
        Assert.False(Passed());
    }
}
