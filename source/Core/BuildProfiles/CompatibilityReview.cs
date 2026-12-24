using System.Collections.Immutable;

namespace San14Tenkazu;

// A decision is valid only for this running process, game session and storage.
// No decision is deserialized or used to register an edition.
internal sealed record CompatibilityScope(GameIdentity Reader, GameLayout Layout, ulong PlayState, bool InspectionOnly)
{
    internal bool Matches(GameIdentity id, GameLayout layout, GameSessionObservation? session) =>
        id.ProcessId == Reader.ProcessId && id.StartTimeUtc == Reader.StartTimeUtc && id.ModuleBase == Reader.ModuleBase &&
        id.ExeHash == Reader.ExeHash && id.Classes == Reader.Classes && !id.Verified && id.Edition is null &&
        Layout.SameStorage(layout) && PlayState != 0 && session is { IsPlaying: true, Entries.Length: >= 3 } &&
        session.Entries[2].Address == PlayState;

    internal void Require(GameIdentity id, GameLayout layout, GameSessionObservation? session)
    {
        if (!Matches(id, layout, session)) throw new InvalidOperationException(L.Errors.StateMoved);
    }
}

internal enum CompatibilityHold { None, Code, Sample, Curve, Checks, Table }

internal sealed class CompatibilityReview
{
    internal static readonly (GameFeature Feature, string Table)[] Rules =
    [
        (GameFeature.RuleTables, "formation"), (GameFeature.Tactics, "tactic"), (GameFeature.Policies, "policy"),
        (GameFeature.Offices, "office"), (GameFeature.Ranks, "rank"), (GameFeature.Doctrines, "doctrine")
    ];

    // Direct scalar edits only. Linked actions, ownership and optional runtime patches
    // need separate execution evidence and can never enter this set through a shared guard.
    internal static readonly ImmutableArray<FieldDef> Fields =
    [
        .. CityFields.All, .. GateFields.All, FacilityFields.Durability, .. CountyFields.All,
        OfficerFields.Loyalty, OfficerFields.Merit, .. OfficerFields.Abilities,
        .. OfficerFields.Abilities.Select(OfficerFields.ExperienceOf), .. UnitFields.All
    ];

    internal CompatibilityScope Scope => Profile.Scope!;
    internal GameDataProfile Profile { get; }
    internal ImmutableDictionary<FieldDef, CompatibilityHold> FieldResults { get; }
    internal ImmutableDictionary<GameFeature, CompatibilityHold> RuleResults { get; }
    internal string? Dataset { get; }
    internal string? RuleError { get; }

    private CompatibilityReview(GameDataProfile profile, ImmutableDictionary<FieldDef, CompatibilityHold> fields,
        ImmutableDictionary<GameFeature, CompatibilityHold> rules, string? dataset = null, string? ruleError = null)
        => (Profile, FieldResults, RuleResults, Dataset, RuleError) = (profile, fields, rules, dataset, ruleError);

    internal static GameDataProfile? Reference(GameIdentity reader) => ReaderEdition(reader)?.Data;

    internal static GameEdition? ReaderEdition(GameIdentity reader)
    {
        if (!reader.ReadOnly || reader.Edition is not null || reader.DataProfile is not { Scope: null } data ||
            GameBuildProfiles.Registered(reader.ExeHash) is not null) return null;
        return GameBuildProfiles.Editions.SingleOrDefault(e => e.Session == data.Session &&
            e.Native.WorldPointerRva == data.WorldPointerRva && e.Native.Layout == data.Layout);
    }

