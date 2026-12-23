using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace San14Tenkazu;

internal enum BuildAdapter { Original, November2026 }
internal enum GameCommand { Demo, Surrender, GiveBase, OwnedItems, Alliance, Revival, Captivity, Independence, Transfer, Calendar, Camera }
internal enum NativeModule { Season, Environment }

internal sealed record NativeBinding(string Bundle, string DllSha256, string ManifestSha256, ImmutableArray<string> Headers);

// This registry is compiled into the product. A matching layout never selects a module.
internal sealed record GameModules(string ProfileId, string ProfileSha256, string Definition, BuildAdapter Adapter,
    string HeaderRoot, ImmutableArray<GameCommand> Commands, ImmutableArray<GameFeature> Patches,
    ImmutableDictionary<NativeModule, NativeBinding> Native)
{
    private const string CatalogSha256 = "66475F7C1D61A1CB8B157408F621ADF4A2E2651278CDF54F35990865D728ADFD";
    private static readonly Lazy<ImmutableDictionary<string, GameModules>> Registry = new(Load);

    private static ImmutableDictionary<string, GameModules> Load()
    {
        using var stream = typeof(GameModules).Assembly.GetManifestResourceStream("BuildProfiles.modules.json")
            ?? throw new InvalidDataException("Missing module registry");
        using var content = new MemoryStream();
        stream.CopyTo(content);
        byte[] bytes = content.ToArray();
        if (Convert.ToHexString(SHA256.HashData(bytes)) != CatalogSha256)
            throw new InvalidDataException("Module registry digest mismatch");
        var options = new JsonSerializerOptions { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        var profiles = JsonSerializer.Deserialize<GameModules[]>(bytes, options)
            ?? throw new InvalidDataException("Invalid module registry");
        foreach (var profile in profiles) profile.Validate();
        return profiles.ToImmutableDictionary(p => p.ProfileId, StringComparer.Ordinal);
    }

    internal void Validate()
    {
        string expected = Adapter switch
        {
            BuildAdapter.Original => GameBuildFacts.Id,
            BuildAdapter.November2026 => GameNativeFactsNovember2026.Id,
            _ => throw new InvalidDataException("No compiled module adapter")
        };
        if (ProfileId != expected || HeaderRoot != (Adapter == BuildAdapter.Original ? "" : "BuildProfiles/November2026/") ||
            Commands.IsDefault || Patches.IsDefault || Native == null ||
            Commands.Distinct().Count() != Commands.Length || Patches.Distinct().Count() != Patches.Length ||
            Patches.Any(p => p is not (GameFeature.RuntimeTraits or GameFeature.RuntimeAbilities or GameFeature.TraitList)) ||
            Patches.Contains(GameFeature.TraitList) && !Patches.Contains(GameFeature.RuntimeTraits))
            throw new InvalidDataException("Invalid adapter or module dependencies");
        foreach (var (kind, binding) in Native)
        {
            if (!Enum.IsDefined(kind) || Path.GetFileName(binding.Bundle) != binding.Bundle ||
                !binding.Bundle.StartsWith(kind + "Bridge.", StringComparison.Ordinal) ||
                binding.DllSha256.Length != 64 || binding.ManifestSha256.Length != 64 ||
                !binding.Headers.Contains("GameBuildFacts.g.h"))
                throw new InvalidDataException("Invalid native module binding");
        }
    }

    internal static GameModules? For(GameBuildProfile profile) =>
        Registry.Value.TryGetValue(profile.Id, out var entry) && entry.ProfileSha256 == profile.Sha256 ? entry : null;

    internal static NativeBinding Require(GameBuildProfile profile, NativeModule module) =>
        For(profile)?.Native.GetValueOrDefault(module) ?? throw new InvalidDataException(L.Compatibility.Unavailable);

    internal bool Allows(RuntimeRuleSettings settings) =>
        (!settings.Traits9 || Patches.Contains(GameFeature.RuntimeTraits)) &&
        (!settings.Expanded || Patches.Contains(GameFeature.RuntimeAbilities)) &&
        (!settings.TraitList9 || settings.Traits9 && Patches.Contains(GameFeature.TraitList));

    internal string HeaderPath(string root, NativeModule module, string name)
    {
        if (!Native[module].Headers.Contains(name)) throw new InvalidDataException("Unregistered native header");
        if (HeaderRoot.Length == 0) return Path.Combine(root, "Native", name);
        string folder = module == NativeModule.Season ? "Seasons" : "Environment";
        return Path.Combine(root, "..", HeaderRoot, folder, "Native", name);
    }
}
