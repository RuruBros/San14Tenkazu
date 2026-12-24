#if LOCAL_DEVELOPER
namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal static int RoundTripProfiledAi(GameIdentity identity, GameLayout layout, GameSnapshot expected, Action<object> record)
    {
        void RequireSameSession(GameSnapshot data)
        {
            if (expected.Session is not { IsPlaying: true, Entries.Length: >= 3 } session ||
                data.Session is not { IsPlaying: true, Entries.Length: >= 3 } current ||
                current.Entries[2].Address != session.Entries[2].Address ||
                data.Date is null || data.Date != expected.Date || data.Hour != expected.Hour ||
                !data.SamePlayerAs(expected))
                throw new InvalidOperationException(L.Errors.StateMoved);
        }

        RequireSameSession(ReadSnapshot(identity, layout));
        if (ReadPace(identity, layout) != GamePace.Paused) throw new InvalidOperationException(L.DeveloperUi.PauseRequired);
        var profile = LoadProfiledAi(identity);
        var live = ReadAiTrees(identity, profile.Trees, AiBuildProfile.NovemberStock);
        var plans = ReadAi(identity, memory => profile.Values.Select(value =>
            PlanAiChange(memory, profile.Trees, live, value)).ToArray());
        record(new { stage = "started", identity.ProcessId, identity.StartTimeUtc, identity.ExeHash, expected.Date,
            expected.Hour, expected.PlayerForce, values = plans.Length });
        foreach (var trial in plans)
        {
            record(new { stage = "planned", trial.Key, trial.Label, trial.Before, trial.Requested,
                records = trial.Edits.Select(edit => new { edit.Address, sha256 = Hash(edit.Expected) }).ToArray() });
            var result = WithProfiledEditSession(identity, layout, (handle, data) =>
            {
                RequireSameSession(data);
                var memory = new ProcessMemory(handle);
                return RunProfiledAiTrial(memory, trial.Edits, edits =>
                    ApplyProfiledAiTransaction(handle, identity, layout, data, profile, edits));
            });
            record(new { stage = "changed-readback", trial.Key, trial.Requested, records = result.Changed });
            record(new { stage = "restored-byte-exact", trial.Key, trial.Before, records = result.Restored });
        }
        record(new { stage = "all-restored", passed = plans.Length });
        return plans.Length;
    }

    internal static (AiTrialBytes[] Changed, AiTrialBytes[] Restored) RunProfiledAiTrial(IRecordMemory memory,
        IReadOnlyList<RecordEdit> edits, Action<IReadOnlyList<RecordEdit>> apply) =>
        CheckRecordRoundTrip(memory, edits, apply);
}
#endif
