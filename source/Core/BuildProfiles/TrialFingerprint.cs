using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace San14Tenkazu;

internal interface ITrialReceipt
{
    string ExeHash { get; }
    string Contract { get; }
    DateTime CheckedUtc { get; }
    TrialFingerprint? Fingerprint { get; }
    bool ValidFor(GameIdentity reader, AdvancedTrial kind);
}

// Legacy, unstamped receipts never cross executable boundaries. Every new
// trial and every live permit, including a legacy recheck, needs a fresh stamp.
internal sealed record TrialFingerprint(int Version, string Source, AdvancedTrial Kind, string Rules,
    string Layout, string Code)
{
    internal static bool Hash(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');
    internal static bool Current(GameIdentity reader, AdvancedTrial kind, AdvancedReview report) =>
        !report.FingerprintFailures.ContainsKey(kind) && report.Fingerprints.GetValueOrDefault(kind) is { } stamp &&
        stamp.Valid(reader.ExeHash, kind, stamp.Rules);
    internal bool Valid(string source, AdvancedTrial kind, string contract) =>
        Version == 1 && Source == source && Hash(source) && Kind == kind && Rules == contract &&
        Hash(Rules) && Hash(Layout) && Hash(Code) && (GameBuildProfiles.Registered(source) is not { } edition ||
            edition.Native == GameBuildProfiles.NovemberNative);

    // A live measurement belongs to the current executable. The immutable
    // original keeps the build that actually passed the trial.
    internal bool MatchesLive(GameIdentity reader, AdvancedTrial kind, TrialFingerprint? measured) =>
        Valid(Source, kind, Rules) && measured is not null && measured.Source == reader.ExeHash &&
        (this with { Source = reader.ExeHash }) == measured;

    internal static TrialFingerprint? Stable(AdvancedTrial kind, AdvancedReview first, AdvancedReview last)
    {
        var stamp = first.Fingerprints.GetValueOrDefault(kind);
        return stamp is not null && last.Fingerprints.GetValueOrDefault(kind) == stamp &&
            AdvancedTrialPolicy.SameEvidence(first, last, kind) ? stamp : null;
    }

    internal static TransferDecision Compare(GameIdentity current, AdvancedTrial kind, string source, string contract,
        TrialFingerprint? prior, AdvancedReview report)
    {
        if (!current.ReadOnly || !ReloadRecord.Supports(current) || source == current.ExeHash ||
            prior is null || !prior.Valid(source, kind, contract)) return TransferDecision.Missing;
        if (report.FingerprintFailures.ContainsKey(kind) || !report.Fingerprints.TryGetValue(kind, out var actual))
            return report.Checks.Any(row => AdvancedTrialPolicy.Includes(kind, row) && row.State == AdvancedState.Different)
                ? TransferDecision.Code : TransferDecision.Missing;
        if (prior.Layout != actual.Layout) return TransferDecision.Layout;
        if (prior.Rules != actual.Rules) return TransferDecision.Rules;
        if (prior.Code != actual.Code) return TransferDecision.Code;
        return actual.Valid(current.ExeHash, kind, contract) && AdvancedTrialPolicy.Ready(report, kind)
            ? TransferDecision.Matched : TransferDecision.Missing;
    }
}

internal enum TransferDecision { Missing, Layout, Rules, Code, Matched }
internal enum FingerprintFailure { Unavailable, Unstable }
internal sealed class UnstableTrialCodeException() : IOException("Trial code changed between reads.");

internal static partial class GameMemory
{
#if LOCAL_DEVELOPER
    private static TrialImage OpenTrialImage(GameIdentity reader, IntPtr handle,
        RuntimeRuleSettings? owned = null, ulong allocation = 0)
    {
        var runtime = owned is null ? null : RuntimeRuleBuildProfile.ForReview(CompatibilityReview.ReaderEdition(reader)!);
        byte[] Read(ulong rva, int length)
        {
            ulong at = checked(reader.ModuleBase + rva);
            RequireEditPage(handle, at, length, rva < GameNativeFactsNovember2026.Engine.ExecutableLimit ?
                PageExecuteRead : 0x02, reader.ModuleBase);
            var bytes = ReadBytes(handle, at, length);
            if (owned is not null) NormalizeOwnedRuntime(rva, bytes, runtime!, owned, allocation);
            return bytes;
        }
        var file = File.ReadAllBytes(ExecutablePath(reader) ?? throw new InvalidDataException("Missing executable."));
        return new TrialImage(reader, file, Read);
    }

    private static AdvancedReview WithFingerprints(AdvancedReview report, GameIdentity reader,
        IntPtr handle, CancellationToken token)
    {
        if (!ReloadRecord.Supports(reader)) return report;
        var image = new Lazy<TrialImage>(() => OpenTrialImage(reader, handle));
        return CollectFingerprints(report, kind => image.Value.Measure(kind, token), token);
    }
#endif

    internal static AdvancedReview CollectFingerprints(AdvancedReview report, Func<AdvancedTrial, TrialFingerprint> measure,
        CancellationToken token)
    {
        var stamps = ImmutableDictionary.CreateBuilder<AdvancedTrial, TrialFingerprint>();
        var failures = ImmutableDictionary.CreateBuilder<AdvancedTrial, FingerprintFailure>();
        foreach (var kind in Enum.GetValues<AdvancedTrial>())
        {
            token.ThrowIfCancellationRequested();
            if (!AdvancedTrialPolicy.Ready(report, kind)) continue;
            try { stamps.Add(kind, measure(kind)); }
            catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
            {
                failures.Add(kind, error is UnstableTrialCodeException ? FingerprintFailure.Unstable : FingerprintFailure.Unavailable);
                System.Diagnostics.Trace.TraceWarning($"Fingerprint unavailable for {kind}: {error.Message}");
            }
        }
        return report with { Fingerprints = stamps.ToImmutable(), FingerprintFailures = failures.ToImmutable() };
    }

    // Called only after ownership, full live mode and trait allocation checks.
    // Never mask a byte unless it exactly matches this process's owned patch.
    internal static void NormalizeOwnedRuntime(ulong rva, byte[] bytes, RuntimeRuleBuildProfile profile,
        RuntimeRuleSettings owned, ulong allocation)
    {
        if (!RuntimeRulePatches.Normalize(rva, bytes, profile, owned))
            throw new InvalidDataException(L.Connection.EditCodeChanged);
        if (!owned.TraitList9) return;
        ulong site = profile.Traits.Site;
        int size = RuntimeTraitList.Original.Length;
        ulong start = Math.Max(rva, site), end = Math.Min(checked(rva + (ulong)bytes.Length), site + (ulong)size);
        if (start >= end) return;
        int offset = (int)(start - site), length = (int)(end - start);
        var span = bytes.AsSpan((int)(start - rva), length);
        if (allocation == 0 || !span.SequenceEqual(RuntimeTraitList.Jump(allocation).AsSpan(offset, length)))
            throw new InvalidDataException(L.RuntimeErrors.TraitOwnershipChanged);
        RuntimeTraitList.Original.AsSpan(offset, length).CopyTo(span);
    }

    // The disk image identifies the executable, RTTI slots and exception directory.
    // Function bytes come from the loaded image. Never compare disk .text to live code.
    internal sealed class TrialImage
    {
        private readonly (int Begin, int End)[] functions;
        private readonly int start, end, dataStart, dataEnd;
        private readonly string layout;
        private readonly GameIdentity reader;
        private readonly GameEdition edition;
        private readonly Func<ulong, int, byte[]> read;

        private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
        private static void Require(bool value)
        {
            if (!value) throw new InvalidDataException("Incomplete compatibility fingerprint.");
        }

        internal TrialImage(GameIdentity reader, byte[] file, Func<ulong, int, byte[]> read)
        {
            Require(ReloadRecord.Supports(reader) && Digest(file) == reader.ExeHash);
            this.reader = reader;
            this.read = read;
            edition = (reader.Edition ?? CompatibilityReview.ReaderEdition(reader))!;
            using var pe = new PEReader(new MemoryStream(file, writable: false));
            var headers = pe.PEHeaders;
            var image = headers.PEHeader ?? throw new InvalidDataException("Missing executable header.");
            Require(headers.CoffHeader.Machine == Machine.Amd64 && image.Magic == PEMagic.PE32Plus);
            var text = headers.SectionHeaders.Single(s => s.Name == ".text");
            start = text.VirtualAddress;
            end = checked(start + text.VirtualSize);
            Require(start > 0 && end > start && end <= image.SizeOfImage &&
                text.SectionCharacteristics.HasFlag(SectionCharacteristics.MemExecute));
            var constants = headers.SectionHeaders.Single(s => s.Name == ".rdata");
            dataStart = constants.VirtualAddress;
            dataEnd = checked(dataStart + constants.VirtualSize);
            Require(dataStart == (int)GameNativeFactsNovember2026.Engine.ExecutableLimit &&
                dataStart >= end && dataEnd <= image.SizeOfImage);
            var directory = image.ExceptionTableDirectory;
            Require(directory.Size is > 0 and <= 4 * 1024 * 1024 && directory.Size % 12 == 0);
            var entries = pe.GetSectionData(directory.RelativeVirtualAddress).GetReader(0, directory.Size);
            functions = new (int, int)[directory.Size / 12];
            int previous = 0;
            for (int i = 0; i < functions.Length; i++)
            {
                int begin = entries.ReadInt32(), limit = entries.ReadInt32();
                int unwind = entries.ReadInt32();
                Require(begin >= previous && limit > begin && limit <= image.SizeOfImage &&
                    unwind > 0 && unwind < image.SizeOfImage);
                functions[i] = (begin, limit);
                previous = limit;
            }
            var types = reader.Classes;
            ulong[] classes = [types.City, types.County, types.Officer, types.Tile, types.Building, types.Force,
                types.Corps, types.Unit, types.World, types.Gate, types.Kingdom, types.Item];
            var tables = new List<object>();
            foreach (var address in classes)
            {
                int rva = checked((int)(address - reader.ModuleBase));
                Require(rva >= 8 && rva < image.SizeOfImage);
                var table = pe.GetSectionData(rva - 8).GetContent(0, 40);
                Require(table.Length == 40);
                tables.Add(new { rva, bytes = Convert.ToHexString(table.AsSpan()) });
            }
            var fields = typeof(GameBuildFacts.Memory).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
                .Where(f => f.IsLiteral && f.Name != nameof(GameBuildFacts.Memory.BasePointerRva))
                .OrderBy(f => f.Name, StringComparer.Ordinal)
                .Select(f => new { f.Name, type = f.FieldType.Name, value = f.GetRawConstantValue() });
            layout = Digest(JsonSerializer.SerializeToUtf8Bytes(new
            {
                edition.Native.LayoutId, edition.Native.WorldPointerRva, edition.Session, tables, fields,
                headers.CoffHeader.Machine, image.ImageBase
            }));
        }

        // Include the containing x64 runtime function, even when a guard only
        // covers part of it. Leaf routines without unwind data share the gap
        // between two entries. Reject ambiguous or oversized extents.
        private (int Start, int Length) Region(ulong rva, int length)
        {
            int from = checked((int)rva), to = checked(from + length);
            Require(length > 0 && from >= start && to <= end);
            int Find(int address)
            {
                int lo = 0, hi = functions.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi) / 2;
                    if (functions[mid].End <= address) lo = mid + 1;
                    else hi = mid;
                }
                return lo;
            }
            int a = Find(from), b = Find(to - 1);
            int lower = a < functions.Length && functions[a].Begin <= from ? functions[a].Begin
                : a == 0 ? start : functions[a - 1].End;
            int upper = b == functions.Length ? end :
                functions[b].Begin < to ? functions[b].End : functions[b].Begin;
            Require(lower >= start && lower <= from && upper >= to && upper <= end && upper - lower <= 1024 * 1024);
            return (lower, upper - lower);
        }

        internal TrialFingerprint Measure(AdvancedTrial kind, CancellationToken token = default)
        {
            var targets = new SortedSet<(int Start, int Length)>();
            void Include(ulong rva, int size) => targets.Add(Region(rva, size));
            void Data(GameDataGuard guard)
            {
                foreach (var g in guard.RequiredCode) Include(g.Rva, g.Length);
            }
            var build = edition.Native;
            Include(edition.Session.Getter, edition.Session.GetterCode.Length);
            Include(edition.Session.Contains, GameSessionReader.ContainsCode.Length);
            var command = AdvancedTrialPolicy.ReloadCommand(kind);
            if (command.HasValue || kind is AdvancedTrial.Camera or AdvancedTrial.Calendar)
            {
                if (kind == AdvancedTrial.Camera) Include(NovemberCamera.Function, NovemberCamera.Length);
                else
                {
                    var profile = GameCommandProfile.ForReview(edition);
                    bool Function(ulong key, byte[]? _)
                    {
                        var f = profile.Target(key);
                        Include(f.Rva, f.Length);
                        return true;
                    }
                    Require(CheckCommandBindings(command ?? GameCommand.Calendar, Function, key => profile.Global(key) != 0, false));
                    foreach (var field in edition.Data!.Fields.Where(p => ReloadField(kind, p.Key))) Data(field.Value);
                }
                if (kind != AdvancedTrial.Calendar)
                    Include(build.UpdateRva, build.EnvironmentTargets.Single(t => t.Rva == build.UpdateRva).Size);
            }
            else if (kind is AdvancedTrial.Ai or AdvancedTrial.Extension)
            {
                foreach (var g in NovemberAiCode) Data(g);
                if (kind == AdvancedTrial.Extension)
                {
                    foreach (var (rva, hex) in NovemberAiExtensionCode) Include(rva, hex.Length / 2);
                    foreach (ulong entry in NovemberSelectorEntries) Include(entry, 1);
                }
            }
            else if (kind == AdvancedTrial.Runtime)
            {
                var runtime = RuntimeRuleBuildProfile.ForReview(edition);
                foreach (var patch in runtime.Patches)
                {
                    // The runtime profile also owns a read-only constant array and
                    // an explicitly guarded slot in the mapped executable padding.
                    if (patch.GuardRva >= end)
                    {
                        int low = checked((int)Math.Min(patch.GuardRva, patch.CodeStart));
                        int high = checked((int)Math.Max((long)patch.GuardRva + patch.Guard.Length / 2, patch.CodeEnd));
                        Require(low >= end && high > low && high <= (low < dataStart ? dataStart : dataEnd));
                        targets.Add((low, high - low));
                    }
                    else
                    {
                        Include(patch.GuardRva, patch.Guard.Length / 2);
                        Include(patch.CodeStart, checked((int)(patch.CodeEnd - patch.CodeStart)));
                    }
                }
                var list = runtime.Traits;
                Include(list.CodeStart, checked((int)(list.CodeEnd - list.CodeStart)));
                foreach (var address in new[] { list.AlternateValue, list.Value, list.Name, list.Sort }) Include(address, 1);
                foreach (var g in edition.Data!.AbilityTable!.Guards) Data(g);
            }
            else
            {
                Require(AdvancedTrialPolicy.IsVisual(kind));
                foreach (var t in build.SeasonTargets) Include(t.Rva, t.Size);
                if (kind != AdvancedTrial.Season)
                    foreach (var t in build.EnvironmentTargets) Include(t.Rva, t.Size);
            }
            string MeasureCode()
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                foreach (var (rva, size) in targets)
                {
                    token.ThrowIfCancellationRequested();
                    var bytes = read((ulong)rva, size);
                    Require(bytes.Length == size);
                    hash.AppendData(BitConverter.GetBytes(rva));
                    hash.AppendData(BitConverter.GetBytes(size));
                    hash.AppendData(bytes);
                }
                return Convert.ToHexString(hash.GetHashAndReset());
            }
            var code = MeasureCode();
            if (code != MeasureCode()) throw new UnstableTrialCodeException();
            var contract = command.HasValue ? ReloadContract(reader, kind) : FeatureContract(reader, kind);
            var schema = edition.Data!.Fields.Keys.Where(field => ReloadField(kind, field))
                .Select(field => new { field.Record, field.Offset, field.Kind, field.Min, field.Max })
                .OrderBy(field => field.Record).ThenBy(field => field.Offset).ThenBy(field => field.Kind)
                .ThenBy(field => field.Min).ThenBy(field => field.Max);
            var structure = Digest(JsonSerializer.SerializeToUtf8Bytes(new { layout, schema }));
            return new(1, reader.ExeHash, kind, contract, structure, code);
        }
    }
}
