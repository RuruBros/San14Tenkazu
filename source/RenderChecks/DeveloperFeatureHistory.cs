#if LOCAL_DEVELOPER
using System.IO;
using System.Reflection;
using San14Tenkazu;
using Features = San14Tenkazu.GameMemory.AdvancedPermit.FeatureHistory;
using Status = San14Tenkazu.GameMemory.AdvancedPermit.ReceiptState;

internal static partial class RenderChecks
{
    private static void CheckFeatureReceipts(string root, GameIdentity reader, GameIdentity restart, Type store, AdvancedReview commands)
    {
        var kinds = FeatureRecord.Kinds;
        var logs = new List<string>();
        Features Open(GameIdentity id) => Features.Open(root, id, logs.Add);
        string Location(AdvancedTrial kind) => Path.Combine(root, "compatibility", "feature-receipts",
            reader.ExeHash, kind + ".dpapi");
        var codec = store.GetMethod("WriteValue", BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(typeof(FeatureRecord));
        AdvancedCheck Row(GameFeature feature, int count = 0, bool extension = false, GameCommand? command = null) =>
            new(feature, command, extension, AdvancedState.Matched, new string('A', 64), 9, null)
            {
                Verification = new(AdvancedAccess.Blocked, count == 0 ? IsolationResult.Unsupported :
                    new(IsolationState.Restored, count), LiveCheckState.NotRun, LiveCheckState.NotRun)
            };
        var report = new AdvancedReview(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026, DateTime.UtcNow,
            [Row(GameFeature.AiTrees, 159), Row(GameFeature.AiTrees, 1, true), Row(GameFeature.RuntimeTraits, 6),
             Row(GameFeature.RuntimeAbilities, 6), Row(GameFeature.TraitList, 3),
             Row(GameFeature.GameCalls, 1, command: GameCommand.Calendar), Row(GameFeature.GameCalls, command: GameCommand.Camera),
             Row(GameFeature.Seasons), Row(GameFeature.Environment)]);
        report = San14Tenkazu.Tests.TestGame.Stamped(reader, report);
        CheckVersionTransfers(Path.Combine(root, "portable"), reader, restart, store, commands, report);
        var empty = Open(reader);
        Require(empty.Records.IsEmpty && logs.Count == 0, "Commands supplied a feature receipt");
        foreach (var kind in kinds)
        {
            var count = AdvancedTrialPolicy.Expected(kind);
            var rejected = empty.Save(root, reader, kind, report, count, null, null, logs.Add);
            Require(rejected.Status(kind) == Status.SaveFailed && !File.Exists(Location(kind)),
                "A passive report created a live feature receipt");
            bool visual = AdvancedTrialPolicy.IsVisual(kind);
            var record = FeatureRecord.Create(reader, kind, report, count,
                visual ? FeatureRecord.ResourceHash([1], [2]) : null, visual ? new(20736, 20736, 400, 6, 0, true) : null);
            codec.Invoke(null, [Location(kind), record]);
        }
        Require(logs.Count == 8, "Missing rejection logs");
        var intact = Open(restart);
        Require(intact.Records.Count == 8 && !intact.For(reader) && logs.Count == 8 && !kinds.Any(restart.HasPermit),
            "Opening feature history reused an identity or permission");
        File.Copy(Location(AdvancedTrial.Rain), Location(AdvancedTrial.Snow), true);
        File.WriteAllText(Location(AdvancedTrial.Extension), "{}");
        byte[] data = File.ReadAllBytes(Location(AdvancedTrial.Calendar));
        data[^1] ^= 1;
        File.WriteAllBytes(Location(AdvancedTrial.Calendar), data);
        var partial = Open(restart);
        Require(partial.Records.Count == 5 && logs.Count == 11 &&
            new[] { AdvancedTrial.Snow, AdvancedTrial.Extension, AdvancedTrial.Calendar }.All(k => partial.Status(k) == Status.Rejected),
            "Feature receipt damage or substitution was not isolated");
        var remaining = partial.Withdraw(root, restart, AdvancedTrial.Rain);
        Require(remaining.Records.Count == 4 && Open(restart).Records.Count == 4 &&
            remaining.Status(AdvancedTrial.Season) == Status.Stored && remaining.Status(AdvancedTrial.Rain) == Status.None,
            "Clearing rain changed the renderer receipt");
        Console.WriteLine("PASS protected feature history: 8 loaded, 8 unearned trials rejected, 3 invalid files, isolated reset; gameAccess=false");
    }
}
#endif
