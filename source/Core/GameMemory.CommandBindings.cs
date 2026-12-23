namespace San14Tenkazu;

internal static partial class GameMemory
{
    // Check a whole operation before opening a write handle. An entry point alone does not
    // establish that the follow-up calls, shared lists or indirect targets are registered.
    // This is a coverage check only. The existing byte, session and result guards still run.
    internal static bool HasCommandBindings(GameCommandProfile profile, GameCommand command)
    {
        bool Functions(params ulong[] keys) => keys.All(profile.Functions.ContainsKey);
        bool Globals(params ulong[] keys) => keys.All(profile.Globals.ContainsKey);
        return command switch
        {
            GameCommand.Demo => Functions(DemoSwitchRva),
            GameCommand.Surrender => Functions(SurrenderRva),
            GameCommand.GiveBase => Functions(GiveBaseRva),
            GameCommand.OwnedItems => Functions(OwnedItemAddRva, OwnedItemRemoveRva) && Globals(ListFirstsRva, ListCountRva),
            GameCommand.Alliance => Functions(AgreementSetRva, AgreementBeginRva, AgreementEndRva, AgreementOrdersRva, AgreementMapRva),
            GameCommand.Revival => Functions(OfficerListAddRva, 0x2341F0) && Globals(0x27D10E0),
            GameCommand.Captivity => Functions(OfficerCaptureRva),
            GameCommand.Independence => Functions(NewForceForEditRva, NewForceEventRva, NewForceBodyRva,
                AgreementMapRva, 0x232400, 0x233110) && Globals(NewForceEventSlotRva),
            GameCommand.Transfer => TransferStarts.Keys.All(profile.Functions.ContainsKey) && Globals(ListFirstsRva, ListCountRva),
            GameCommand.Calendar => Functions(0x333480, 0x31CBA0),
            // The camera uses its own separately guarded adapter, outside the command map.
            GameCommand.Camera => profile.ExeHash == GameNativeFactsNovember2026.ExeSha256,
            _ => false
        };
    }
}
