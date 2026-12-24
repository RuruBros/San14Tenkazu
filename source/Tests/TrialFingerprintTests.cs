using System.Collections.Immutable;
using System.Text.Json;

namespace San14Tenkazu.Tests;

public sealed class TrialFingerprintTests
{
    private static readonly GameLayout Layout = new(GameBuildProfiles.Current.Layout.Tables(0x100000),
        1, 2, 344, 3, 1001, 4, 5, 110, [6], [7], 8, 0, 0x900000);

    private static GameIdentity Reader(char hash, ulong module, int pid)
    {
        var types = new GameClasses(module+1, module+2, module+3, module+4, module+5, module+6, module+7,
            module+8, module+9, module+10, module+11, module+12, module+13, module+14, module+15, module+16,
            module+17, module+18, module+19, module+20, module+21);
        return new GameIdentity(pid, DateTime.UnixEpoch.AddDays(pid), module, new string(hash, 64), false, types)
            .BindReadLayout(session => session != GameSessionReader.Original);
    }

    private static readonly GameIdentity Source = Reader('A', 0x140000000, 1);
    private static readonly GameIdentity Target = Reader('B', 0x7FF7966D0000, 2);
    private static readonly string Assets = FeatureRecord.ResourceHash([1, 2], [3, 4]);
    private static readonly string Other = new('F', 64);

    private static AdvancedReview Sample(GameIdentity reader, AdvancedTrial kind)
    {
        var command = AdvancedTrialPolicy.ReloadCommand(kind);
        var rule = command.HasValue ? GameMemory.ReloadContract(reader, kind) : GameMemory.FeatureContract(reader, kind);
        var stamp = new TrialFingerprint(1, reader.ExeHash, kind, rule, new('C', 64), new('D', 64));
        AdvancedCheck Row(GameFeature feature, int count = 0, GameCommand? action = null) =>
            new(feature, action, kind == AdvancedTrial.Extension, AdvancedState.Matched,
                new string(reader.ExeHash[0], 64), 4, null)
            {
                Verification = new(AdvancedAccess.Blocked, count == 0 ? IsolationResult.Unsupported :
                    new(IsolationState.Restored, count), LiveCheckState.NotRun, LiveCheckState.NotRun)
            };
        AdvancedCheck[] rows = kind switch
        {
            AdvancedTrial.Ai or AdvancedTrial.Extension => [Row(GameFeature.AiTrees, AdvancedTrialPolicy.Expected(kind))],
            AdvancedTrial.Runtime => [Row(GameFeature.RuntimeTraits, 6), Row(GameFeature.RuntimeAbilities, 6), Row(GameFeature.TraitList, 3)],
            AdvancedTrial.Calendar => [Row(GameFeature.GameCalls, 1, GameCommand.Calendar)],
            AdvancedTrial.Camera => [Row(GameFeature.GameCalls, 0, GameCommand.Camera)],
            AdvancedTrial.Rain or AdvancedTrial.Snow => [Row(GameFeature.Seasons), Row(GameFeature.Environment)],
            AdvancedTrial.Season => [Row(GameFeature.Seasons)],
            _ => [Row(GameFeature.GameCalls, 0, command)]
        };
        return new(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026, DateTime.UtcNow, rows)
        {
            Fingerprints = ImmutableDictionary<AdvancedTrial, TrialFingerprint>.Empty.Add(kind, stamp)
        };
    }

    public static IEnumerable<object[]> Trials => Enum.GetNames<AdvancedTrial>().Select(name => new object[] { name });

    [Theory, MemberData(nameof(Trials))]
    public void TwoMissingMeasurementsCannotAuthorizeOrCreateDirectReceipts(string name)
    {
        var kind = Enum.Parse<AdvancedTrial>(name);
        var report = Sample(Target, kind);
        var sample = TestGame.CompatibilitySample();
        var scope = CompatibilityReview.Inspect(Target, Layout, sample, sample, GameCatalog.Empty, _ => true)
            .Complete(new HashSet<GameFeature>(), null, null);
        var state = new TestGame().Force(1, 1, 1).Officer(1, "one", 1, 1, 1).Build(
            playerForce: kind == AdvancedTrial.Demo ? 0 : 1, originalAbilityTableVerified: true,
            pace: GamePace.Paused, hour: 1, session: sample.Session);
        Assert.True(AdvancedTrialPolicy.Candidate(scope, Target, Layout, state, report, kind));
        var empty = report with { Fingerprints = report.Fingerprints.Clear() };
        Assert.False(AdvancedTrialPolicy.SameEvidence(empty, empty, kind));
        Assert.False(AdvancedTrialPolicy.Candidate(scope, Target, Layout, state, empty, kind));
        foreach (var failure in Enum.GetValues<FingerprintFailure>())
        {
            var failed = GameMemory.CollectFingerprints(report, _ => throw (failure == FingerprintFailure.Unstable
                ? new UnstableTrialCodeException() : new IOException("Unavailable sample")), default);
            Assert.Equal(failure, failed.FingerprintFailures[kind]);
            Assert.Empty(failed.Fingerprints);
            Assert.True(AdvancedTrialPolicy.SameChecks(failed, report, kind));
            Assert.False(AdvancedTrialPolicy.SameEvidence(failed, failed, kind));
            Assert.False(AdvancedTrialPolicy.Candidate(scope, Target, Layout, state, failed, kind));
            if (AdvancedTrialPolicy.ReloadCommand(kind).HasValue)
                Assert.Throws<InvalidDataException>(() => ReloadRecord.Create(Target, new(kind, failed.CheckedUtc, failed.Checks.Single())));
            else
                Assert.Throws<InvalidDataException>(() => FeatureRecord.Create(Target, kind, failed, AdvancedTrialPolicy.Expected(kind)));
        }
        Assert.Throws<OperationCanceledException>(() => GameMemory.CollectFingerprints(report,
            _ => throw new OperationCanceledException(), default));
    }