    internal static CompatibilityReview Inspect(GameIdentity reader, GameLayout layout, GameSnapshot first, GameSnapshot second,
        GameCatalog catalog, Func<GameDataGuard, bool> unchanged)
    {
        var reference = Reference(reader) ?? throw new InvalidDataException(L.Compatibility.Unavailable);
        GameChecks.RequireReadableWorld(first);
        GameChecks.RequireReadableWorld(second);
        if (first.Session is not { Entries.Length: >= 3 } session) throw new InvalidDataException(L.Compatibility.Unavailable);
        var scope = new CompatibilityScope(reader, layout, session.Entries[2].Address, true);
        scope.Require(reader, layout, first.Session);
        scope.Require(reader, layout, second.Session);
        if (layout.State == 0 || first.Date != second.Date || first.Hour != second.Hour ||
            first.PlayerForce != second.PlayerForce || first.DemoFlag != second.DemoFlag ||
            second.Pace != GamePace.Paused) throw new InvalidOperationException(L.Errors.StateMoved);

        var before = GameChecks.Run(first, catalog);
        var after = GameChecks.Run(second, catalog);
        bool curve = first.OriginalAbilityTableVerified && second.OriginalAbilityTableVerified &&
            reference.AbilityTable is { } curveTable && curveTable.Guards.All(unchanged);
        CompatibilityHold Check(FieldDef field)
        {
            if (!reference.Fields.TryGetValue(field, out var guard) || !guard.RequiredCode.All(unchanged))
                return CompatibilityHold.Code;
            if (!curve && (OfficerFields.Abilities.Contains(field) || OfficerFields.IsExperience(field)))
                return CompatibilityHold.Curve;
            if (!StableSamples(first, second, field)) return CompatibilityHold.Sample;
            var groups = ProfiledEdits.CheckedGroups([field]).ToArray();
            if (GameChecks.WriteBlock(false, true, before, groups) is not null ||
                GameChecks.WriteBlock(false, true, after, groups) is not null ||
                groups.Any(g => !before.Any(c => c.Group == g && c.Fit > 0) || !after.Any(c => c.Group == g && c.Fit > 0)))
                return CompatibilityHold.Checks;
            return CompatibilityHold.None;
        }
        var fields = Fields.ToImmutableDictionary(f => f, Check);
        foreach (var ability in OfficerFields.Abilities)
        {
            var experience = OfficerFields.ExperienceOf(ability);
            var reason = fields[ability] != CompatibilityHold.None ? fields[ability] : fields[experience];
            if (reason == CompatibilityHold.None && second.Officers.Where(o => OfficerFields.IsActive(o.Status))
                .Any(o => o[ability] > 100 || !OfficerFields.FitsExperience(o.Data, ability)))
                reason = CompatibilityHold.Checks;
            fields = fields.SetItem(ability, reason).SetItem(experience, reason);
        }
        var tables = Rules.ToImmutableDictionary(x => x.Feature, x =>
            GameCapabilities.Inspect(reader, x.Feature).Evidence.Any(e => e.Stage == "class" && !e.Passed)
                ? CompatibilityHold.Table
                : reference.RuleGuards.Supports(x.Feature) && reference.RuleGuards.Required(x.Feature).All(unchanged)
                    ? CompatibilityHold.None : CompatibilityHold.Code);
        var profile = reader.DataProfile! with
        {
            Scope = scope, AbilityTable = curve ? reference.AbilityTable : null,
            Fields = reference.Fields.Where(p => fields.TryGetValue(p.Key, out var reason) && reason == CompatibilityHold.None)
                .ToImmutableDictionary(),
            RuleGuards = reference.RuleGuards.Select(f => tables[f] == CompatibilityHold.None)
        };
        return new(profile, fields, tables);
    }

    internal CompatibilityReview Complete(IReadOnlySet<GameFeature> stableTables, string? dataset, string? ruleError)
    {
        if (!Scope.InspectionOnly) throw new InvalidOperationException(L.Compatibility.Unavailable);
        var rules = RuleResults.ToImmutableDictionary(p => p.Key, p => p.Value == CompatibilityHold.None &&
            (dataset is not { Length: 64 } || !dataset.All(Uri.IsHexDigit) || !stableTables.Contains(p.Key))
                ? CompatibilityHold.Table : p.Value);
        return new(Profile with
        {
            Scope = Scope with { InspectionOnly = false },
            RuleGuards = Profile.RuleGuards.Select(f => rules[f] == CompatibilityHold.None)
        }, FieldResults, rules, dataset, ruleError);
    }

    private static bool StableSamples(GameSnapshot first, GameSnapshot second, FieldDef field)
    {
        IEnumerable<(ulong Address, long Value)> Samples(GameSnapshot s) => field.Record switch
        {
            RecordKind.City => s.Cities.Where(c => c.CityId > 0).Select(c => (c.Address, c[field])),
            RecordKind.County => s.Counties.Select(c => (c.Address, c[field])),
            RecordKind.Gate => s.Gates.Select(g => (g.Address, g[field])),
            RecordKind.Unit => s.Units.Select(u => (u.Address, field.Read(u.Data))),
            RecordKind.Officer => s.Officers.Where(o => OfficerFields.IsActive(o.Status)).Select(o => (o.Address, o[field])),
            RecordKind.Building when field == FacilityFields.Durability =>
                s.Facilities.Where(f => f.Building != null).Select(f => (f.Building!.Address, f.Building[field])),
            RecordKind.Building when field == GateFields.Durability =>
                s.Gates.Where(g => g.Building != null).Select(g => (g.Building!.Address, g.Building[field])),
            RecordKind.Building => s.CastleByCity.Values.OrderBy(c => c.Address).Select(c => (c.Address, c[field])),
            _ => []
        };
        var values = Samples(first).ToArray();
        return values.Length > 0 && values.All(v => v.Address != 0 && v.Value >= field.Min && v.Value <= field.Max)
            && values.SequenceEqual(Samples(second));
    }
}
