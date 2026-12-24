namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private readonly Dictionary<AdvancedTrial, GameMemory.AdvancedPermit> advancedPermits = [];

    // Keep the base connection unchanged. Only the explicit operation below
    // receives its scoped identity. Automatic settings keep using the reader.
    private GameIdentity ForTrialGroup(GameIdentity reader, AdvancedTrial kind)
    {
        if (!reader.ReadOnly || layoutRecovering || game != reader || layout is not { } current ||
            !advancedPermits.TryGetValue(kind, out var permit) || permit.Testing ||
            permit.Identity.DataProfile?.Scope is not { } scope || scope.Reader != reader ||
            !scope.Matches(reader, current, snapshot?.Session) || !permit.Allows(permit.Identity, kind))
            return reader;
        return permit.Identity;
    }

    private GameIdentity? AiViewIdentity()
    {
        if (game is not { } reader || !reader.ReadOnly) return game;
        var ai = ForTrialGroup(reader, AdvancedTrial.Ai);
        return ai.ScopedAi ? ai : ForTrialGroup(reader, AdvancedTrial.Extension);
    }

    private GameIdentity? ExtensionIdentity() => game is { } reader ? ForTrialGroup(reader, AdvancedTrial.Extension) : null;
    private bool CanOpenAi => game?.ReadOnly != true || AiViewIdentity() is { ScopedAi: true };
    private bool CanOpenRuntime(GameIdentity id) => RuntimeRuleBuildProfile.Supports(ForTrialGroup(id, AdvancedTrial.Runtime));

    private void ForgetPermits()
    {
        foreach (var permit in advancedPermits.Values) permit.Revoke();
        if (advancedPermits.Count != 0)
        {
            aiView?.Disconnect();
            if (runtimeRulesWindow is { } window && advancedPermits.ContainsKey(AdvancedTrial.Runtime))
                window.ShowSettings(null, preserveSelection: true);
        }
        advancedPermits.Clear();
#if LOCAL_DEVELOPER
        featureStates.Clear();
#endif
    }
}
