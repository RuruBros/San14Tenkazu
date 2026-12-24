namespace San14Tenkazu;

// All runtime options share writes. Certify the complete matrix together.
// Tree edits and the selector transaction are independent even though both
// use the AI manager. Never derive one permission from the other.
internal static class AdvancedTrialPolicy
{
    internal static GameCommand? ReloadCommand(AdvancedTrial kind) => kind switch
    {
        AdvancedTrial.OwnedItems => GameCommand.OwnedItems,
        AdvancedTrial.Alliance => GameCommand.Alliance,
        AdvancedTrial.GiveBase => GameCommand.GiveBase,
        AdvancedTrial.Captivity => GameCommand.Captivity,
        AdvancedTrial.Transfer => GameCommand.Transfer,
        AdvancedTrial.Revival => GameCommand.Revival,
        AdvancedTrial.Independence => GameCommand.Independence,
        AdvancedTrial.Surrender => GameCommand.Surrender,
        AdvancedTrial.Demo => GameCommand.Demo,
        _ => null
    };

    internal static bool IsVisual(AdvancedTrial kind) => kind is AdvancedTrial.Season or AdvancedTrial.Rain or AdvancedTrial.Snow;

    internal static bool PlayerEligible(GameSnapshot state, AdvancedTrial kind) => kind == AdvancedTrial.Demo
        ? state.IsDemoPlay && state.PlayerForce >= 0
        : state.ActivePlayer.HasValue;
}
