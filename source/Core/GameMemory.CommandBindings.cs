namespace San14Tenkazu;

internal static partial class GameMemory
{
    // Check a whole operation before opening a write handle. An entry point alone does not
    // establish that the follow-up calls, shared lists or indirect targets are registered.
    // This is a coverage check only. The existing byte, session and result guards still run.
    internal static bool HasCommandBindings(GameCommandProfile profile, GameCommand command) =>
        CheckCommandBindings(command, (rva, _) => profile.Functions.ContainsKey(rva),
            profile.Globals.ContainsKey, profile.ExeHash == GameNativeFactsNovember2026.ExeSha256);

    // Both registration and passive inspection must cover the same dependencies.
    // A null prefix means that the original adapter uses a different check.
    private static bool CheckCommandBindings(GameCommand command, Func<ulong, byte[]?, bool> function,
        Func<ulong, bool> global, bool camera) => command switch
    {
        GameCommand.Demo => function(DemoSwitchRva, DemoSwitchStart),
        GameCommand.Surrender => function(SurrenderRva, SurrenderStart),
        GameCommand.GiveBase => function(GiveBaseRva, GiveBaseStart),
        GameCommand.OwnedItems => function(OwnedItemAddRva, OwnedItemAddStart) && function(OwnedItemRemoveRva, OwnedItemRemoveStart)
            && global(ListFirstsRva) && global(ListCountRva),
        GameCommand.Alliance => function(AgreementSetRva, AgreementSetStart) && function(AgreementBeginRva, AgreementBeginStart)
            && function(AgreementEndRva, AgreementEndStart) && function(AgreementOrdersRva, AgreementOrdersStart)
            && function(AgreementMapRva, AgreementMapStart),
        GameCommand.Revival => function(OfficerListAddRva, OfficerListAddStart) && function(0x2341F0, null) && global(0x27D10E0),
        GameCommand.Captivity => function(OfficerCaptureRva, OfficerCaptureStart),
        GameCommand.Independence => function(NewForceForEditRva, NewForceForEditStart) && function(NewForceEventRva, NewForceEventStart)
            && function(NewForceBodyRva, NewForceBodyStart) && function(AgreementMapRva, AgreementMapStart)
            && function(0x232400, IndependenceTribeStart) && function(0x233110, IndependenceSpecialStart) && global(NewForceEventSlotRva),
        GameCommand.Transfer => TransferStarts.All(p => function(p.Key, p.Value)) && global(ListFirstsRva) && global(ListCountRva),
        GameCommand.Calendar => function(0x333480, null) && function(0x31CBA0, null),
        GameCommand.Camera => camera,
        _ => false
    };
}
