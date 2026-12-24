using System.Security.Cryptography;
using System.Text.Json;
using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu;

// Portable trial evidence contains no game or device handles. The old pixel
// comparison is historical evidence, never a claim about today's screen.
internal sealed record FeatureRecord(int Version, string ExeHash, string Trial, string Contract,
    DateTime CheckedUtc, int Completed, bool Executed, bool Restored, string ReadShape,
    string? Resources, VisualEvidence.Metrics? Screen) : ITrialReceipt
{
    public TrialFingerprint? Fingerprint { get; init; }

    internal static readonly System.Collections.Immutable.ImmutableArray<AdvancedTrial> Kinds =
        [AdvancedTrial.Ai, AdvancedTrial.Extension, AdvancedTrial.Runtime, AdvancedTrial.Calendar,
         AdvancedTrial.Camera, AdvancedTrial.Season, AdvancedTrial.Rain, AdvancedTrial.Snow];

    internal static string ResourceHash(byte[] materials, byte[] scene)
    {
        if (materials.Length == 0 || scene.Length == 0) throw new InvalidDataException("Empty renderer resources.");
        return Convert.ToHexString(SHA256.HashData([.. SHA256.HashData(materials), .. SHA256.HashData(scene)]));
    }

    private static string Shape(AdvancedReview report, AdvancedTrial kind) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(report.Checks
            .Where(row => AdvancedTrialPolicy.Includes(kind, row)).OrderBy(row => row.Feature)
            .Select(row => new { row.Feature, row.Extension, row.Command, row.Reads, row.Verification.Isolation }))));

    internal static FeatureRecord Create(GameIdentity reader, AdvancedTrial kind, AdvancedReview report, int completed,
        string? resources = null, VisualEvidence.Metrics? screen = null)
    {
        if (!Kinds.Contains(kind) || !AdvancedTrialPolicy.Ready(report, kind) || !TrialFingerprint.Current(reader, kind, report))
            throw new InvalidDataException(L.Compatibility.Unavailable);
        var record = new FeatureRecord(2, reader.ExeHash, kind.ToString(), GameMemory.FeatureContract(reader, kind),
            DateTime.UtcNow, completed, true, true, Shape(report, kind), resources, screen) { Fingerprint = report.Fingerprints[kind] };
        if (!record.Matches(reader, kind)) throw new InvalidDataException(L.Compatibility.Unavailable);
        return record;
    }

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);

    internal bool Matches(GameIdentity reader, AdvancedTrial kind) => ExeHash == reader.ExeHash && ValidFor(reader, kind);

    public bool ValidFor(GameIdentity reader, AdvancedTrial kind)
    {
        if (Version is not (1 or 2) || !Kinds.Contains(kind) || !ReloadRecord.Supports(reader) ||
            (Fingerprint is null ? Version != 1 : !Fingerprint.Valid(ExeHash, kind, Contract)) ||
            Trial != kind.ToString() || !Executed || !Restored || Completed != AdvancedTrialPolicy.Expected(kind) ||
            CheckedUtc.Kind != DateTimeKind.Utc || CheckedUtc <= DateTime.UnixEpoch || CheckedUtc > DateTime.UtcNow ||
            !Digest(ReadShape) || Contract != GameMemory.FeatureContract(reader, kind)) return false;
        if (!AdvancedTrialPolicy.IsVisual(kind)) return Resources is null && Screen is null;
        const int pixels = VisualEvidence.Width * VisualEvidence.Height;
        return Digest(Resources) && Screen is { Passed: true, Samples: pixels, Stable: >= 0 and <= pixels,
            Changed: > 0 and < pixels / 2, Residual: >= 0 and <= pixels / 1000, Regions: >= 4 and <= 12 } metrics &&
            metrics.Stable + metrics.Residual <= pixels && metrics.Stable * 100 >= pixels * 95 &&
            metrics.Changed >= Math.Max(pixels / 200, 8 * metrics.Residual);
    }

    internal bool CanRestore(GameIdentity reader, GameLayout layout, GameSnapshot snapshot, CompatibilityReview? review,
        AdvancedTrial kind, AdvancedReview first, AdvancedReview last, string? resources)
    {
        return Matches(reader, kind) && CurrentEvidence(reader, layout, snapshot, review, kind, first, last, resources);
    }

    internal bool CanRestorePrevious(GameIdentity reader, GameLayout layout, GameSnapshot snapshot,
        CompatibilityReview? review, AdvancedTrial kind, AdvancedReview first, AdvancedReview last, string? resources) =>
        ValidFor(reader, kind) &&
        TrialFingerprint.Compare(reader, kind, ExeHash, Contract, Fingerprint, first) == TransferDecision.Matched &&
        TrialFingerprint.Compare(reader, kind, ExeHash, Contract, Fingerprint, last) == TransferDecision.Matched &&
        CurrentEvidence(reader, layout, snapshot, review, kind, first, last, resources);

    private bool CurrentEvidence(GameIdentity reader, GameLayout layout, GameSnapshot snapshot, CompatibilityReview? review,
        AdvancedTrial kind, AdvancedReview first, AdvancedReview last, string? resources)
    {
        if (Resources != resources || !AdvancedTrialPolicy.SameEvidence(first, last, kind) ||
            !TrialFingerprint.Current(reader, kind, last) || last.Fingerprints[kind].Rules != Contract ||
            Fingerprint is { } stamp && !stamp.MatchesLive(reader, kind, last.Fingerprints.GetValueOrDefault(kind)) ||
            ReadShape != Shape(last, kind) || snapshot is not { Pace: GamePace.Paused, Date: not null,
                ActivePlayer: not null, Hour: >= 0 and <= 23 } || CommandWorld.Play(snapshot) == 0 ||
            kind == AdvancedTrial.Runtime && (!snapshot.OriginalAbilityTableVerified ||
                snapshot.RuntimeRules is { } rules && rules != RuntimeRuleSettings.Original)) return false;
        return reader.ReadOnly
            ? review is not null && AdvancedTrialPolicy.Candidate(review, reader, layout, snapshot, last, kind)
            : review is null && reader.Edition?.Native == GameBuildProfiles.NovemberNative;
    }
}

