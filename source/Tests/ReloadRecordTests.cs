using System.Text.Json;

namespace San14Tenkazu.Tests;

// Value-only tests. A matching record is insufficient to issue an AdvancedPermit.
public sealed class ReloadRecordTests
{
    private static readonly AdvancedTrial[] Commands = Enum.GetValues<AdvancedTrial>()
        .Where(k => AdvancedTrialPolicy.ReloadCommand(k).HasValue).ToArray();

    private static GameIdentity Reader(ulong module, int process, bool registered = false)
    {
        var types = new GameClasses(module+1, module+2, module+3, module+4, module+5, module+6, module+7,
            module+8, module+9, module+10, module+11, module+12, module+13, module+14, module+15, module+16,
            module+17, module+18, module+19, module+20, module+21);
        var id = new GameIdentity(process, DateTime.UnixEpoch.AddDays(process), module,
            registered ? GameNativeFactsNovember2026.ExeSha256 : new string('A', 64), false, types);
        return registered ? id : id.BindReadLayout(s => s != GameSessionReader.Original);
    }

    private static AdvancedReview Review(AdvancedTrial kind, char sample) =>
        new(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026, DateTime.UnixEpoch.AddDays(1234),
            [new(GameFeature.GameCalls, AdvancedTrialPolicy.ReloadCommand(kind), false,
                AdvancedState.Matched, new string(sample, 64), 7, null)]);

    private static ReloadRecord Receipt(GameIdentity reader, AdvancedTrial kind)
    {
        var first = TestGame.Stamped(reader, Review(kind, 'A'));
        return ReloadRecord.Create(reader, new(kind, first.CheckedUtc, first.Checks.Single())
            { Fingerprint = first.Fingerprints.GetValueOrDefault(kind) });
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
    public void RestartsRequireCurrentEvidenceAndDoNotCopyPreviousAddresses(string name)
    {
        var kind = Enum.Parse<AdvancedTrial>(name);
        var first = Reader(0x140000000, 1);
        var next = Reader(0x7ff7966d0000, 2);
        var before = Receipt(first, kind);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(before);
        var stored = JsonSerializer.Deserialize<ReloadRecord>(bytes)!;
        Assert.Equal(before, stored);
        Assert.Equal(stored, Receipt(next, kind));
        Assert.True(stored.Matches(first, kind));
        Assert.True(stored.Matches(next, kind));
        var fresh = TestGame.Stamped(next, Review(kind, 'B'));
        var proof = stored.Rebind(next, kind, fresh);
        Assert.NotNull(proof);
        Assert.Equal(fresh.Checks.Single(), proof.Check);
        Assert.False(AdvancedTrialPolicy.SameEvidence(Review(kind, 'A'), fresh, kind));
        Assert.False(first.HasPermit(kind));
        Assert.False(next.HasPermit(kind));
        Assert.False(GameCommandProfile.Supports(next, proof.Check.Command!.Value));
        Assert.Same(ReloadEvidenceSet.Empty, ReloadEvidenceSet.Empty.Add(next, proof).ForProcess(first));
        Assert.All(Commands.Where(k => k != kind), other => Assert.False(stored.Matches(next, other)));
        foreach (var state in new[] { AdvancedState.Different, AdvancedState.Unavailable, AdvancedState.Changed })
            Assert.Null(stored.Rebind(next, kind, fresh with { Checks = [proof.Check with { State = state }] }));
        Assert.Null(stored.Rebind(next, kind, fresh with { Checks = [proof.Check with { Reads = 6 }] }));
        Assert.Null(stored.Rebind(next, kind, fresh with { Checks = [] }));
        Assert.Null(stored.Rebind(next, kind, fresh with { Checks = [proof.Check, proof.Check] }));
        Assert.Null(stored.Rebind(next, kind, fresh with { Adapter = BuildAdapter.Original }));
    }

    [Fact]
    public void RejectsMissingOutcomesChangedContractsAndInvalidDates()
    {
        var reader = Reader(0x140000000, 1);
        var kind = AdvancedTrial.Demo;
        var saved = Receipt(reader, kind);
        foreach (var invalid in new[] {
            saved with { Format = 0 }, saved with { Format = 3 }, saved with { Contract = "" }, saved with { Fingerprint = null },
            saved with { Executed = false }, saved with { Restored = false },
            saved with { CheckedUtc = DateTime.UnixEpoch }, saved with { CheckedUtc = DateTime.UtcNow.AddDays(1) },
            saved with { CheckedUtc = DateTime.Now }, saved with { Reads = 0 }, saved with { Command = "Calendar" },
            saved with { ExeHash = new string('B', 64) } })
            Assert.Null(invalid.Rebind(reader, kind, TestGame.Stamped(reader, Review(kind, 'B'))));
    }

    [Fact]
    public void OnlyTheSameExecutableAndClassLayoutCanReuseARecord()
    {
        var original = Reader(0x140000000, 1);
        var changed = (original with { ExeHash = new string('B', 64) }).BindReadLayout(s => s != GameSessionReader.Original);
        var legacy = original with { Verified = true, ExeHash = GameBuildFacts.ExeSha256 };
        var november = Reader(0x140000000, 1, true);
        Assert.False(ReloadRecord.Supports(legacy));
        Assert.False(ReloadRecord.Supports(original with { ExeHash = "../" }));
        Assert.True(ReloadRecord.Supports(changed));
        var contracts = new HashSet<string>();
        foreach (var kind in Commands)
        {
            var stored = Receipt(original, kind);
            Assert.True(contracts.Add(stored.Contract));
            Assert.False(stored.Matches(legacy, kind));
            Assert.False(stored.Matches(november, kind));
            Assert.False(stored.Matches(changed, kind));
            Assert.False(stored.Matches(original with { Classes = original.Classes with { City = original.Classes.City + 5 } }, kind));
            Assert.True(Receipt(november, kind).Matches(Reader(0x150000000, 2, true), kind));
            Assert.True(stored.Matches(Reader(0x160000000, 3), kind));
        }
        Assert.Equal(9, contracts.Count);
        Assert.Equal(11, Enum.GetValues<GameCommand>().Count(c => GameCommandProfile.Supports(legacy, c)));
        Assert.Equal(11, Enum.GetValues<GameCommand>().Count(c => GameCommandProfile.Supports(november, c)));
    }

    [Fact]
    public void NoOtherTrialCanUseACommandRecord()
    {
        var reader = Reader(0x140000000, 1);
        var stored = Receipt(reader, AdvancedTrial.Demo);
        foreach (var kind in Enum.GetValues<AdvancedTrial>().Except(Commands))
        {
            Assert.False(stored.Matches(reader, kind));
            Assert.Throws<InvalidDataException>(() => Receipt(reader, kind));
        }
    }
}
