using System.Security.Cryptography;

namespace San14Tenkazu;

// Shared transaction checks. Callers own the session, storage and lifetime
// of the memory supplied here. These methods never open a process.
internal static partial class GameMemory
{
    internal static (string Key, string Label, int Before, int Requested, IReadOnlyList<RecordEdit> Edits)
        PlanAiChange(IRecordMemory memory, AiTree[] trees, AiLiveTree[] live, AiGuideValue value)
    {
        if (AiEdits.GameRaw(memory, trees, live, value) is not int before ||
            AiEdits.FileRaw(trees, value) is not int stock || before < 0 || before > AiEdits.MaxRaw(stock))
            throw new InvalidDataException(L.Ai.ValueNotFound(value.Label));
        int requested = before == AiEdits.MaxRaw(stock) ? before - 1 : before + 1;
        var plan = AiEdits.Plan(memory, trees, live, value.Label, [(value, requested)]);
        if (plan.Refused || plan.Edits.Sum(edit => edit.Changes.Count) != AiEdits.Slots(trees, value).Count)
            throw new InvalidDataException(plan.Refused ? plan.Refusal : L.Ai.TreeChanged);
        return (Key: AiAdjustments.Key(value), value.Label, Before: before, Requested: requested, plan.Edits);
    }

    internal sealed record AiTrialBytes(ulong Address, string Sha256);

    internal static (AiTrialBytes[] Changed, AiTrialBytes[] Restored) CheckRecordRoundTrip(IRecordMemory memory,
        IReadOnlyList<RecordEdit> edits, Action<IReadOnlyList<RecordEdit>> apply)
    {
        foreach (var edit in edits)
            if (!memory.Read(edit.Address, edit.Expected.Length).AsSpan().SequenceEqual(edit.Expected))
                throw new InvalidOperationException(L.Ai.TreeChanged);
        var undo = Undo.Of(edits);
        AiTrialBytes[] Check(IReadOnlyList<RecordEdit> expected) => expected.Select(edit =>
        {
            byte[] read = memory.Read(edit.Address, edit.Expected.Length);
            if (!read.AsSpan().SequenceEqual(edit.Expected)) throw new IOException(L.Ai.TreeChanged);
            return new AiTrialBytes(edit.Address, Convert.ToHexString(SHA256.HashData(read)));
        }).ToArray();

        apply(edits);
        AiTrialBytes[] changed;
        AiTrialBytes[] restored = [];
        try { changed = Check(undo); }
        finally
        {
            apply(undo);
            restored = Check(edits);
        }
        return (changed, restored);
    }

    internal static RuntimeRuleWrite[] AiExtensionChanges(ulong data, ulong previousFlags, ulong flags,
        ulong selector, ulong previousTable, ulong installed)
    {
        RuntimeRuleWrite[] changes = [
            new(data + AiExtensionStub.Config, BitConverter.GetBytes(previousFlags), BitConverter.GetBytes(flags), false),
            new(selector, BitConverter.GetBytes(previousTable), BitConverter.GetBytes(installed), false)
        ];
        return changes.Where(change => !change.Before.SequenceEqual(change.After)).ToArray();
    }

    // Restore the selector as well as the settings. An already published table
    // stays allocated because a suspended thread may still hold a reference.
    internal static RuntimeRuleWrite[] DetachSelector(ulong data, ulong previousFlags, ulong selector,
        ulong current, ulong original)
    {
        if (data == 0 || current != checked(data + AiExtensionStub.Vtable) || original == 0 ||
            original == current || !AdvancedTrialPolicy.VerifiedSelectorFlags(previousFlags))
            throw new InvalidDataException(L.AiExtensions.ForeignNode);
        return AiExtensionChanges(data, previousFlags, AiExtensionSettings.Default.Flags, selector, current, original);
    }

    private static void RestoreExtensionChanges(IRuntimeRuleMemory memory, RuntimeRuleWrite[] changed, Action verify) =>
        RuntimeRuleTransaction.Apply(memory, changed.Reverse().Select(w => w with { Before = w.After, After = w.Before }).ToArray(),
            () => { }, verify);

    internal static RuntimeRuleSettings[] RuntimeVerificationModes() =>
        (from ability in Enum.GetValues<AbilityRuleMode>()
         from traits in new[] { (false, false), (true, false), (true, true) }
         let settings = new RuntimeRuleSettings(traits.Item1, ability, traits.Item2)
         where settings != RuntimeRuleSettings.Original
         select settings).ToArray();

    private sealed class RuntimeTrialComplete : Exception;

    internal static void CheckRuntimeRoundTrip(IRuntimeRuleMemory memory, ulong module, RuntimeRuleBuildProfile? profile,
        RuntimeRuleSettings wanted, IReadOnlyList<RuntimeRuleWrite> writes)
    {
        try
        {
            RuntimeRuleTransaction.Apply(memory, writes, () => { }, () =>
            {
                RuntimeRulePatches.VerifyFull(memory.Read, module, wanted, profile);
                if (RuntimeRulePatches.DetectFull(memory.Read, module, profile) != wanted)
                    throw new InvalidDataException(L.RuntimeErrors.TraitRuleStateChanged);
                // Exercise the transaction recovery path even after successful readback.
                throw new RuntimeTrialComplete();
            });
        }
        catch (RuntimeTrialComplete) { }
        RuntimeRulePatches.VerifyFull(memory.Read, module, RuntimeRuleSettings.Original, profile);
        RuntimeTraitList.VerifyOriginalTables(memory.Read, module, 0, profile?.Traits);
    }
}