internal static partial class GameMemory
{
    // Only hashes and relative bindings are portable. Changing an execution or
    // recovery rule requires a new revision for the affected trial.
    internal static string FeatureContract(GameIdentity reader, AdvancedTrial kind)
    {
        if (!ReloadRecord.Supports(reader) || !FeatureRecord.Kinds.Contains(kind))
            throw new InvalidDataException(L.Compatibility.Unavailable);
        var edition = (reader.Edition ?? CompatibilityReview.ReaderEdition(reader))!;
        var build = edition.Native;
        static string Embedded(string name)
        {
            using var source = typeof(GameMemory).Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidDataException("Missing feature profile.");
            return Convert.ToHexString(SHA256.HashData(source));
        }
        object Ai(bool extension) => new
        {
            rule = extension ? "selector/2" : "ai/1", AiBuildProfile.NovemberStock, AiBuildProfile.NovemberManager,
            guide = Embedded("Ai.November2026.json"),
            functions = NovemberAiCode.Select(g => new { g.Rva, g.Length, g.Sha256 }),
            selector = extension ? NovemberSelectorTable : 0UL,
            guards = extension ? NovemberAiExtensionCode.Select(g => new { g.Rva, g.Hex }) : null
        };
        object ClockCode(ulong key)
        {
            var target = GameCommandProfile.ForReview(edition).Target(key);
            return new { key, target.Rva, target.Length, target.Sha256 };
        }
        var frame = build.EnvironmentTargets.Single(t => t.Rva == build.UpdateRva);
        var dispatch = new { build.UpdateSlotRva, frame.Rva, frame.Size, frame.Hash, build.SceneManagerRva, build.SceneDriverClassRva };
        object Visual(bool weather) => new
        {
            rule = kind switch { AdvancedTrial.Season => "season/1", AdvancedTrial.Rain => "rain/1", _ => "snow/1" },
            dispatch, season = SeasonNativeBundle.DllHashFor(build),
            renderer = build.SeasonTargets.Select(g => new { g.Rva, g.Size, g.Hash }),
            environment = weather ? EnvironmentNativeBundle.DllHashFor(build) : null,
            weatherCode = weather ? build.EnvironmentTargets.Select(g => new { g.Rva, g.Size, g.Hash }) : null,
            VisualEvidence.Width, VisualEvidence.Height, effect = VisualEvidence.Effect(kind)
        };
        object dependencies = kind switch
        {
            AdvancedTrial.Ai => Ai(false),
            AdvancedTrial.Extension => Ai(true),
            AdvancedTrial.Runtime => new
            {
                rule = "runtime/2", profile = Embedded("RuntimeRules.November2026.json"),
                modes = RuntimeVerificationModes(), curve = edition.Data!.AbilityTable!.Guards
                    .SelectMany(g => g.RequiredCode).Select(g => new { g.Rva, g.Length, g.Sha256 })
            },
            AdvancedTrial.Calendar => new { rule = "clock/1", CalendarEdits.DateOffset, first = ClockCode(0x333480), second = ClockCode(0x31CBA0) },
            AdvancedTrial.Camera => new { rule = "camera/1", dispatch, NovemberCamera, CameraFlight, MainCamera, MainCameraHeld, OtherCamera },
            _ => Visual(kind != AdvancedTrial.Season)
        };
        var types = reader.Classes;
        var classes = new[] { types.City, types.County, types.Officer, types.Tile, types.Building, types.Force,
            types.Corps, types.Unit, types.World, types.Gate, types.Kingdom, types.Item }
            .Select(address => address == 0 ? 0 : checked(address - reader.ModuleBase));
        var contract = new { shared = "advanced/1", build.Id, build.LayoutId, build.WorldPointerRva,
            edition.Session, classes, dependencies, count = AdvancedTrialPolicy.Expected(kind) };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(contract)));
    }
}
