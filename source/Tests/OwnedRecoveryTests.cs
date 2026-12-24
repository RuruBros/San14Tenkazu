#if LOCAL_DEVELOPER
using Permit = San14Tenkazu.GameMemory.AdvancedPermit;
#endif

namespace San14Tenkazu.Tests;

public sealed class OwnedRecoveryTests
{
    private const ulong Selector = 0x110000, Original = 0x120000, Data = 0x130000;
    private const ulong Table = Data + AiExtensionStub.Vtable;
    private static readonly ulong Default = AiExtensionSettings.Default.Flags;

#if LOCAL_DEVELOPER
    [Fact]
    public void DetachedSelectorConflictsRequireRestartWithoutReplacingOrDeletingOwnership()
    {
        if (!OperatingSystem.IsWindows()) return;
        var reader = new GameIdentity(77, DateTime.UnixEpoch, 0x1000, new string('A', 64), false, TestGame.Classes);
        string folder = Directory.CreateTempSubdirectory().FullName;
        string journal = Path.Combine(folder, "owner.json"), path = journal + ".selector.dpapi";
        try
        {
            Assert.Null(Permit.ReadSelectorOwner(path, reader, Selector));
            var active = Permit.SelectorOwner.Capture(reader, Selector, Data, Default | 1);
            Permit.RecordSelectorOwner(path, reader, Selector, Data, Default | 1);
            Assert.True(Permit.PendingRecovery(reader, AdvancedTrial.Extension, journal));
            Assert.Throws<InvalidOperationException>(() => Permit.ReadSelectorOwner(path, reader, Selector + 8));
            Permit.RecordDetachedSelector(path, active);
            byte[] original = File.ReadAllBytes(path);
            var detached = Permit.ReadSelectorOwner(path, reader, Selector)!;
            Assert.False(Permit.PendingRecovery(reader, AdvancedTrial.Extension, journal));
            Assert.Equal(Data, Permit.ReusableSelector(detached, false, address =>
            {
                Assert.Equal(Table, address);
                return (Data, Default);
            }));
            Assert.Throws<Permit.SelectorRestartException>(() => Permit.ReadSelectorOwner(path, reader, Selector + 8));
            Assert.Throws<Permit.SelectorRestartException>(() => Permit.ReusableSelector(detached, false, _ => (Data, Default | 1)));
            Assert.Throws<Permit.SelectorRestartException>(() => Permit.ReusableSelector(detached, false, _ => (Data + 4096, Default)));
            Assert.Throws<Permit.SelectorRestartException>(() => Permit.ReusableSelector(detached, false,
                _ => throw new InvalidDataException("Retained page changed.")));
            Assert.Throws<InvalidOperationException>(() => Permit.ReadSelectorOwner(path,
                reader with { StartTimeUtc = reader.StartTimeUtc.AddTicks(1) }, Selector));
            Assert.Equal(original, File.ReadAllBytes(path));
            Assert.False(Permit.PendingRecovery(reader, AdvancedTrial.Extension, journal));
            Assert.Equal(detached, Permit.ReadSelectorOwner(path, reader, Selector));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SelectorJournalFollowsVerifiedRollbackAndRetainsOnlyOneReusableAllocation(bool confirmed)
    {
        if (!OperatingSystem.IsWindows()) return;
        var reader = new GameIdentity(77, DateTime.UnixEpoch, 0x1000, new string('A', 64), false, TestGame.Classes);
        string folder = Directory.CreateTempSubdirectory().FullName;
        string journal = Path.Combine(folder, "owner.json"), path = journal + ".selector.dpapi";
        bool Pending() => Permit.PendingRecovery(reader, AdvancedTrial.Extension, journal);
        var memory = new ReviewMemory();
        var install = GameMemory.AiExtensionChanges(Data, Default, Default | 1, Selector, Original, Table);
        foreach (var change in install) memory.Capture(change.Address, change.Before);
        var next = Permit.SelectorOwner.Capture(reader, Selector, Data, Default | 1);
        bool retained = false;
        try
        {
            void Fail() => Permit.InstallSelector(path, next, null, memory, install, () => retained = true,
                () =>
                {
                    Assert.True(Pending());
                    Assert.Equal(Permit.SelectorPhase.Installing, Permit.ReadSelectorOwner(path, reader, Selector)!.Phase);
                    throw new IOException("Injected final selector check failure.");
                },
                () =>
                {
                    Assert.True(memory.Restored);
                    if (!confirmed) throw new IOException("Injected selector rollback check failure.");
                });
            if (confirmed) Assert.Throws<IOException>(Fail);
            else Assert.Equal(2, Assert.Throws<RuntimeRuleRecoveryException>(Fail).InnerExceptions.Count);
            Assert.True(memory.Restored && retained);
            Assert.Equal(!confirmed, Pending());
            var owner = Permit.ReadSelectorOwner(path, reader, Selector)!;
            Assert.Throws<InvalidOperationException>(() => owner.RequireDetached(Data, Default | 1, true));
            Assert.Throws<InvalidOperationException>(() => owner.RequireDetached(Data + 4096, Default, true));
            if (!confirmed)
            {
                Assert.Throws<InvalidOperationException>(() => owner.RequireDetached(Data, Default, false));
                owner.RequireDetached(Data, Default, true);
                Permit.RecordDetachedSelector(path, owner);
            }
            int writes = memory.Writes;
            Assert.Throws<InvalidOperationException>(() => Permit.InstallSelector(path, next, null, memory, install,
                () => Assert.Fail("Owner changed before installation."), () => { }, () => { }));
            Assert.Equal(writes, memory.Writes);
            Assert.False(Pending());
            for (int cycle = 0; cycle < 5; cycle++)
            {
                var prior = Permit.ReadSelectorOwner(path, reader, Selector)!;
                prior.RequireDetached(Data, Default, false);
                Assert.False(Pending());
                Assert.Throws<InvalidOperationException>(() => prior.RequireAttached(Data, Default));
                Permit.InstallSelector(path, next, prior, memory, install, () => { }, () => Assert.False(memory.Restored),
                    () => Assert.Fail("Successful installation unexpectedly rolled back."));
                Assert.True(Pending());
                Assert.False(Permit.PendingRecovery(reader with { ProcessId = 78 }, AdvancedTrial.Extension, journal));
                Assert.Equal(next, Permit.ReadSelectorOwner(path, reader, Selector));
                var restore = GameMemory.DetachSelector(prior.Data, Default | 1, Selector, Table, Original);
                RuntimeRuleTransaction.Apply(memory, restore, () => { }, () =>
                {
                    Assert.True(memory.Restored);
                    Permit.RecordDetachedSelector(path, next);
                });
                Assert.False(Pending());
                Assert.Equal(prior, Permit.ReadSelectorOwner(path, reader, Selector));
            }
            Assert.Single(Directory.EnumerateFiles(folder));
        }
        finally { File.Delete(path); Directory.Delete(folder); }
    }
#endif

    [Fact]
    public void DisableRestoresBothSelectorAndConfigAndCanRetryAfterFailedReadback()
    {
        var memory = new ReviewMemory();
        var install = GameMemory.AiExtensionChanges(Data, Default, Default | 1, Selector, Original, Table);
        foreach (var change in install) memory.Capture(change.Address, change.Before);
        RuntimeRuleTransaction.Apply(memory, install, () => { }, () => { });
        var restore = GameMemory.DetachSelector(Data, Default | 1, Selector, Table, Original);
        Assert.Equal(2, restore.Length);
        Assert.Throws<IOException>(() => RuntimeRuleTransaction.Apply(memory, restore, () => { }, () => throw new IOException()));
        foreach (var change in install) Assert.Equal(change.After, memory.Read(change.Address, 8));
        RuntimeRuleTransaction.Apply(memory, restore, () => { }, () => { });
        Assert.True(memory.Restored);
        Assert.Throws<InvalidDataException>(() => RuntimeRuleTransaction.Apply(memory, restore, () => { }, () => { }));
        Assert.True(memory.Restored);
        Assert.Single(GameMemory.DetachSelector(Data, Default, Selector, Table, Original));
    }

    [Fact]
    public void ForeignSelectorOrChangedFlagsBlockEveryWrite()
    {
        Assert.Throws<InvalidDataException>(() => GameMemory.DetachSelector(Data, Default, Selector, Table + 8, Original));
        Assert.Throws<InvalidDataException>(() => GameMemory.DetachSelector(Data, ulong.MaxValue, Selector, Table, Original));
        var restore = GameMemory.DetachSelector(Data, Default | 1, Selector, Table, Original);
        foreach (var foreign in restore)
        {
            var memory = new ReviewMemory();
            foreach (var change in restore) memory.Capture(change.Address, change == foreign ? change.After : change.Before);
            Assert.Throws<InvalidDataException>(() => RuntimeRuleTransaction.Apply(memory, restore, () => { }, () => { }));
            Assert.Equal(0, memory.Writes);
        }
    }

    [Fact]
    public void OnlyExactOwnedRuntimeBytesCanBeNormalized()
    {
        var profile = RuntimeRuleBuildProfile.ForReview(GameBuildProfiles.Editions.Single(e => e.Native == GameBuildProfiles.NovemberNative));
        foreach (var mode in GameMemory.RuntimeVerificationModes())
        {
            foreach (var patch in profile.Patches)
            {
                var bytes = patch.Bytes(mode);
                GameMemory.NormalizeOwnedRuntime(patch.Rva, bytes, profile, mode, Data);
                Assert.Equal(Convert.FromHexString(patch.Before), bytes);
                var bad = patch.Bytes(mode);
                bad[^1] ^= 1;
                Assert.Throws<InvalidDataException>(() => GameMemory.NormalizeOwnedRuntime(patch.Rva, bad, profile, mode, Data));
            }
            if (!mode.TraitList9) continue;
            var jump = RuntimeTraitList.Jump(Data);
            ulong site = profile.Traits.Site;
            Assert.Throws<InvalidDataException>(() => GameMemory.NormalizeOwnedRuntime(site, jump, profile, mode, Data + 1));
            Assert.Throws<InvalidDataException>(() => GameMemory.NormalizeOwnedRuntime(site, jump, profile, mode, 0));
            GameMemory.NormalizeOwnedRuntime(site, jump, profile, mode, Data);
            Assert.Equal(RuntimeTraitList.Original, jump);
        }
    }
}
