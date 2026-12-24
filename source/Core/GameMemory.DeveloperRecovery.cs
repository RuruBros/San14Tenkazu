#if LOCAL_DEVELOPER
using System.Text.Json;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        // Phase zero also describes the protected owner written before phases existed.
        internal enum SelectorPhase { Active, Installing, Detached }

        internal sealed record SelectorOwner(int Process, DateTime Started, ulong Module, string Build,
            ulong Selector, ulong Data, ulong Flags)
        {
            public SelectorPhase Phase { get; init; }

            internal static SelectorOwner Capture(GameIdentity id, ulong selector, ulong data, ulong flags) =>
                new(id.ProcessId, id.StartTimeUtc, id.ModuleBase, id.ExeHash, selector, data, flags);

            internal bool Owns(GameIdentity id) => Process == id.ProcessId && Started == id.StartTimeUtc &&
                Module == id.ModuleBase && Build == id.ExeHash;

            internal void RequireValid()
            {
                if (!Enum.IsDefined(Phase) || Selector == 0 || Data < 2 * AiExtensionStub.Page ||
                    Data > long.MaxValue || Data % AiExtensionStub.Page != 0 ||
                    !AdvancedTrialPolicy.VerifiedSelectorFlags(Flags) ||
                    Phase == SelectorPhase.Detached && Flags != AiExtensionSettings.Default.Flags)
                    throw new InvalidOperationException(L.AiExtensions.ForeignNode);
            }

            internal void RequireDetached(ulong data, ulong flags, bool restoring)
            {
                RequireValid();
                if (Data != data || flags != AiExtensionSettings.Default.Flags ||
                    !restoring && Phase != SelectorPhase.Detached)
                    throw new InvalidOperationException(L.AiExtensions.ForeignNode);
            }

            internal void RequireAttached(ulong data, ulong flags)
            {
                if (Phase == SelectorPhase.Detached || Data != data || Flags != flags)
                    throw new InvalidOperationException(L.AiExtensions.ForeignNode);
            }
        }

        internal sealed class SelectorRestartException(Exception? cause = null)
            : InvalidOperationException(L.DeveloperUi.SelectorRestartReason, cause);

        internal static SelectorOwner? ReadSelectorOwner(string path, GameIdentity id, ulong selector)
        {
            var owner = ReloadStore.ReadValue<SelectorOwner>(path);
            if (owner is null) return null;
            owner.RequireValid();
            if (!owner.Owns(id)) throw new InvalidOperationException(L.AiExtensions.ForeignNode);
            if (owner.Selector != selector && owner.Phase == SelectorPhase.Detached)
                throw new SelectorRestartException();
            if (owner.Selector != selector)
                throw new InvalidOperationException(L.AiExtensions.ForeignNode);
            return owner;
        }

        // A detached allocation can still be referenced by a running frame.
        // Never discard it or substitute a new allocation when validation fails.
        internal static ulong ReusableSelector(SelectorOwner owner, bool restoring,
            Func<ulong, (ulong Data, ulong Flags)> read)
        {
            try
            {
                var retained = read(checked(owner.Data + AiExtensionStub.Vtable));
                owner.RequireDetached(retained.Data, retained.Flags, restoring);
                return retained.Data;
            }
            catch (Exception error) when (owner.Phase == SelectorPhase.Detached &&
                error is not (OperationCanceledException or OutOfMemoryException))
            {
                throw new SelectorRestartException(error);
            }
        }

        internal sealed record SelectorSample(ulong Node, ulong Recover, ulong Evade, ulong Retreat, ulong Retained);

        internal static SelectorSample InspectSelector(GameIdentity reader, string journal)
        {
            if (!reader.ReadOnly || reader.Permit is not null || !IsSameGame(reader))
                throw new InvalidOperationException(L.Errors.ProcessChanged);
            var handle = OpenRead(reader.ProcessId);
            try { return SampleSelector(handle, reader, journal); }
            finally { CloseHandle(handle); }
        }

        private static SelectorSample SampleSelector(IntPtr handle, GameIdentity reader, string journal)
        {
            lock (AiExtensionLock)
            {
                var (trees, _) = ReadNovemberStock(reader);
                RequireAiExtensionTree(trees);
                var target = ReadNovemberAiTarget(handle, reader, trees);
                string path = journal + ".selector.dpapi";
                var owner = ReadSelectorOwner(path, reader, target.Selector);
                if (target.Data != 0 || owner is { Phase: not SelectorPhase.Detached })
                    throw new InvalidOperationException(L.AiExtensions.ForeignNode);
                RequireEditPage(handle, target.Selector, 8, PageReadWrite);
                ulong retained = owner is null ? 0 : RetainedSelectorData(handle, reader, target, owner, false);
                if (ReadSelectorOwner(path, reader, target.Selector) != owner)
                    throw new InvalidOperationException(L.Errors.StateMoved);
                return new(target.Selector, target.Recover, target.Evade, target.Retreat, retained);
            }
        }

        internal static void RequireSelectorOwner(string path, GameIdentity id, ulong selector, ulong data, ulong flags)
        {
            var owner = ReadSelectorOwner(path, id, selector) ?? throw new InvalidOperationException(L.AiExtensions.ForeignNode);
            owner.RequireAttached(data, flags);
        }

        internal static void RecordSelectorOwner(string path, GameIdentity id, ulong selector, ulong data, ulong flags) =>
            ReloadStore.WriteValue(path, SelectorOwner.Capture(id, selector, data, flags));

        internal static void RecordDetachedSelector(string path, SelectorOwner owner) =>
            ReloadStore.WriteValue(path, owner with { Phase = SelectorPhase.Detached, Flags = AiExtensionSettings.Default.Flags });

        internal static void InstallSelector(string path, SelectorOwner next, SelectorOwner? previous,
            IRuntimeRuleMemory memory, RuntimeRuleWrite[] changes, Action retain, Action verifyInstalled, Action verifyRollback)
        {
            next.RequireValid();
            bool prepared = false;
            try
            {
                RuntimeRuleTransaction.Apply(memory, changes, () =>
                {
                    if (ReloadStore.ReadValue<SelectorOwner>(path) != previous)
                        throw new InvalidOperationException(L.Errors.StateMoved);
                    ReloadStore.WriteValue(path, next with { Phase = SelectorPhase.Installing });
                    prepared = true;
                    retain();
                }, () =>
                {
                    verifyInstalled();
                    ReloadStore.WriteValue(path, next);
                });
            }
            catch (RuntimeRuleRecoveryException) { throw; }
            catch (Exception cause) when (prepared)
            {
                // Readback of the whole target is required even if each write rolled back.
                // Leave Installing intact when ownership or rollback cannot be confirmed.
                try
                {
                    verifyRollback();
                    if (previous is null) RecordDetachedSelector(path, next);
                    else ReloadStore.WriteValue(path, previous);
                }
                catch (Exception error) { throw new RuntimeRuleRecoveryException([cause, error]); }
                throw;
            }
        }

        internal static RuntimeRuleReceipt? ReadRuntimeOwner(string path)
        {
            string? json = ReloadStore.ReadValue<string>(path + ".runtime.dpapi");
            if (json is null) return null;
            return JsonSerializer.Deserialize<RuntimeRuleReceipt>(json)
                ?? throw new InvalidDataException(L.RuntimeErrors.EmptyRecoveryRecord);
        }

        internal static void RecordRuntimeOwner(string path, RuntimeRuleReceipt receipt) =>
            ReloadStore.WriteValue(path + ".runtime.dpapi", JsonSerializer.Serialize(receipt));

        internal static bool PendingRecovery(GameIdentity reader, AdvancedTrial kind, string journal)
        {
            try
            {
                if (kind == AdvancedTrial.Extension)
                {
                    var owner = ReloadStore.ReadValue<SelectorOwner>(journal + ".selector.dpapi");
                    if (owner is null || !owner.Owns(reader)) return false;
                    owner.RequireValid();
                    return owner.Phase != SelectorPhase.Detached;
                }
                if (kind != AdvancedTrial.Runtime || !File.Exists(journal + ".runtime.dpapi")) return false;
                return ReadRuntimeOwner(journal) is { } receipt && receipt.Owns(reader) &&
                    receipt.ExpectedFor(reader) != RuntimeRuleSettings.Original;
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // Leave the explicit check available so the user can see the reason.
                // RestoreOwned always reads and validates the journal again before a write.
                return true;
            }
        }

        // The temporary identity never escapes. No code path can use a journal
        // to enable a feature, install a selector, or apply a non-original mode.
        internal static void RestoreOwned(GameIdentity reader, CompatibilityReview review, GameLayout layout,
            AdvancedTrial kind, string journal)
        {
            if (kind is not (AdvancedTrial.Runtime or AdvancedTrial.Extension) || !reader.ReadOnly ||
                !ReloadRecord.Supports(reader) || review.Scope.Reader != reader || review.Scope.InspectionOnly ||
                FindGame() != reader || !layout.SameStorage(ReadCurrentLayout(reader)) ||
                ReadPace(reader, layout) != GamePace.Paused)
                throw new InvalidOperationException(L.Errors.StateMoved);
            review.Scope.Require(reader, layout, RequirePlayingSession(reader));
            var recovery = new AdvancedPermit(reader.ForData(review), kind) { Restoring = true };
            try
            {
                var id = recovery.Identity;
                if (kind == AdvancedTrial.Runtime)
                    ApplyRuntimeRules(id, RuntimeRuleSettings.Original, journal, false);
                else
                    ApplyNovemberAiExtensions(id, layout, LoadProfiledAi(id).Trees, AiBuildProfile.NovemberStock,
                        AiExtensionSettings.Default, journal + ".selector.dpapi");
            }
            finally { recovery.Revoke(); }
        }
    }
}
#endif
