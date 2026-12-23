using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu.Tests;

public sealed class GameModuleTests
{
    private static GameIdentity Identity(bool november) => new(-1, DateTime.UnixEpoch, 0x140000000,
        november ? GameNativeFactsNovember2026.ExeSha256 : GameBuildFacts.ExeSha256, !november, TestGame.Classes);

    public static IEnumerable<object[]> Commands() =>
        from november in new[] { false, true }
        from command in Enum.GetValues<GameCommand>()
        select new object[] { november, command.ToString() };

    [Theory, MemberData(nameof(Commands))]
    public void CommandsRequireAnExactEditionEvenForTheBuiltInAdapter(bool november, string name)
    {
        var identity = Identity(november);
        var command = Enum.Parse<GameCommand>(name);
        Assert.True(GameCommandProfile.Supports(identity, command));
        Assert.False(GameCommandProfile.Supports(identity with { ExeHash = new string('C', 64) }, command));
        Assert.False(GameCommandProfile.Supports(identity with { Verified = !identity.Verified }, command));
        Assert.False(GameCommandProfile.Supports(identity, (GameCommand)999));
    }

    [Fact]
    public void RemovingSharedOrIndirectBindingsHoldsOnlyTheirConsumers()
    {
        var source = GameCommandProfile.Find(Identity(true))!;
        void Missing(ulong key, bool global, params GameCommand[] expected)
        {
            var partial = source with { Functions = new(source.Functions), Globals = new(source.Globals) };
            Assert.True(global ? partial.Globals.Remove(key) : partial.Functions.Remove(key));
            var unavailable = Enum.GetValues<GameCommand>().Where(c => !GameMemory.HasCommandBindings(partial, c));
            Assert.Equal(expected, unavailable);
        }
        Missing(0x27D10F0, true, GameCommand.OwnedItems, GameCommand.Transfer);
        Missing(0x13BAEF8, true, GameCommand.Independence);
        Missing(0x27D10E0, true, GameCommand.Revival);
        Missing(0x33CED0, false, GameCommand.Alliance, GameCommand.Independence);
        Missing(0x2341F0, false, GameCommand.Revival);
        Missing(0x31CBA0, false, GameCommand.Calendar);
        Missing(0x29EDE0, false, GameCommand.Transfer);
        Missing(0x32B0E0, false, GameCommand.OwnedItems);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RuntimeModesAreIndependentAndCannotBeGrantedByAReadLayout(bool november)
    {
        var id = Identity(november);
        Assert.True(RuntimeRuleBuildProfile.Supports(id));
        Assert.True(RuntimeRuleBuildProfile.SupportsBuild(id.ExeHash));
        var modules = id.Modules!;
        Assert.Equal(november, RuntimeRuleBuildProfile.Find(id) != null);
        foreach (var mode in Enum.GetValues<AbilityRuleMode>())
        foreach (var traits in new[] { false, true })
        foreach (var list in new[] { false, true })
        {
            if (list && !traits) continue;
            var settings = new RuntimeRuleSettings(traits, mode, list);
            RuntimeRuleBuildProfile.RequireSettings(id, settings);
            var abilities = modules with { Patches = [GameFeature.RuntimeAbilities] };
            var slots = modules with { Patches = [GameFeature.RuntimeTraits] };
            Assert.Equal(!traits, abilities.Allows(settings));
            Assert.Equal(!list && mode == AbilityRuleMode.Original, slots.Allows(settings));
        }
        Assert.Throws<InvalidDataException>(() => (modules with { Patches = [GameFeature.TraitList] }).Validate());
        var unknown = id with { ExeHash = new string('F', 64) };
        Assert.False(RuntimeRuleBuildProfile.Supports(unknown));
        Assert.Throws<InvalidDataException>(() => new RuntimeRulePreferenceFile("fixture").For(unknown));
        Assert.Throws<InvalidDataException>(() => RuntimeRuleBuildProfile.RequireSettings(unknown, new(true)));
        Assert.DoesNotContain(GameCapabilities.Inspect(unknown), c => c.CanAttempt && c.Feature != GameFeature.BasicRead);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NativeBindingsPinEachModuleAndRejectSwappedAdapters(bool november)
    {
        var identity = Identity(november);
        var profile = GameBuildProfiles.RequireNative(identity);
        var other = GameBuildProfiles.RequireNative(Identity(!november));
        var modules = identity.Modules!;
        Assert.Equal(profile.Id, modules.ProfileId);
        Assert.Equal(profile.Sha256, modules.ProfileSha256);
        Assert.NotEqual(EnvironmentNativeBundle.DllHashFor(other), EnvironmentNativeBundle.DllHashFor(profile));
        Assert.NotEqual(SeasonNativeBundle.DllHashFor(other), SeasonNativeBundle.DllHashFor(profile));
        Assert.Throws<InvalidDataException>(() => (modules with { Adapter = Identity(!november).Modules!.Adapter }).Validate());
        Assert.Throws<InvalidDataException>(() => GameModules.Require(profile, (NativeModule)99));
        foreach (var module in Enum.GetValues<NativeModule>())
        {
            var binding = GameModules.Require(profile, module);
            Assert.Contains("GameBuildFacts.g.h", binding.Headers);
            Assert.Equal(november, binding.Bundle.Contains("November2026", StringComparison.Ordinal));
            Assert.Equal(november, modules.HeaderRoot.Length != 0);
        }
    }
}
