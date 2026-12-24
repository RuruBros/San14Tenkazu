using System.Security.Cryptography;
using System.Text.Json;

namespace San14Tenkazu;

// A receipt is a description of a previous trial, never a process identity,
// permission, target, or restore point. Only the local issuer reads protected files.
internal sealed record ReloadRecord(int Format, string ExeHash, string Command, string Contract,
    int Reads, DateTime CheckedUtc, bool Executed, bool Restored) : ITrialReceipt
{
    public TrialFingerprint? Fingerprint { get; init; }
    private const int Version = 2;

    internal static bool Supports(GameIdentity reader) =>
        reader.ExeHash is { Length: 64 } hash && hash.All(Uri.IsHexDigit) &&
        reader.Permit is null && reader.DataProfile?.Scope is null &&
        (reader.Edition ?? CompatibilityReview.ReaderEdition(reader))?.Native == GameBuildProfiles.NovemberNative;

    internal static ReloadRecord Create(GameIdentity reader, ReloadEvidence proof)
    {
        if (!Supports(reader) || proof.Imported(reader) || AdvancedTrialPolicy.ReloadCommand(proof.Kind) is null ||
            !AdvancedTrialPolicy.Ready(new(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026,
                proof.CheckedUtc, [proof.Check]), proof.Kind))
            throw new InvalidDataException(L.Compatibility.Unavailable);
        var contract = GameMemory.ReloadContract(reader, proof.Kind);
        if (proof.Fingerprint is not { } stamp || !stamp.Valid(reader.ExeHash, proof.Kind, contract))
            throw new InvalidDataException(L.Compatibility.Unavailable);
        return new(Version, reader.ExeHash, proof.Kind.ToString(), contract,
            proof.Check.Reads, proof.CheckedUtc, true, true) { Fingerprint = stamp };
    }

    internal bool Matches(GameIdentity reader, AdvancedTrial kind) =>
        reader.ExeHash == ExeHash && ValidFor(reader, kind);

    public bool ValidFor(GameIdentity reader, AdvancedTrial kind) =>
        Format is 1 or Version && Supports(reader) &&
        (Fingerprint is null ? Format == 1 : Fingerprint.Valid(ExeHash, kind, Contract)) &&
        AdvancedTrialPolicy.ReloadCommand(kind).HasValue && Command == kind.ToString() &&
        Executed && Restored && Reads > 0 && CheckedUtc.Kind == DateTimeKind.Utc &&
        CheckedUtc > DateTime.UnixEpoch && CheckedUtc <= DateTime.UtcNow &&
        Contract == GameMemory.ReloadContract(reader, kind);

    // Only a freshly matched row supplies the new process's absolute evidence.
    // Later checks in this process retain the original SameEvidence requirement.
    internal ReloadEvidence? Rebind(GameIdentity reader, AdvancedTrial kind, AdvancedReview live)
    {
        if (!Matches(reader, kind) || !TrialFingerprint.Current(reader, kind, live) ||
            live.Fingerprints[kind].Rules != Contract || Fingerprint is { } stamp &&
            !stamp.MatchesLive(reader, kind, live.Fingerprints.GetValueOrDefault(kind))) return null;
        return BindCurrent(kind, live);
    }

    internal ReloadEvidence? RebindPrevious(GameIdentity reader, AdvancedTrial kind, AdvancedReview live)
    {
        if (!ValidFor(reader, kind) || TrialFingerprint.Compare(reader, kind, ExeHash, Contract, Fingerprint, live)
            != TransferDecision.Matched) return null;
        return BindCurrent(kind, live);
    }

    private ReloadEvidence? BindCurrent(AdvancedTrial kind, AdvancedReview live)
    {
        if (!AdvancedTrialPolicy.Ready(live, kind)) return null;
        var current = live.Checks.Single(row => AdvancedTrialPolicy.Includes(kind, row));
        return current.Reads == Reads ? new(kind, CheckedUtc, current) { Fingerprint = Fingerprint ?? live.Fingerprints[kind] } : null;
    }
}

internal static partial class GameMemory
{
    private static bool ReloadField(AdvancedTrial kind, FieldDef field) => kind switch
    {
        AdvancedTrial.Alliance => ForceFields.IsAgreement(field),
        AdvancedTrial.OwnedItems => field == ItemFields.Owner || field == ItemFields.State || field == ItemFields.Place,
        AdvancedTrial.GiveBase => field == CityFields.Gold || field == CityFields.Food || field == CityFields.Troops ||
            field == CityFields.Wounded || field == CityFields.Durability,
        _ => false
    };

    // The probe verifies each full target hash, the frame slot, indirect calls
    // and live globals twice. Only relative bindings and pinned hashes survive
    // process relocation. Never include heap pointers or playable world data.
    internal static string ReloadContract(GameIdentity reader, AdvancedTrial kind)
    {
        if (!ReloadRecord.Supports(reader) || AdvancedTrialPolicy.ReloadCommand(kind) is not { } command)
            throw new InvalidDataException(L.Compatibility.Unavailable);
        var edition = (reader.Edition ?? CompatibilityReview.ReaderEdition(reader))!;
        var profile = GameCommandProfile.ForReview(edition);
        var build = edition.Native;
        var frame = build.EnvironmentTargets.Single(t => t.Rva == build.UpdateRva);
        var functions = new List<object>();
        var globals = new List<object>();
        bool Function(ulong key, byte[]? _)
        {
            var target = profile.Target(key);
            functions.Add(new { key, target.Rva, target.Length, target.Sha256, target.Start });
            return true;
        }
        bool Global(ulong key)
        {
            globals.Add(new { key, rva = profile.Global(key) });
            return true;
        }
        if (!CheckCommandBindings(command, Function, Global, false) || functions.Count == 0)
            throw new InvalidDataException(L.Compatibility.Unavailable);

        var guards = edition.Data!.Fields.Where(p => ReloadField(kind, p.Key))
            .SelectMany(p => p.Value.RequiredCode).Select(g => new { g.Rva, g.Length, g.Sha256 })
            .Distinct().OrderBy(g => g.Rva).ThenBy(g => g.Length).ThenBy(g => g.Sha256, StringComparer.Ordinal);
        var types = reader.Classes;
        ulong Relative(ulong address) => address == 0 ? 0 : checked(address - reader.ModuleBase);
        var classes = new[] { types.World, types.City, types.Officer, types.Force, types.Corps, types.Building,
            types.County, types.Tile, types.Unit, types.Gate, types.Kingdom, types.Item }.Select(Relative);
        // Bump the affected rule when changing a command's plan, outcome or
        // recovery checks. Shared format/layout changes invalidate all records.
        string rule = kind switch
        {
            AdvancedTrial.OwnedItems => "owned-items/1",
            AdvancedTrial.Alliance => "alliance/1",
            AdvancedTrial.GiveBase => "give-base/2",
            AdvancedTrial.Captivity => "captivity/3",
            AdvancedTrial.Transfer => "transfer/3",
            AdvancedTrial.Revival => "revival/1",
            AdvancedTrial.Independence => "independence/1",
            AdvancedTrial.Surrender => "surrender/4",
            AdvancedTrial.Demo => "demo/1",
            _ => throw new InvalidDataException(L.Compatibility.Unavailable)
        };
        var contract = new
        {
            rule, shared = "reload/1", build.Id, build.LayoutId, build.WorldPointerRva,
            build.UpdateSlotRva, frame.Rva, frame.Size, frame.Hash, edition.Session, classes, functions, globals, guards
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(contract)));
    }
}
