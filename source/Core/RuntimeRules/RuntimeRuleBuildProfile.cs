using System.Security.Cryptography;
using System.Text.Json;

namespace San14Tenkazu;

internal sealed record RuntimeRuleBuildProfile(string ExeHash, uint ExecutableLimit, RuntimePatch[] Patches,
    RuntimeTraitList.Profile Traits)
{
    private static readonly Lazy<RuntimeRuleBuildProfile> November = new(LoadNovember);

    internal static RuntimeRuleBuildProfile ForReview(GameEdition reference) =>
        reference.Native.ExeSha256 == November.Value.ExeHash ? November.Value :
            throw new InvalidDataException(L.Compatibility.Unavailable);

    internal static RuntimeRuleBuildProfile? Find(GameIdentity identity) =>
        identity.Modules is { Adapter: BuildAdapter.November2026, Patches.IsEmpty: false } ||
        identity.HasPermit(AdvancedTrial.Runtime) ? November.Value : null;

    internal static bool Supports(GameIdentity identity) =>
        identity.Modules is { Patches.IsEmpty: false } || identity.HasPermit(AdvancedTrial.Runtime);

    internal static bool IsScopedChoice(RuntimeRuleSettings settings) =>
        settings == RuntimeRuleSettings.Original || GameMemory.RuntimeVerificationModes().Contains(settings);

    internal static bool SupportsBuild(string build) => GameBuildProfiles.Registered(build) is { } edition &&
        GameModules.For(edition.Native) is { Patches.IsEmpty: false };

    internal static void RequireSettings(GameIdentity identity, RuntimeRuleSettings settings)
    {
        settings.Validate();
        if (identity.HasPermit(AdvancedTrial.Runtime) && identity.Permit is { Testing: false } && IsScopedChoice(settings)) return;
        if (identity.Modules is not { Patches.IsEmpty: false } modules || !modules.Allows(settings))
            throw new InvalidDataException(L.Compatibility.Unavailable);
    }

    private static RuntimeRuleBuildProfile LoadNovember()
    {
        using var resource = typeof(RuntimeRuleBuildProfile).Assembly.GetManifestResourceStream("RuntimeRules.November2026.json")
            ?? throw new InvalidDataException(L.Compatibility.Unavailable);
        using var stream = new MemoryStream();
        resource.CopyTo(stream);
        byte[] bytes = stream.ToArray();
        if (Convert.ToHexString(SHA256.HashData(bytes)) != "CDDAA5A7FDA688B0EFA45CB6F6249D9D61CCA2452AA506CC932C9F178F63CA5A")
            throw new InvalidDataException(L.Compatibility.Unavailable);
        var result = JsonSerializer.Deserialize<RuntimeRuleBuildProfile>(bytes)!;
        if (result.ExeHash != GameBuildProfiles.NovemberNative.ExeSha256)
            throw new InvalidDataException(L.Compatibility.Unavailable);
        RuntimeTraitList.ValidateDefinition(result.Traits.Layout);
        return result;
    }
}
