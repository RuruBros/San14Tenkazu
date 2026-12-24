namespace San14Tenkazu.Tests;

public sealed partial class AdvancedCompatibilityTests
{
    private const ulong Module = 0x140000000;
    private static readonly GameLayout Layout = new(GameBuildProfiles.Current.Layout.Tables(0x100000),
        1, 2, 344, 3, 1001, 4, 5, 110, [6], [7], 8, 0, 0x900000);
    private static GameIdentity Identity(bool november, bool registered)
    {
        var id = new GameIdentity(-1, DateTime.UnixEpoch, Module,
            november ? GameNativeFactsNovember2026.ExeSha256 : GameBuildFacts.ExeSha256, !november,
            TestGame.Classes with { DoctrinePanel = 0x7015 });
        return registered ? id : (id with { ExeHash = new string('C', 64), Verified = false })
            .BindReadLayout(l => (l == GameSessionReader.Original) != november);
    }

    private static AdvancedReview Inspect(GameIdentity id, Func<ulong, int, byte[]> read, CancellationToken token = default) =>
        GameMemory.InspectAdvanced(id, Layout, read, (_, _, _) => { }, () => throw new FileNotFoundException(), token);

    private static Dictionary<(ulong, int), byte[]> RuntimeSamples(bool november, RuntimeRuleSettings settings)
    {
        var profile = RuntimeRuleBuildProfile.Find(Identity(november, true));
        var memory = new Dictionary<(ulong, int), byte[]>();
        void Add(ulong rva, byte[] bytes) => memory[(Module + rva, bytes.Length)] = bytes;
        foreach (var site in profile?.Patches ?? RuntimeRulePatches.All)
            Add(site.GuardRva, RuntimeRulePatches.Guard(site, settings, profile));
        var layout = profile?.Traits.Layout ?? RuntimeTraitList.Definition;
        foreach (var block in new[] { layout.Columns }.Concat(layout.Tables).Concat(layout.Guards))
            Add(block.Rva, RuntimeTraitList.Rebase(block, Module, layout));
        Add(profile?.Traits.Site ?? RuntimeTraitList.Site, RuntimeTraitList.Original);
        return memory;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void PassiveResultsAreSeparateFromEveryPermission(bool november, bool registered)
    {
        var id = Identity(november, registered);
        var memory = RuntimeSamples(november, new());
        var permissions = Enum.GetValues<GameFeature>().Select(f => GameCapabilities.Inspect(id, f).State).ToArray();
        var report = Inspect(id, (a, n) => memory.TryGetValue((a, n), out var bytes) ? bytes : throw new IOException());
        Assert.Equal(november ? BuildAdapter.November2026 : BuildAdapter.Original, report.Adapter);
        Assert.False(report.ExecutionTested);
        Assert.Equal(18, report.Checks.Length);
        Assert.Equal(Enum.GetValues<GameCommand>(), report.Checks.Where(c => c.Command.HasValue).Select(c => c.Command!.Value));
        Assert.Equal(2, report.Checks.Count(c => c.Feature == GameFeature.AiTrees && c.State == AdvancedState.Unavailable));
        Assert.Equal(3, report.Checks.Count(c => c.State == AdvancedState.Matched));
        foreach (var check in report.Checks)
        {
            Assert.Equal(registered, GameCapabilities.Inspect(id, check.Feature).CanAttempt);
            if (check.Command is { } command) Assert.Equal(registered, GameCommandProfile.Supports(id, command));
            if (check.Feature is GameFeature.RuntimeTraits or GameFeature.RuntimeAbilities or GameFeature.TraitList)
            {
                Assert.Equal(AdvancedState.Matched, check.State);
                Assert.True(check.Reads > 0);
            }
        }
        Assert.Equal(permissions, Enum.GetValues<GameFeature>().Select(f => GameCapabilities.Inspect(id, f).State));
        if (!registered) Assert.Null(id.Modules);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KnownPatchesAreRecognizedOnlyOnRegisteredBuilds(bool november)
    {
        var memory = RuntimeSamples(november, new(true, AbilityRuleMode.Growth200));
        foreach (bool registered in new[] { true, false })
        {
            var report = Inspect(Identity(november, registered), (a, n) => memory[(a, n)]);
            foreach (var feature in new[] { GameFeature.RuntimeAbilities, GameFeature.RuntimeTraits })
                Assert.Equal(registered ? AdvancedState.Matched : AdvancedState.Different,
                    report.Checks.Single(c => c.Feature == feature).State);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingFilesAndOneUnstableGuardDoNotHideOtherRows(bool november)
    {
        var id = Identity(november, false);
        var memory = RuntimeSamples(november, new());
        var profile = RuntimeRuleBuildProfile.Find(Identity(november, true));
        var guard = (profile?.Patches ?? RuntimeRulePatches.All).First(p => p.Traits != p.Before);
        int samples = 0;
        var report = Inspect(id, (a, n) =>
        {
            var bytes = memory[(a, n)].ToArray();
            if (a == Module + guard.GuardRva && ++samples > 1) bytes[0] ^= 1;
            return bytes;
        });
        Assert.Equal(AdvancedState.Changed, report.Checks.Single(c => c.Feature == GameFeature.RuntimeTraits).State);
        Assert.Equal(AdvancedState.Matched, report.Checks.Single(c => c.Feature == GameFeature.RuntimeAbilities).State);
        Assert.Equal(AdvancedState.Matched, report.Checks.Single(c => c.Feature == GameFeature.TraitList).State);
    }

    [Fact]
    public void CalendarRequiresStableStateAndClockButNoFrameOnOriginal()
    {
        var id = Identity(false, false);
        int count = 0;
        byte[] Read(ulong a, int n)
        {
            if (a == Layout.Tables.State) return BitConverter.GetBytes(Layout.State);
            if (a == Layout.State) return BitConverter.GetBytes(id.Classes.World);
            if (a == Layout.State + CalendarEdits.DateOffset) return [201, 0, 1, 1, (byte)(++count / 2)];
            throw new IOException();
        }
        var result = Inspect(id, Read);
        Assert.Equal(AdvancedState.Changed, result.Checks.Single(c => c.Command == GameCommand.Calendar).State);
        Assert.All(result.Checks.Where(c => c.Command is not null and not GameCommand.Calendar),
            c => Assert.Equal(AdvancedState.Unavailable, c.State));
    }

    [Fact]
    public void AmbiguousReferencesAndCancellationNeverProduceAReport()
    {
        var id = Identity(false, false);
        Assert.Throws<InvalidDataException>(() => Inspect(id.BindReadLayout(_ => true), (_, _) => []));
        Assert.Throws<InvalidDataException>(() => Inspect(id.BindReadLayout(_ => false), (_, _) => []));
        Assert.Throws<InvalidDataException>(() => Inspect(Identity(true, true) with { Verified = true }, (_, _) => []));
        Assert.Throws<OperationCanceledException>(() => Inspect(id, (_, _) => [], new CancellationToken(true)));
    }
}
