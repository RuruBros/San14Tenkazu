using System.Collections.Immutable;
using System.Security.Cryptography;

namespace San14Tenkazu;

// This report never participates in capability selection or authorization.
internal enum AdvancedState { Matched, Different, Unavailable, Changed }
internal sealed record AdvancedCheck(GameFeature Feature, GameCommand? Command, bool Extension,
    AdvancedState State, string Evidence, int Reads, string? Failure)
{
    public AdvancedVerification Verification { get; init; } = new(AdvancedAccess.Blocked, IsolationResult.Unsupported,
        LiveCheckState.NotRun, LiveCheckState.NotRun);
}
internal sealed record AdvancedReview(string ReferenceId, BuildAdapter Adapter, DateTime CheckedUtc, AdvancedCheck[] Checks)
{
    internal ImmutableDictionary<AdvancedTrial, TrialFingerprint> Fingerprints { get; init; }
        = ImmutableDictionary<AdvancedTrial, TrialFingerprint>.Empty;
    internal ImmutableDictionary<AdvancedTrial, FingerprintFailure> FingerprintFailures { get; init; }
        = ImmutableDictionary<AdvancedTrial, FingerprintFailure>.Empty;
    internal bool ExecutionTested => Checks.Any(c => c.Verification.LiveExecution != LiveCheckState.NotRun);

    internal AdvancedReview Observe(Func<AdvancedCheck, bool> matches, LiveCheckState execution, LiveCheckState recovery,
        AdvancedTrial? authorized = null) => this with
    {
        Checks = Checks.Select(c => !matches(c) ? c : c with
        {
            Verification = c.Verification with
            {
                LiveExecution = execution, LiveRecovery = recovery,
                Access = c.Verification.Access == AdvancedAccess.RegisteredChecks ? AdvancedAccess.RegisteredChecks :
                    authorized is { } kind && AdvancedTrialPolicy.Includes(kind, c) && AdvancedTrialPolicy.Ready(this, kind) &&
                    execution == LiveCheckState.Passed && recovery == LiveCheckState.Passed &&
                    c.State == AdvancedState.Matched && !AdvancedTrialPolicy.IsVisual(kind) &&
                    (kind == AdvancedTrial.Camera || AdvancedTrialPolicy.ReloadCommand(kind).HasValue ||
                        c.Verification.Isolation.State == IsolationState.Restored)
                        ? AdvancedAccess.SessionChecks : AdvancedAccess.Blocked
            }
        }).ToArray()
    };
}