    [Theory, MemberData(nameof(Trials))]
    public void IdenticalRowsCannotHideAChangedOrMissingLiveFingerprint(string name)
    {
        var kind = Enum.Parse<AdvancedTrial>(name);
        var prior = Sample(Source, kind).Fingerprints[kind];
        var current = Sample(Target, kind);
        var measured = current.Fingerprints[kind];
        Assert.True(prior.MatchesLive(Target, kind, measured));
        Assert.True(AdvancedTrialPolicy.SameEvidence(current, Sample(Target, kind), kind));
        TrialFingerprint?[] invalid = [null, measured with { Layout = Other }, measured with { Rules = Other },
            measured with { Code = Other }, measured with { Version = 0 }, prior];
        foreach (var stamp in invalid)
        {
            var changed = current with { Fingerprints = stamp is null ? current.Fingerprints.Clear() :
                current.Fingerprints.SetItem(kind, stamp) };
            Assert.True(AdvancedTrialPolicy.SameChecks(current, changed, kind));
            Assert.False(AdvancedTrialPolicy.SameEvidence(current, changed, kind));
            Assert.False(prior.MatchesLive(Target, kind, stamp));
        }
    }

    [Theory, MemberData(nameof(Trials))]
    public void SeparateTransferNeverWeakensTheSameExecutablePath(string name)
    {
        var kind = Enum.Parse<AdvancedTrial>(name);
        var first = Sample(Source, kind);
        var next = Sample(Target, kind);
        var stamp = TrialFingerprint.Stable(kind, first, Sample(Source, kind))!;
        Assert.NotNull(stamp);
        Assert.Null(TrialFingerprint.Stable(kind, first, next));
        Assert.Null(TrialFingerprint.Stable(kind, first, first with { Fingerprints = first.Fingerprints.Clear() }));
        Assert.False(AdvancedTrialPolicy.SameEvidence(first, next, kind));
        TransferDecision Check(TrialFingerprint? previous, AdvancedReview sample) =>
            TrialFingerprint.Compare(Target, kind, Source.ExeHash, stamp.Rules, previous, sample);
        Assert.Equal(TransferDecision.Matched, Check(stamp, next));
        Assert.Equal(TransferDecision.Missing, Check(null, next));
        Assert.Equal(TransferDecision.Missing, Check(stamp with { Source = Other }, next));
        Assert.Equal(TransferDecision.Missing, Check(stamp with { Version = 2 }, next));
        Assert.Equal(TransferDecision.Missing, Check(stamp with { Code = "" }, next));
        Assert.Equal(TransferDecision.Missing, Check(stamp, first));
        Assert.Equal(TransferDecision.Missing, Check(stamp, next with { Checks = [] }));
        var active = next.Fingerprints[kind];
        AdvancedReview Change(TrialFingerprint value) => next with { Fingerprints = next.Fingerprints.SetItem(kind, value) };
        var changed = Change(active with { Code = Other });
        Assert.Equal(TransferDecision.Code, Check(stamp, changed));
        Assert.Equal(TransferDecision.Layout, Check(stamp, Change(active with { Layout = Other })));
        Assert.Equal(TransferDecision.Rules, Check(stamp, Change(active with { Rules = Other })));
        Assert.False(Target.HasPermit(kind));
        Assert.False(GameCommandProfile.SupportsAny(Target));

        if (AdvancedTrialPolicy.ReloadCommand(kind).HasValue)
        {
            var signed = ReloadRecord.Create(Source, new(kind, first.CheckedUtc, first.Checks.Single()) { Fingerprint = stamp });
            var record = signed with { Format = 1, Fingerprint = null };
            Assert.True(record.Matches(Source, kind));
            Assert.Null(record.RebindPrevious(Target, kind, next));
            Assert.Equal(signed, JsonSerializer.Deserialize<ReloadRecord>(JsonSerializer.Serialize(signed)));
            Assert.False(signed.Matches(Target, kind));
            Assert.Null(signed.Rebind(Target, kind, next));
            var current = Assert.IsType<ReloadEvidence>(signed.RebindPrevious(Target, kind, next));
            Assert.True(current.Imported(Target));
            Assert.Equal(stamp, current.Fingerprint);
            Assert.Throws<InvalidDataException>(() => ReloadRecord.Create(Target, current));
            Assert.Null(signed.Rebind(Source, kind, first with { Fingerprints = first.Fingerprints.Clear() }));
            Assert.Null(record.Rebind(Source, kind, first with { Fingerprints = first.Fingerprints.Clear() }));
            Assert.Equal(stamp, record.Rebind(Source, kind, first)?.Fingerprint);
            Assert.Equal(record.CheckedUtc, current.CheckedUtc);
            Assert.Equal(next.Checks.Single(), current.Check);
            Assert.Null(signed.RebindPrevious(Target, kind, changed));
            Assert.Null((signed with { Reads = 8 }).RebindPrevious(Target, kind, next));
            Assert.Null((signed with { Restored = false }).RebindPrevious(Target, kind, next));
            Assert.Null((signed with { Executed = false }).RebindPrevious(Target, kind, next));
        }
        else
        {
            bool visual = AdvancedTrialPolicy.IsVisual(kind);
            var signed = FeatureRecord.Create(Source, kind, first, AdvancedTrialPolicy.Expected(kind),
                visual ? Assets : null, visual ? new(20736, 20736, 400, 6, 0, true) : null);
            var record = signed with { Version = 1, Fingerprint = null };
            var sample = TestGame.CompatibilitySample(3);
            var scope = CompatibilityReview.Inspect(Target, Layout, sample, sample, GameCatalog.Empty, _ => true)
                .Complete(new HashSet<GameFeature>(), null, null);
            var state = new TestGame().Force(1, 1, 1).Officer(1, "one", 1, 1, 1)
                .Build(playerForce: 1, originalAbilityTableVerified: true, pace: GamePace.Paused, hour: 1, session: sample.Session);
            bool Accept(FeatureRecord row, AdvancedReview last) =>
                row.CanRestorePrevious(Target, Layout, state, scope, kind, next, last, record.Resources);
            Assert.True(record.Matches(Source, kind));
            Assert.False(Accept(record, next));
            var local = CompatibilityReview.Inspect(Source, Layout, sample, sample, GameCatalog.Empty, _ => true)
                .Complete(new HashSet<GameFeature>(), null, null);
            Assert.True(record.CanRestore(Source, Layout, state, local, kind, first, first, record.Resources));
            var missing = first with { Fingerprints = first.Fingerprints.Clear() };
            Assert.False(record.CanRestore(Source, Layout, state, local, kind, missing, missing, record.Resources));
            Assert.Equal(signed, JsonSerializer.Deserialize<FeatureRecord>(JsonSerializer.Serialize(signed)));
            Assert.False(signed.Matches(Target, kind));
            Assert.False(signed.CanRestore(Target, Layout, state, scope, kind, next, next, record.Resources));
            Assert.True(Accept(signed, next));
            Assert.False(Accept(signed, changed));
            Assert.False(Accept(signed with { Completed = 0 }, next));
            Assert.False(Accept(signed with { Executed = false }, next));
            Assert.False(Accept(signed with { Restored = false }, next));
            Assert.False(signed.CanRestorePrevious(Target, Layout, state, null, kind, next, next, record.Resources));
            Assert.False(signed.CanRestorePrevious(Target, Layout, state, scope, kind, next, next, Other));
        }
    }

    [Fact]
    public void OriginalAndRegisteredReadersCannotImportOtherBuilds()
    {
        foreach (var edition in GameBuildProfiles.Editions)
        {
            var registered = Target with { ExeHash = edition.Native.ExeSha256, Verified = edition.Data is null };
            Assert.False(registered.ReadOnly);
            foreach (var kind in Enum.GetValues<AdvancedTrial>())
            {
                var report = Sample(Source, kind);
                var stamp = report.Fingerprints[kind];
                Assert.Equal(TransferDecision.Missing,
                    TrialFingerprint.Compare(registered, kind, stamp.Source, stamp.Rules, stamp, report));
                if (edition.Data is null)
                    Assert.False((stamp with { Source = registered.ExeHash }).Valid(registered.ExeHash, kind, stamp.Rules));
            }
        }
    }
}
