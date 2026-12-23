using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using M = San14Tenkazu.GameBuildFacts.Memory;

namespace San14Tenkazu;

// Native and write permissions are properties of an exact edition, never of the shared layout.
internal sealed record GameEdition(GameBuildProfile Native, GameSessionLayout Session, GameDataProfile? Data);

internal sealed class GameDataLayout
{
    private GameDataLayout() { }
    private static readonly GameDataLayout V1 = new();
    private static readonly FieldInfo[] Memory = typeof(M).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)
        .Where(f => f.IsLiteral && f.Name != nameof(M.BasePointerRva)).ToArray();

    // The two manifests share record counts, widths and table offsets. Check their types too.
    internal static GameDataLayout Resolve(string layoutId, JsonElement memory)
    {
        if (layoutId != GameBuildFacts.LayoutId || memory.EnumerateObject().Count() != Memory.Length + 1 ||
            !memory.TryGetProperty(nameof(M.BasePointerRva), out var pointer) || pointer.GetProperty("type").GetString() != "ulong")
            throw new InvalidDataException("Unsupported world layout");
        foreach (var field in Memory)
        {
            if (!memory.TryGetProperty(field.Name, out var fact) ||
                fact.GetProperty("type").GetString() != TypeName(field.FieldType) ||
                fact.GetProperty("value").GetUInt64() != Convert.ToUInt64(field.GetRawConstantValue()))
                throw new InvalidDataException($"Incompatible world layout: {field.Name}");
        }
        return V1;
    }

    private static string TypeName(Type type) => type == typeof(int) ? "int" : type == typeof(ulong) ? "ulong" :
        type == typeof(uint) ? "uint" : throw new InvalidDataException(type.Name);

    internal GameTables Tables(ulong root)
    {
        if (root == 0) throw new InvalidDataException(L.Rules.NotReady);
        checked
        {
            ulong start = root + M.BaseAdjust;
            return new(start + M.CityTable, start + M.ForceTable, start + M.CorpsTable, start + M.TileTable,
                start + M.CountyTable, start + M.BuildingTable, start + M.OfficerTable, start + M.UnitTable,
                start + M.StatePointer, start + M.CountryTable, start + M.ItemTable, start + M.PersonalityTableOffset,
                start + M.TacticTableOffset, start + M.PolicyTableOffset, start + M.IdeologyTableOffset,
                start + M.OfficeTableOffset, start + M.RankTableOffset, start + M.FormationTableOffset);
        }
    }

    // A new EXE may move RTTI and still use a known session and world contract.
    // Select only a unique match for both original session checks. No guessed pointers,
    // writes or Native bindings. Every read still checks the live session and the world.
    internal static GameDataProfile? MatchReadOnly(GameIdentity identity, Func<GameSessionLayout, bool> matches)
    {
        if (identity.Verified || GameBuildProfiles.Registered(identity.ExeHash) is not null ||
            identity.ExeHash is not { Length: 64 } || !identity.ExeHash.All(Uri.IsHexDigit) ||
            identity.Classes.World == 0 || !GameCapabilities.Inspect(identity, GameFeature.BasicRead).CanAttempt)
            return null;
        GameEdition? source = null;
        foreach (var edition in GameBuildProfiles.Editions)
        {
            if (!matches(edition.Session)) continue;
            if (source != null) return null;
            source = edition;
        }
        return source is null ? null : new(identity.ExeHash, source.Native.WorldPointerRva, source.Session,
            ImmutableDictionary<FieldDef, GameDataGuard>.Empty, null, GameRuleTableProfile.Empty, source.Native.Layout);
    }
}