internal static partial class GameMemory
{
    internal static AdvancedReview ReviewAdvanced(GameIdentity reader, GameLayout layout, ulong session, CancellationToken token)
    {
        void Confirm()
        {
            token.ThrowIfCancellationRequested();
            if (session == 0 || FindGame() != reader || !layout.SameStorage(ReadCurrentLayout(reader)) ||
                RequirePlayingSession(reader).Entries[2].Address != session || ReadPace(reader, layout) != GamePace.Paused)
                throw new InvalidOperationException(L.Errors.ProcessChanged);
        }

        Confirm();
        AdvancedReview result;
        IntPtr handle = OpenRead(reader.ProcessId);
        try
        {
            var samples = CollectAdvanced(reader, layout,
                (address, length) => ReadBytes(handle, address, length),
                (address, length, protection) => RequireEditPage(handle, address, length, protection, reader.ModuleBase),
                () => File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(ExecutablePath(reader)
                    ?? throw new InvalidOperationException(L.Errors.ProcessChanged))!, AiTreeFile.RelativePath)), token);
            result = samples.Finish();
#if LOCAL_DEVELOPER
            result = WithFingerprints(result, reader, handle, token);
#endif
        }
        finally { CloseHandle(handle); }

        Confirm();
        return result;
    }

    internal static AdvancedReview InspectAdvanced(GameIdentity reader, GameLayout layout,
        Func<ulong, int, byte[]> read, Action<ulong, int, uint> page, Func<byte[]> aiFile, CancellationToken token = default) =>
        CollectAdvanced(reader, layout, read, page, aiFile, token).Finish();

    private static IsolatedReview CollectAdvanced(GameIdentity reader, GameLayout layout,
        Func<ulong, int, byte[]> read, Action<ulong, int, uint> page, Func<byte[]> aiFile, CancellationToken token)
    {
        var reference = reader.Edition ?? CompatibilityReview.ReaderEdition(reader)
            ?? throw new InvalidDataException(L.Compatibility.Unavailable);
        var modules = GameModules.For(reference.Native) ?? throw new InvalidDataException(L.Compatibility.Unavailable);
        var replay = new IsolatedReview(reader, reference, layout, token);
        void Inspect(GameFeature feature, Action<AdvancedProbe> inspect, GameCommand? command = null, bool extension = false)
        {
            AdvancedCheck Sample(ReviewSample? capture)
            {
                token.ThrowIfCancellationRequested();
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var probe = new AdvancedProbe(reader, reference, modules, layout, read, page, aiFile, digest, token, capture);
                AdvancedCheck Result(AdvancedState state, string? failure = null) =>
                    new(feature, command, extension, state, Convert.ToHexString(digest.GetHashAndReset()), probe.Reads, failure);
                try
                {
                    inspect(probe);
                    return Result(AdvancedState.Matched);
                }
                catch (InvalidDataException) { return Result(AdvancedState.Different, probe.Stage); }
                catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                {
                    return Result(AdvancedState.Unavailable, $"{probe.Stage} ({error.GetType().Name})");
                }
            }
            var initial = ReviewSample.For(feature, command);
            var repeated = ReviewSample.For(feature, command);
            var first = Sample(initial);
            var second = Sample(repeated);
            replay.Add(first == second ? second : second with { State = AdvancedState.Changed, Failure = "Samples differ" },
                initial, repeated);
        }

        foreach (var command in Enum.GetValues<GameCommand>())
            Inspect(GameFeature.GameCalls, probe => probe.Command(command), command);
        Inspect(GameFeature.AiTrees, probe => probe.Ai(false));
        Inspect(GameFeature.AiTrees, probe => probe.Ai(true), extension: true);
        Inspect(GameFeature.RuntimeTraits, probe => probe.Patches(GameFeature.RuntimeTraits));
        Inspect(GameFeature.RuntimeAbilities, probe => probe.Patches(GameFeature.RuntimeAbilities));
        Inspect(GameFeature.TraitList, probe => probe.TraitList());
        Inspect(GameFeature.Seasons, probe => probe.Native(NativeModule.Season));
        Inspect(GameFeature.Environment, probe => probe.Native(NativeModule.Environment));
        token.ThrowIfCancellationRequested();
        return replay;
    }

    private sealed class AdvancedProbe(GameIdentity reader, GameEdition reference, GameModules modules,
        GameLayout layout, Func<ulong, int, byte[]> read, Action<ulong, int, uint> page, Func<byte[]> aiFile,
        IncrementalHash digest, CancellationToken token, ReviewSample? capture) : IRecordMemory
    {
        private bool November => modules.Adapter == BuildAdapter.November2026;
        private ulong Module => reader.ModuleBase;
        private GameBuildProfile Build => reference.Native;
        internal string Stage { get; private set; } = "Reference";
        internal int Reads { get; private set; }

        public byte[] Read(ulong address, int length)
        {
            token.ThrowIfCancellationRequested();
            if (address == 0 || length <= 0) throw new InvalidDataException();
            var bytes = read(address, length);
            if (bytes.Length != length) throw new EndOfStreamException();
            digest.AppendData(BitConverter.GetBytes(address));
            digest.AppendData(BitConverter.GetBytes(length));
            digest.AppendData(bytes);
            Reads++;
            capture?.Include(address, bytes);
            return bytes;
        }

        // Supplemental bytes are used only to replay complete records. Failure
        // to copy them must not alter the original two-sample inspection.
        private void Supplement(ulong address, int length)
        {
            if (capture is null || capture.Missing is not null) return;
            token.ThrowIfCancellationRequested();
            try
            {
                var bytes = read(address, length);
                if (bytes.Length != length) throw new EndOfStreamException();
                capture.Include(address, bytes);
            }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                capture.Missing = IsolationState.MissingInput;
            }
        }

        void IRecordMemory.Write(ulong address, byte[] data) => throw new NotSupportedException();

        private static void Match(bool valid)
        {
            if (!valid) throw new InvalidDataException();
        }

        private ulong Pointer(ulong address) => BitConverter.ToUInt64(Read(address, 8));

        private byte[] Code(ulong rva, int length)
        {
            Stage = $"Code RVA {rva:X}";
            ulong address = checked(Module + rva);
            page(address, length, PageExecuteRead);
            return Read(address, length);
        }

        private void Hash(ulong rva, int length, string expected) =>
            Match(Convert.ToHexString(SHA256.HashData(Code(rva, length))).Equals(expected, StringComparison.OrdinalIgnoreCase));

        private void Prefix(ulong rva, byte[] expected) => Match(Code(rva, expected.Length).SequenceEqual(expected));

        private void Frame()
        {
            Stage = "Frame slot";
            ulong slot = checked(Module + Build.UpdateSlotRva);
            if (November) page(slot, 8, 0x02);
            // A redirected slot requires runtime ownership checks, even if it belongs to this editor.
            if (Pointer(slot) != Module + Build.UpdateRva) throw new InvalidOperationException();
            if (!November) Prefix(Build.UpdateRva, AppUpdateStart);
            else
            {
                var (rva, size, hash) = Build.EnvironmentTargets.Single(t => t.Rva == Build.UpdateRva);
                Hash(rva, size, hash);
            }
        }

        internal void Command(GameCommand command)
        {
            Match(modules.Commands.Contains(command));
            if (command != GameCommand.Calendar) Frame();
            if (command == GameCommand.Camera)
            {
                if (November) Hash(NovemberCamera.Function, NovemberCamera.Length, NovemberCamera.CodeHash);
                else Prefix(CameraToTileRva, CameraToTileStart);
                Stage = "Camera vtable";
                Match(Pointer(Module + (November ? NovemberCamera.Keeper : CameraKeeperRva) + MainCamera)
                    == Module + (November ? NovemberCamera.Vtable : MainCameraVtableRva));
                return;
            }
            if (command == GameCommand.Calendar)
            {
                Stage = "World clock";
                CalendarEdits.Read(this, layout.Tables.State, layout.State, reader.Classes.World);
                if (!November) return;
            }

            var profile = November ? GameCommandProfile.ForReview(reference) : null;
            bool Function(ulong key, byte[]? start)
            {
                if (profile is not null)
                {
                    var target = profile.Target(key);
                    Match(target.Matches(Code(target.Rva, target.Length)));
                }
                else if (start is not null) Prefix(key, start);
                else if (key != 0x2341F0) return false;
                if (key == 0x2341F0)
                {
                    Stage = "Officer vtable";
                    Match(reader.Classes.Officer != 0 &&
                        Pointer(reader.Classes.Officer + 0x18) == Module + (profile?.Target(key).Rva ?? key));
                }
                return true;
            }
            bool Global(ulong key)
            {
                ulong address = checked(Module + (profile?.Global(key) ?? key));
                Stage = $"Global RVA {address - Module:X}";
                if (key == ListCountRva) return BitConverter.ToUInt32(Read(address, 4)) > 0;
                if (key == ListFirstsRva) return Pointer(address) != 0;
                if (key == NewForceEventSlotRva)
                {
                    ulong instance = Pointer(address);
                    return instance != 0 && Pointer(Pointer(instance)) == Module + (profile?.Target(NewForceEventRva).Rva ?? NewForceEventRva);
                }
                return key == 0x27D10E0 && new ulong[] { 8, 0x10, 0x18, 0x28, 0x40 }.All(offset => Pointer(address + offset) != 0);
            }
            Match(CheckCommandBindings(command, Function, Global, false));
        }

        internal void Native(NativeModule kind)
        {
            Stage = "Embedded bundle";
            Match(modules.Native.ContainsKey(kind));
            if (kind == NativeModule.Season) Seasons.SeasonNativeBundle.VerifyEmbedded(Build);
            else EnvironmentRules.EnvironmentNativeBundle.VerifyEmbedded(Build);
            var targets = kind == NativeModule.Season ? Build.SeasonTargets : Build.EnvironmentTargets;
            Match(!targets.IsDefaultOrEmpty);
            foreach (var (rva, size, hash) in targets) Hash(rva, size, hash);
        }

        private RuntimeRuleBuildProfile? Runtime => November ? RuntimeRuleBuildProfile.ForReview(reference) : null;

        internal bool Patches(GameFeature feature)
        {
            Stage = "Runtime guards";
            Match(modules.Patches.Contains(feature));
            var profile = Runtime;
            var sites = (profile?.Patches ?? RuntimeRulePatches.All).Where(p => feature == GameFeature.RuntimeTraits
                ? p.Traits != p.Before : p.Cap != p.Before || p.Growth != p.Before).ToArray();
            Match(sites.Length > 0);
            // A registered process can already have settings applied. Require one
            // consistent combination, including adjacent sites that share a guard.
            var candidates = (from traits in new[] { false, true }
                              from ability in Enum.GetValues<AbilityRuleMode>()
                              where reader.Edition is not null || !traits && ability == AbilityRuleMode.Original
                              select new RuntimeRuleSettings(traits, ability)).ToList();
            foreach (var site in sites)
            {
                Stage = $"Guard RVA {site.GuardRva:X}";
                var bytes = Read(Module + site.GuardRva, site.Guard.Length / 2);
                candidates.RemoveAll(s => !bytes.SequenceEqual(RuntimeRulePatches.Guard(site, s, profile)));
                Match(candidates.Count != 0);
            }
            return candidates.All(s => s.Traits9);
        }

        internal void TraitList()
        {
            Stage = "Trait list";
            Match(modules.Patches.Contains(GameFeature.TraitList));
            var profile = Runtime?.Traits;
            ulong active = RuntimeTraitList.Detect(Read, Module, profile);
            if (active == 0) RuntimeTraitList.VerifyOriginalTables(Read, Module, 0, profile);
            else Match(reader.Edition is not null && Patches(GameFeature.RuntimeTraits));
        }

        internal void Ai(bool extension)
        {
            Stage = "AI file";
            var file = aiFile();
            digest.AppendData(file);
            string stamp = AiTreeFile.Stamp(file);
            if (November) Match(stamp == AiBuildProfile.NovemberStock);
            var trees = AiTreeFile.Parse(file);
            if (November)
                foreach (var guard in NovemberAiCode) Hash(guard.Rva, guard.Length, guard.Sha256);
            Stage = "AI live trees";
            var live = AiMemory.Read(this, Module, trees, November ? AiBuildProfile.NovemberManager : AiMemory.ManagerPointerRva);
            if (extension)
            {
                Extension(trees, live);
                return;
            }

            Stage = "AI guide anchors";
            var slots = new Dictionary<AiSlot, int>();
            var values = AiBuildProfile.Values(AiBuildProfile.Pages(stamp, trees)).ToArray();
            var records = new HashSet<(ulong Address, int Length)>();
            foreach (var value in values)
            {
                if (AiEdits.FileRaw(trees, value) is not int original) throw new InvalidDataException();
                foreach (var slot in AiEdits.Slots(trees, value))
                {
                    int maximum = AiEdits.MaxRaw(original);
                    Match(slots.TryAdd(slot, maximum) || slots[slot] == maximum);
                    var tree = live[(int)slot.Tree];
                    var cell = AiMemory.Locate(this, tree.File.Nodes[slot.Node], tree.Nodes[slot.Node], slot.Param);
                    Read(checked(cell.Address + (ulong)cell.Offset), sizeof(int));
                    records.Add((cell.Address, cell.Length));
                }
            }
            Match(slots.Count > 0);
            foreach (var (address, length) in records) Supplement(address, length);
            capture!.Trees = trees;
            capture.Values = values;
            capture.Slots = slots;
        }

        private void Extension(AiTree[] trees, AiLiveTree[] live)
        {
            foreach (var (rva, hex) in November ? NovemberAiExtensionCode : AiExtensionCode)
                Prefix(rva, Convert.FromHexString(hex));
            Stage = "AI selector";
            ulong selector = AiExtensionNode(trees, live);
            ulong table = Module + (November ? NovemberSelectorTable : AiExtensionStub.OriginalVtableRva);
            if (Pointer(selector) != table) throw new InvalidOperationException();
            if (November)
            {
                var expected = NovemberAiTable(Module, 0);
                Match(Read(table - 8, expected.Length).SequenceEqual(expected));
            }
            else Supplement(table - 8, 0x108);
            capture!.Selector = selector;
            ulong Node(int tree, int index) => live[tree].Nodes[index];
            void Leaf(ulong node, ulong vtable, ulong entry)
            {
                ulong at = Pointer(node);
                Match(at != 0 && (!November || at == Module + vtable) && Pointer(at + 0x80) == Module + entry);
            }
            Leaf(Node(3, 102), 0x1347330, November ? 0x20040 : AiExtensionStub.RecoverRva);
            Leaf(Node(3, 8), 0x1347498, November ? 0x201C0 : AiExtensionStub.EvadeRva);
            Leaf(Node(2, 347), 0x134DEA0, November ? 0x61C90 : AiExtensionStub.RetreatRva);
            Match(Read(selector + 0x28, 12).SequenceEqual(new byte[] { 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0 }));
            foreach (ulong node in new[] { Node(3, 2), Node(3, 8), Node(2, 347) })
                Match(BitConverter.ToInt32(Read(node + 0x38, 4)) == 115104829);
        }
    }
}
