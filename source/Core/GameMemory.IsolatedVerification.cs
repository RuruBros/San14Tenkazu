namespace San14Tenkazu;

internal static partial class GameMemory
{
    // All addresses here are keys into detached dictionaries. No API in the
    // replay path accepts a process handle, a live memory object or an I/O delegate.
    private sealed class ReviewSample
    {
        internal readonly ReviewMemory Memory = new();
        internal IsolationState? Missing;
        internal AiTree[]? Trees;
        internal AiGuideValue[]? Values;
        internal Dictionary<AiSlot, int>? Slots;
        internal ulong Selector;

        internal static ReviewSample? For(GameFeature feature, GameCommand? command) =>
            feature is GameFeature.RuntimeTraits or GameFeature.RuntimeAbilities or GameFeature.TraitList or GameFeature.AiTrees ||
            command == GameCommand.Calendar ? new() : null;

        internal void Include(ulong address, byte[] bytes)
        {
            if (Missing is not null) return;
            try { Memory.Capture(address, bytes); }
            catch (InvalidDataException) { Missing = IsolationState.Changed; }
        }

        internal void Compare(ReviewSample first)
        {
            Missing ??= first.Missing;
            if (Missing is null && !Memory.SameInput(first.Memory)) Missing = IsolationState.Changed;
        }
    }

    private sealed class IsolatedReview(GameIdentity reader, GameEdition reference, GameLayout layout, CancellationToken token)
    {
        private readonly List<(AdvancedCheck Check, ReviewSample? Sample)> items = [];
        private ulong Module => reader.ModuleBase;
        private bool November => reference.Native == GameBuildProfiles.NovemberNative;
        private static readonly GameFeature[] RuntimeFeatures =
            [GameFeature.RuntimeTraits, GameFeature.RuntimeAbilities, GameFeature.TraitList];

        internal void Add(AdvancedCheck check, ReviewSample? first, ReviewSample? second)
        {
            if (check.State != AdvancedState.Matched) second = null;
            else if (second is not null) second.Compare(first!);
            items.Add((check, second));
        }

        internal AdvancedReview Finish()
        {
            token.ThrowIfCancellationRequested();
            var runtime = VerifyRuntime();
            var results = new List<AdvancedCheck>();
            foreach (var (check, sample) in items)
            {
                token.ThrowIfCancellationRequested();
                IsolationResult isolated;
                if (sample is null) isolated = IsolationResult.Unsupported;
                else if (sample.Missing is { } missing) isolated = new(missing);
                else if (check.Command == GameCommand.Calendar)
                    isolated = Verify(() => ReplayClock(sample.Memory, layout, reader.Classes.World));
                else if (check.Feature == GameFeature.AiTrees)
                    isolated = Verify(() => check.Extension
                        ? ReplayExtension(sample.Memory, Module, November, sample.Selector) : ReplayAi(sample));
                else isolated = runtime[check.Feature];
                results.Add(check with { Verification = AdvancedVerification.Inspect(reader, check, isolated) });
            }
            token.ThrowIfCancellationRequested();
            var modules = GameModules.For(reference.Native) ?? throw new InvalidDataException(L.Compatibility.Unavailable);
            return new(reference.Native.Id, modules.Adapter, DateTime.UtcNow, results.ToArray());
        }

        private static IsolationResult Verify(Func<int> run)
        {
            try
            {
                int completed = run();
                if (completed <= 0) throw new InvalidDataException("Empty isolated verification");
                return new(IsolationState.Restored, completed);
            }
            catch (ActiveRuntimeSettings) { return new(IsolationState.OriginalRequired); }
            catch (EndOfStreamException) { return new(IsolationState.MissingInput); }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                return new(IsolationState.Failed, Failure: error.GetType().Name);
            }
        }

        private int ReplayAi(ReviewSample sample)
        {
            var memory = sample.Memory;
            var trees = sample.Trees!;
            ulong manager = November ? AiBuildProfile.NovemberManager : AiMemory.ManagerPointerRva;
            var live = AiMemory.Read(memory, Module, trees, manager);
            void ApplyCopy(IReadOnlyList<RecordEdit> edits)
            {
                RequireAiTargets(memory, Module, manager, trees, sample.Slots!, edits);
                Apply(memory, reader.Classes, edits);
            }

            int completed = 0;
            foreach (var value in sample.Values!)
            {
                token.ThrowIfCancellationRequested();
                var plan = PlanAiChange(memory, trees, live, value);
                var result = CheckRecordRoundTrip(memory, plan.Edits, ApplyCopy);
                if (!memory.Restored || result.Changed.Length == 0 ||
                    result.Changed.SequenceEqual(result.Restored) || AiEdits.GameRaw(memory, trees, live, value) != plan.Before)
                    throw new InvalidDataException("AI record verification failed");
                completed++;
            }
            return completed;
        }

        private Dictionary<GameFeature, IsolationResult> VerifyRuntime()
        {
            // RuntimeRulePatches verifies a complete configuration. A missing
            // guard from another group must never be filled in from the profile.
            var sources = items.Where(i => RuntimeFeatures.Contains(i.Check.Feature)).Select(i => i.Sample).ToArray();
            var counts = RuntimeFeatures.ToDictionary(f => f, _ => 0);
            IsolationResult validation;
            if (sources.Length != counts.Count || sources.Any(s => s is null || s.Missing != null))
                validation = new(IsolationState.MissingInput);
            else
            {
                var memory = new ReviewMemory();
                try { foreach (var sample in sources) memory.Merge(sample!.Memory); }
                catch (InvalidDataException) { return counts.ToDictionary(p => p.Key, _ => new IsolationResult(IsolationState.Changed)); }
                validation = Verify(() => ReplayModes(memory, counts));
            }
            return counts.ToDictionary(p => p.Key, p => validation.State == IsolationState.Restored
                ? validation with { Completed = p.Value } : validation);
        }

