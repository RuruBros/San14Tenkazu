#if LOCAL_DEVELOPER
using System.Collections.Immutable;
using System.IO;
using System.Reflection;
using San14Tenkazu;
using Commands = San14Tenkazu.GameMemory.AdvancedPermit.ReloadHistory;
using Features = San14Tenkazu.GameMemory.AdvancedPermit.FeatureHistory;
using Disk = San14Tenkazu.GameMemory.AdvancedPermit.ReceiptState;

internal static partial class RenderChecks
{
    private static void CheckVersionTransfers(string root, GameIdentity source, GameIdentity restart, Type store,
        AdvancedReview commands, AdvancedReview features)
    {
        var reader = (restart with { ExeHash = new string('E', 64) }).BindReadLayout(l => l != GameSessionReader.Original);
        var kinds = Enum.GetValues<AdvancedTrial>();
        var report = features with { Checks = [.. features.Checks, .. commands.Checks] };
        var writer = store.GetMethod("WriteValue", BindingFlags.NonPublic | BindingFlags.Static)!;
        var live = ImmutableDictionary.CreateBuilder<AdvancedTrial, TrialFingerprint>();
        string PathOf(string hash, AdvancedTrial kind) => Path.Combine(root, "compatibility",
            AdvancedTrialPolicy.ReloadCommand(kind).HasValue ? "command-receipts" : "feature-receipts", hash, kind + ".dpapi");
        void Write<T>(GameIdentity id, AdvancedTrial kind, T record) =>
            writer.MakeGenericMethod(typeof(T)).Invoke(null, [PathOf(id.ExeHash, kind), record]);
        foreach (var kind in kinds)
        {
            bool command = AdvancedTrialPolicy.ReloadCommand(kind).HasValue;
            var rules = command ? GameMemory.ReloadContract(source, kind) : GameMemory.FeatureContract(source, kind);
            var stamp = new TrialFingerprint(1, source.ExeHash, kind, rules, new('B', 64), new('A', 64));
            live.Add(kind, stamp with { Source = reader.ExeHash });
            if (command)
            {
                var entry = ReloadRecord.Create(source, new(kind, report.CheckedUtc,
                    report.Checks.Single(row => AdvancedTrialPolicy.Includes(kind, row))) { Fingerprint = stamp });
                Write(source, kind, entry);
            }
            else
            {
                bool visual = AdvancedTrialPolicy.IsVisual(kind);
                var entry = FeatureRecord.Create(source, kind, report with { Fingerprints = report.Fingerprints.SetItem(kind, stamp) },
                    AdvancedTrialPolicy.Expected(kind),
                    visual ? FeatureRecord.ResourceHash([1], [2]) : null,
                    visual ? new(20736, 20736, 400, 6, 0, true) : null);
                Write(source, kind, entry);
            }
        }

        var current = report with { Fingerprints = live.ToImmutable() };
        var logs = new List<string>();
        var first = Commands.Open(root, reader, logs.Add);
        var second = Features.Open(root, reader, logs.Add);
        Require(first.Count == 0 && second.Records.Count == 0 && logs.Count == 0,
            "Direct open accepted a different build");
        var a = first.Discover(root, reader, current, default);
        var b = second.Discover(root, reader, current, default);
        Require(a.Count == 9 && a.Checks.IsEmpty && b.Records.Count == 8 && !kinds.Any(reader.HasPermit) &&
            kinds.All(k => (FeatureRecord.Kinds.Contains(k) ? b.Status(k) : a.Status(k)) == Disk.Previous) &&
            kinds.All(k => !File.Exists(PathOf(reader.ExeHash, k))), "Discovery issued access or copied receipts");
        foreach (var kind in new[] { AdvancedTrial.Surrender, AdvancedTrial.Extension })
        {
            bool command = kind == AdvancedTrial.Surrender;
            if (command) a.Withdraw(root, reader, kind);
            else b.Withdraw(root, reader, kind);
            string block = Path.Combine(root, "compatibility", "transfer-blocks", reader.ExeHash, kind + ".dpapi");
            try
            {
                var intact = File.ReadAllBytes(block);
                foreach (var fault in new[] { "corrupt", "locked", "wrong build", "intact" })
                {
                    File.WriteAllBytes(block, intact);
                    if (fault == "corrupt") File.WriteAllText(block, "{}");
                    if (fault == "wrong build") writer.MakeGenericMethod(typeof(string)).Invoke(null, [block, source.ExeHash]);
                    using var locked = fault == "locked" ? File.Open(block, FileMode.Open, FileAccess.Read, FileShare.None) : null;
                    var available = a.Discover(root, reader, current, default).Recheck(reader, current);
                    var other = b.Discover(root, reader, current, default);
                    Require(available.Checks.Count == (command ? 8 : 9) && other.Records.Count == (command ? 8 : 7) &&
                        !available.Checks.ContainsKey(kind) && !other.Records.ContainsKey(kind) &&
                        (command ? available.Status(kind) : other.Status(kind)) == (fault == "intact" ? Disk.None : Disk.Incomplete),
                        $"Transfer block {fault} affected another operation or revived {kind}");
                }
            }
            finally { File.Delete(block); }
        }
        Require(a.Discover(root, reader, current, default).Count == 9 &&
            b.Discover(root, reader, current, default).Records.Count == 8, "A repaired transfer block still rejected evidence");
        Console.WriteLine("PASS transfer blocks: corrupt, locked and mismatched command/feature blocks isolated; gameAccess=false");
        var changed = current with
        {
            Fingerprints = current.Fingerprints
                .SetItem(AdvancedTrial.Rain, live[AdvancedTrial.Rain] with { Layout = new('D', 64) })
                .SetItem(AdvancedTrial.Ai, live[AdvancedTrial.Ai] with { Rules = new('D', 64) })
                .Remove(AdvancedTrial.Runtime)
                .SetItem(AdvancedTrial.Alliance, live[AdvancedTrial.Alliance] with { Code = new('D', 64) })
        };
        var checks = a.Recheck(reader, current);
        Require(checks.Checks.Count == 9 && checks.Recheck(reader, changed).Checks.Count == 8,
            "A changed command retained a proof");
        var rejected = checks.Discover(root, reader, changed, default);
        var partial = b.Discover(root, reader, changed, default);
        Require(rejected.Count == 8 && rejected.Checks.IsEmpty && rejected.Status(AdvancedTrial.Alliance) == Disk.CodeChanged &&
            partial.Records.Count == 5 && partial.Status(AdvancedTrial.Rain) == Disk.LayoutChanged &&
            partial.Status(AdvancedTrial.Ai) == Disk.RulesChanged && partial.Status(AdvancedTrial.Runtime) == Disk.Incomplete &&
            partial.Status(AdvancedTrial.Snow) == Disk.Previous, "A transfer changed unrelated decisions");
        Require(partial.Discover(root, reader, current, default).Records.Count == 8, "Transient holds survived a new review");

        // Exercise the same persistence step as a completed use without dispatching a command.
        var persist = typeof(Commands).GetMethod("Persist", BindingFlags.NonPublic | BindingFlags.Instance)!;
        const AdvancedTrial key = AdvancedTrial.Alliance;
        string originalPath = PathOf(source.ExeHash, key);
        byte[] original = File.ReadAllBytes(originalPath);
        var origin = checks.Checks[key];
        Require(origin.Imported(reader) && origin.Fingerprint?.Source == source.ExeHash, "Missing proof origin");
        var boundary = new GameMemory.AdvancedPermit.ReloadAttempt(checks, root, reader, key, true);
        string blockFile = Path.Combine(root, "compatibility", "transfer-blocks", reader.ExeHash, key + ".dpapi");
        bool cancelled = false;
        try { boundary.Begin(new CancellationToken(true)); }
        catch (OperationCanceledException) { cancelled = true; }
        Require(cancelled && !boundary.Invalidated && !boundary.Attempted && !File.Exists(blockFile) &&
            Commands.Open(root, reader, logs.Add).Discover(root, reader, current, default).Count == 9,
            "Cancellation withdrew a prior command");
        boundary.Begin(default);
        Require(boundary.Invalidated && boundary.Attempted && File.Exists(blockFile),
            "The first mutation did not withdraw the imported command");
        bool twice = false;
        try { boundary.Begin(default); }
        catch (InvalidOperationException) { twice = true; }
        Require(twice, "A command passed the mutation boundary twice");
        Console.WriteLine("PASS command boundary: cancellation retains proof; first attempt blocks reuse exactly once; gameAccess=false");
        checks.RequireSource(root, reader, key);
        Commands Persist() => (Commands)persist.Invoke(checks, [root, reader, origin, false, (Action<string>)logs.Add])!;
        foreach (var error in new[] { "removed", "replaced", "locked" })
        {
            File.WriteAllBytes(originalPath, original);
            if (error == "removed") File.Delete(originalPath);
            if (error == "replaced")
                Write(source, key, ReloadRecord.Create(source, new(key, origin.CheckedUtc.AddTicks(-1), origin.Check)
                    { Fingerprint = origin.Fingerprint }));
            using var locked = error == "locked" ? File.Open(originalPath, FileMode.Open, FileAccess.Read, FileShare.None) : null;
            bool blocked = false;
            var failedAttempt = new GameMemory.AdvancedPermit.ReloadAttempt(checks, root, reader, key, true);
            try { failedAttempt.Begin(default); }
            catch (Exception ex) when (ex is IOException or InvalidDataException) { blocked = true; }
            Require(failedAttempt.Invalidated && !failedAttempt.Attempted, "A missing original counted as a game change");
            var failed = Persist();
            var again = failed.Discover(root, reader, current, default).Recheck(reader, current);
            Require(blocked && failed.Status(key) == Disk.SaveFailed && failed.Checks.Count == 8 &&
                !failed.Checks.ContainsKey(key) && !failed.Recheck(reader, current).Checks.ContainsKey(key) &&
                again.Checks.Count == 8 && !again.Checks.ContainsKey(key) && again.ForProcess(restart) == Commands.Empty &&
                !File.Exists(PathOf(reader.ExeHash, key)), $"Imported proof survived {error} origin");
        }
        File.WriteAllBytes(originalPath, original);
        Require(Commands.Open(root, reader, logs.Add).Discover(root, reader, current, default).Count == 8,
            "A failed restoration removed the transfer block");
        Require(Persist().Status(key) == Disk.Previous && !File.Exists(PathOf(reader.ExeHash, key)),
            "Restoration promoted an imported receipt");
        Console.WriteLine("PASS imported command history: removed, replaced and locked originals rejected before use and after refresh; gameAccess=false");

        a.Withdraw(root, reader, AdvancedTrial.Alliance);
        b.Withdraw(root, reader, AdvancedTrial.Rain);
        Require(Commands.Open(root, reader, logs.Add).Discover(root, reader, current, default).Count == 8 &&
            Features.Open(root, reader, logs.Add).Discover(root, reader, current, default).Records.Count == 7 &&
            Commands.Open(root, source, logs.Add).Count == 9 && Features.Open(root, source, logs.Add).Records.Count == 8,
            "Deleting borrowed records revived them or changed the source");

        Write(reader, AdvancedTrial.Ai, FeatureRecord.Create(reader, AdvancedTrial.Ai, current, 159));
        var direct = Features.Open(root, reader, logs.Add).Discover(root, reader, current, default);
        Require(direct.Status(AdvancedTrial.Ai) == Disk.Stored, "A previous build overrode direct evidence");
        File.WriteAllText(PathOf(reader.ExeHash, AdvancedTrial.Ai), "{}");
        var broken = Features.Open(root, reader, logs.Add).Discover(root, reader, current, default);
        Require(broken.Status(AdvancedTrial.Ai) == Disk.Rejected && broken.Records.Count == 6 &&
            !kinds.Any(reader.HasPermit), "A corrupt current receipt fell back to a different version");
        Console.WriteLine("PASS cross-version discovery: 17 candidates, per-feature rejection, reset and direct precedence; gameAccess=false");
    }
}
#endif
