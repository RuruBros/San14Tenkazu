namespace San14Tenkazu.Tests;

public sealed partial class AdvancedCompatibilityTests
{
    private static readonly GameFeature[] RuntimeGroups =
        [GameFeature.RuntimeTraits, GameFeature.RuntimeAbilities, GameFeature.TraitList];

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void IsolatedModesKeepAllLivePermissionsAndInputBytesUnchanged(bool november, bool registered)
    {
        var reader = Identity(november, registered);
        var source = RuntimeSamples(november, RuntimeRuleSettings.Original);
        var before = source.ToDictionary(p => p.Key, p => p.Value.ToArray());
        var report = Inspect(reader, (a, n) => source[(a, n)]);
        Assert.False(report.ExecutionTested);
        Assert.Equal(8, GameMemory.RuntimeVerificationModes().Distinct().Count());
        foreach (var item in report.Checks)
        {
            var result = item.Verification;
            Assert.Equal(registered ? AdvancedAccess.RegisteredChecks : AdvancedAccess.Blocked, result.Access);
            Assert.Equal(LiveCheckState.NotRun, result.LiveExecution);
            Assert.Equal(LiveCheckState.NotRun, result.LiveRecovery);
            if (RuntimeGroups.Contains(item.Feature))
            {
                Assert.Equal(IsolationState.Restored, result.Isolation.State);
                Assert.Equal(item.Feature == GameFeature.TraitList ? 3 : 6, result.Isolation.Completed);
            }
            else Assert.Equal(IsolationState.NotMatched, result.Isolation.State);
        }
        Assert.All(before, pair => Assert.Equal(pair.Value, source[pair.Key]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnActivePatchIsNotMistakenForAnOriginalBaseline(bool november)
    {
        var source = RuntimeSamples(november, new(true, AbilityRuleMode.Cap200));
        var report = Inspect(Identity(november, true), (a, n) => source[(a, n)]);
        Assert.All(report.Checks.Where(c => RuntimeGroups.Contains(c.Feature)), c =>
        {
            Assert.Equal(AdvancedState.Matched, c.State);
            Assert.Equal(IsolationState.OriginalRequired, c.Verification.Isolation.State);
            Assert.Equal(AdvancedAccess.RegisteredChecks, c.Verification.Access);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APartialCaptureCannotBeCompletedFromProfileConstants(bool november)
    {
        var reader = Identity(november, false);
        var source = RuntimeSamples(november, new());
        var traits = RuntimeRuleBuildProfile.Find(Identity(november, true))?.Traits;
        var columns = (traits?.Layout ?? RuntimeTraitList.Definition).Columns;
        Assert.True(source.Remove((Module + columns.Rva, columns.Bytes.Length / 2)));
        var report = Inspect(reader, (a, n) => source[(a, n)]);
        var list = report.Checks.Single(c => c.Feature == GameFeature.TraitList);
        Assert.Equal(AdvancedState.Unavailable, list.State);
        Assert.Equal(IsolationState.NotMatched, list.Verification.Isolation.State);
        var ability = report.Checks.Single(c => c.Feature == GameFeature.RuntimeAbilities);
        Assert.Equal(AdvancedState.Matched, ability.State);
        Assert.Equal(IsolationState.MissingInput, ability.Verification.Isolation.State);
        Assert.Equal(AdvancedAccess.Blocked, ability.Verification.Access);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 30)]
    public void CalendarBoundaryRoundTripNeverCallsTheLiveWriterOrGrantsAccess(bool registered, int day)
    {
        var reader = Identity(false, registered);
        byte[] clock = [201, 0, 12, (byte)day, 23];
        byte[] Read(ulong a, int n)
        {
            if (a == Layout.Tables.State) return BitConverter.GetBytes(Layout.State);
            if (a == Layout.State) return BitConverter.GetBytes(reader.Classes.World);
            if (a == Layout.State + CalendarEdits.DateOffset && n == 5) return clock;
            throw new IOException();
        }
        var report = Inspect(reader, Read);
        var item = report.Checks.Single(c => c.Command == GameCommand.Calendar);
        Assert.Equal(new IsolationResult(IsolationState.Restored, 1), item.Verification.Isolation);
        Assert.Equal(registered ? AdvancedAccess.RegisteredChecks : AdvancedAccess.Blocked, item.Verification.Access);
        Assert.Equal(new byte[] { 201, 0, 12, (byte)day, 23 }, clock);
        Assert.DoesNotContain(report.Checks, c => c.Command != GameCommand.Calendar && c.Verification.Isolation.Completed != 0);
    }

    [Fact]
    public void ChangedClockSamplesCannotStartAnIsolatedEdit()
    {
        var reader = Identity(false, false);
        int samples = 0;
        var report = Inspect(reader, (a, n) =>
        {
            if (a == Layout.Tables.State) return BitConverter.GetBytes(Layout.State);
            if (a == Layout.State) return BitConverter.GetBytes(reader.Classes.World);
            if (a == Layout.State + CalendarEdits.DateOffset) return [201, 0, 1, 1, (byte)++samples];
            throw new IOException();
        });
        var item = report.Checks.Single(c => c.Command == GameCommand.Calendar);
        Assert.Equal(AdvancedState.Changed, item.State);
        Assert.Equal(IsolationState.NotMatched, item.Verification.Isolation.State);
        Assert.Equal(0, item.Verification.Isolation.Completed);
    }

    [Fact]
    public void CopiesRejectConflictsOutOfRangeWritesAndScratchAliases()
    {
        var memory = new ReviewMemory();
        byte[] input = [1, 2, 3];
        memory.Capture(100, input);
        input[0] = 9;
        memory.Capture(102, [3, 4]);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, memory.Read(100, 4));
        Assert.Throws<InvalidDataException>(() => memory.Capture(101, [9]));
        Assert.Throws<InvalidDataException>(() => memory.Capture(ulong.MaxValue, [1, 2]));
        Assert.Throws<InvalidDataException>(() => memory.Reserve(99, [0, 1]));
        Assert.Throws<EndOfStreamException>(() => memory.Write(103, [6, 7]));
        Assert.Throws<EndOfStreamException>(() => memory.Read(99, 1));
        Assert.True(memory.Restored);
        Assert.Equal(0, memory.Writes);
        memory.Write(102, [5, 6]);
        Assert.False(memory.Restored);
        Assert.Throws<InvalidOperationException>(() => new ReviewMemory().Merge(memory));
        memory.Write(102, [3, 4]);
        Assert.True(memory.Restored);
        Assert.Equal(new byte[] { 9, 2, 3 }, input);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(100, 99)]
    public void AiPlanUsesTheSameLimitsAndRestoresEveryByte(int raw, int expected)
    {
        const ulong address = 0x400000;
        var memory = new ReviewMemory();
        byte[] bytes = new byte[AiEdits.NodeRead];
        BitConverter.GetBytes(AiCatalog.Sequential).CopyTo(bytes, 8);
        BitConverter.GetBytes(raw).CopyTo(bytes, 0x28);
        memory.Capture(address, bytes);
        AiTree[] trees = [new(AiTreeKind.Force, 0, 0,
            [new AiNode(0, 0, AiCatalog.Sequential, null, -1, 0, [10], null, null)])];
        AiLiveTree[] live = [new(trees[0], address, [address])];
        var value = new AiGuideValue("fixture", [new(AiTreeKind.Force, 0, -1, 0)]);
        var plan = GameMemory.PlanAiChange(memory, trees, live, value);
        Assert.Equal(expected, plan.Requested);
        var receipt = GameMemory.CheckRecordRoundTrip(memory, plan.Edits,
            edits => GameMemory.Apply(memory, TestGame.Classes, edits));
        Assert.NotEqual(receipt.Changed.Single().Sha256, receipt.Restored.Single().Sha256);
        Assert.Equal(bytes, memory.Read(address, bytes.Length));
        Assert.True(memory.Restored);
        Assert.Equal(2, memory.Writes);
    }

    [Fact]
    public void AiReadbackRejectsAnUnrelatedByteChangeAndStillRunsUndo()
    {
        var memory = new ReviewMemory();
        var bytes = new byte[12];
        memory.Capture(100, bytes);
        var field = new FieldDef("fixture", RecordKind.AiArgs, 0, FieldKind.Int32, 0, 100);
        var edit = new RecordEdit(RecordKind.AiArgs, 100, bytes, "fixture", [new(field, 1)]);
        int step = 0;
        Assert.Throws<IOException>(() => GameMemory.CheckRecordRoundTrip(memory, [edit], edits =>
        {
            GameMemory.Apply(memory, TestGame.Classes, edits);
            memory.Write(111, [(byte)(++step == 1 ? 1 : 0)]);
        }));
        Assert.Equal(2, step);
        Assert.True(memory.Restored);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AiExtensionCanOnlyExchangeTheCopiedSelectorOnAnOriginalTable(bool changed)
    {
        const ulong selector = 0x880000;
        ulong table = Module + AiExtensionStub.OriginalVtableRva;
        var memory = new ReviewMemory();
        memory.Capture(selector, BitConverter.GetBytes(table));
        var bytes = new byte[0x108];
        BitConverter.GetBytes(Module + AiExtensionStub.SelectorRva).CopyTo(bytes, 8 + 0x80);
        if (changed) bytes[8 + 0x80] ^= 1;
        memory.Capture(table - 8, bytes);
        if (changed)
        {
            Assert.Throws<InvalidDataException>(() => GameMemory.ReplayExtension(memory, Module, false, selector));
            Assert.Equal(0, memory.Writes);
        }
        else
        {
            Assert.Equal(1, GameMemory.ReplayExtension(memory, Module, false, selector));
            Assert.Equal(4, memory.Writes);
        }
        Assert.True(memory.Restored);
        Assert.Equal(table, BitConverter.ToUInt64(memory.Read(selector, 8)));
        Assert.Equal(bytes, memory.Read(table - 8, bytes.Length));
    }

    [Fact]
    public void RuntimeRollbackFailureCannotProduceAReceipt()
    {
        var memory = new FailingRecovery();
        var original = new RuntimeRuleSettings();
        var wanted = new RuntimeRuleSettings(true);
        var writes = RuntimeRulePatches.Plan(Module, original, wanted, null);
        foreach (var change in writes) memory.Sample.Capture(change.Address, change.Before);
        var error = Assert.Throws<RuntimeRuleRecoveryException>(() =>
            GameMemory.CheckRuntimeRoundTrip(memory, Module, null, wanted, writes));
        Assert.Contains(error.InnerExceptions, e => e is IOException);
        Assert.False(memory.Sample.Restored);
    }

    private sealed class FailingRecovery : IRuntimeRuleMemory
    {
        internal ReviewMemory Sample { get; } = new();
        public byte[] Read(ulong address, int length) => Sample.Read(address, length);
        public void Write(RuntimeRuleWrite change, byte[] bytes)
        {
            if (bytes.SequenceEqual(change.Before)) throw new IOException("Injected restore fault");
            Sample.Write(change.Address, bytes);
            throw new IOException("Injected post-write fault");
        }
    }
}