        private int ReplayModes(ReviewMemory memory, Dictionary<GameFeature, int> counts)
        {
            var profile = November ? RuntimeRuleBuildProfile.ForReview(reference) : null;
            var current = RuntimeRulePatches.DetectFull(memory.Read, Module, profile);
            if (current is null) throw new InvalidDataException("Unknown runtime configuration");
            if (current != RuntimeRuleSettings.Original) throw new ActiveRuntimeSettings();
            RuntimeTraitList.VerifyOriginalTables(memory.Read, Module, 0, profile?.Traits);
            const ulong scratch = 0x300000000000;
            var columns = (profile?.Traits.Layout ?? RuntimeTraitList.Definition).Columns;
            memory.Reserve(scratch, RuntimeTraitList.Build(Module, scratch,
                memory.Read(Module + columns.Rva, columns.Bytes.Length / 2), profile?.Traits));
            foreach (var mode in RuntimeVerificationModes())
            {
                token.ThrowIfCancellationRequested();
                var writes = RuntimeRulePatches.Plan(Module, RuntimeRuleSettings.Original, mode, profile);
                if (mode.TraitList9)
                    writes.Add(new(Module + (profile?.Traits.Site ?? RuntimeTraitList.Site),
                        RuntimeTraitList.Original, RuntimeTraitList.Jump(scratch), true));
                if (writes.Count == 0) throw new InvalidDataException("Empty runtime plan");
                int before = memory.Writes;
                CheckRuntimeRoundTrip(memory, Module, profile, mode, writes);
                if (!memory.Restored || memory.Writes - before != writes.Count * 2)
                    throw new InvalidDataException("Runtime changes were not restored");
                if (mode.Traits9) counts[GameFeature.RuntimeTraits]++;
                if (mode.Expanded) counts[GameFeature.RuntimeAbilities]++;
                if (mode.TraitList9) counts[GameFeature.TraitList]++;
            }
            return counts.Values.Sum();
        }

        private sealed class ActiveRuntimeSettings : Exception;
    }

    internal static int ReplayExtension(ReviewMemory memory, ulong module, bool november, ulong selector)
    {
        ulong original = module + (november ? NovemberSelectorTable : AiExtensionStub.OriginalVtableRva);
        ulong flags = AiExtensionSettings.Default.Flags, requested = flags | 1;
        // These are inert scratch bytes. Check the same selector/configuration
        // transaction as the adapter without running or installing any code.
        const ulong data = 0x300000000000;
        ulong installed = data + AiExtensionStub.Vtable;
        byte[] table = november ? NovemberAiTable(module, 0) : memory.Read(original - 8, 0x108);
        const int entry = 8 + 0x80;
        ulong expectedSelector = module + (november ? AiExtensionStub.November : AiExtensionStub.Original).Selector;
        if (!memory.Read(original - 8, table.Length).SequenceEqual(table) || BitConverter.ToUInt64(table, entry) != expectedSelector)
            throw new InvalidDataException("Unknown selector table");
        // Stand in for the extension with a non-callable token in the copied table.
        var privateTable = table.ToArray();
        BitConverter.GetBytes(ulong.MaxValue).CopyTo(privateTable, entry);
        memory.Reserve(data + AiExtensionStub.Config, BitConverter.GetBytes(flags));
        memory.Reserve(installed - 8, privateTable);
        var changes = AiExtensionChanges(data, flags, requested, selector, original, installed);
        void Check(ulong expected, ulong bits)
        {
            ulong actual = BitConverter.ToUInt64(memory.Read(selector, 8));
            if (actual != expected || !memory.Read(actual - 8, table.Length).SequenceEqual(actual == original ? table : privateTable) ||
                !memory.Read(original - 8, table.Length).SequenceEqual(table) ||
                AiExtensionSettings.FromFlags(BitConverter.ToUInt64(memory.Read(data + AiExtensionStub.Config, 8))).Flags != bits)
                throw new InvalidDataException("AI selector verification failed");
        }
        RuntimeRuleTransaction.Apply(memory, changes, () => { }, () =>
        {
            Check(installed, requested);
            RestoreExtensionChanges(memory, changes, () => Check(original, flags));
        });
        if (!memory.Restored || memory.Writes != 4) throw new InvalidDataException("AI selector was not restored");
        return 1;
    }

    internal static int ReplayClock(ReviewMemory memory, GameLayout layout, ulong worldClass)
    {
        var clock = CalendarEdits.Read(memory, layout.Tables.State, layout.State, worldClass);
        var next = RoundTripChecks.Neighbor(clock.Date);
        var changed = CalendarEdits.Apply(memory, layout.Tables.State, layout.State, worldClass, clock, next);
        var restored = CalendarEdits.Apply(memory, layout.Tables.State, layout.State, worldClass, changed, clock.Date);
        if (restored != clock || !memory.Restored || memory.Writes != 2) throw new InvalidDataException("Clock was not restored");
        return 1;
    }
}
