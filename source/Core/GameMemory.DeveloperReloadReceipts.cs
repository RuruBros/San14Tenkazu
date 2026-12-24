#if LOCAL_DEVELOPER
using System.Collections.Immutable;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        internal enum ReceiptState { None, Stored, Rejected, SaveFailed, Previous, LayoutChanged, CodeChanged, RulesChanged, Incomplete }

        // Keep protected prior trials separate from current process evidence.
        // A stored trial alone never enters Checks or acquires a permit.
        internal sealed class ReloadHistory
        {
            private readonly GameIdentity? reader;
            private readonly ReloadEvidenceSet evidence;
            private readonly ImmutableDictionary<AdvancedTrial, ReloadRecord> stored;
            private readonly ImmutableDictionary<AdvancedTrial, ReceiptState> issues;

            private ReloadHistory(GameIdentity? reader, ReloadEvidenceSet evidence,
                ImmutableDictionary<AdvancedTrial, ReloadRecord> stored, ImmutableDictionary<AdvancedTrial, ReceiptState> issues) =>
                (this.reader, this.evidence, this.stored, this.issues) = (reader, evidence, stored, issues);

            internal static readonly ReloadHistory Empty = new(null, ReloadEvidenceSet.Empty,
                ImmutableDictionary<AdvancedTrial, ReloadRecord>.Empty, ImmutableDictionary<AdvancedTrial, ReceiptState>.Empty);
            internal ImmutableDictionary<AdvancedTrial, ReloadEvidence> Checks => evidence.Checks;
            internal int Count => Checks.Keys.Union(stored.Keys).Count();
            internal ReceiptState Status(AdvancedTrial kind) =>
                stored.TryGetValue(kind, out var entry) ? entry.ExeHash == reader?.ExeHash ?
                    ReceiptState.Stored : ReceiptState.Previous : issues.GetValueOrDefault(kind);
            internal string? Source(AdvancedTrial kind) => stored.GetValueOrDefault(kind)?.ExeHash;
            internal DateTime? SavedAt(AdvancedTrial kind) => stored.GetValueOrDefault(kind)?.CheckedUtc;

            internal ReloadHistory ForProcess(GameIdentity? current) =>
                current is not null && current == reader ? this : Empty;

            internal static ReloadHistory Open(string root, GameIdentity current, Action<string> log)
            {
                if (!ReloadRecord.Supports(current)) return Empty;
                var records = Empty.stored.ToBuilder();
                var failures = Empty.issues.ToBuilder();
                foreach (var kind in Enum.GetValues<AdvancedTrial>().Where(k => AdvancedTrialPolicy.ReloadCommand(k).HasValue))
                {
                    try
                    {
                        if (ReloadStore.Read(ReloadStore.Location(root, current, kind)) is not { } entry) continue;
                        if (!entry.Matches(current, kind)) throw new InvalidDataException("Receipt contract mismatch.");
                        records.Add(kind, entry);
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        failures.Add(kind, ReceiptState.Rejected);
                        log($"Command receipt rejected for {kind}: {error.Message}");
                    }
                }
                return new(current, ReloadEvidenceSet.Empty, records.ToImmutable(), failures.ToImmutable());
            }

            internal ReloadHistory Discover(string root, GameIdentity current, AdvancedReview live, CancellationToken token)
            {
                if (reader != current || !current.ReadOnly) return this;
                var records = stored.ToBuilder();
                var held = issues.ToBuilder();
                var direct = evidence;
                foreach (var (kind, proof) in Checks)
                    if (proof.Imported(current)) direct = direct.Without(kind);
                PriorTrials.Discover(root, "command-receipts", current, live, Enum.GetValues<AdvancedTrial>()
                    .Where(k => AdvancedTrialPolicy.ReloadCommand(k).HasValue && !direct.Checks.ContainsKey(k)), records, held, token);
                return new(current, direct, records.ToImmutable(), held.ToImmutable());
            }

            internal ReloadHistory Remember(ReloadRun run)
            {
                var completed = run.Completed ?? throw new InvalidOperationException(L.Compatibility.Unavailable);
                var previous = ForProcess(completed.Reader);
                var kind = completed.Evidence.Kind;
                return new(completed.Reader, previous.evidence.Add(completed.Reader, completed.Evidence),
                    previous.stored.Remove(kind), previous.issues.Remove(kind));
            }

            internal ReloadHistory Without(AdvancedTrial kind) =>
                new(reader, evidence.Without(kind), stored.Remove(kind), issues.Remove(kind));

            // A confirmed retry supersedes an older pass before any live change.
            // On interruption there must not be a reusable copy on disk.
            internal void Withdraw(string root, GameIdentity current, AdvancedTrial kind)
            {
                if (this != ForProcess(current)) throw new InvalidOperationException(L.Errors.StateMoved);
                PriorTrials.Withdraw(root, current, kind, ReloadStore.Location(root, current, kind));
            }

            internal void RequireSource(string root, GameIdentity current, AdvancedTrial kind)
            {
                if (reader != current || !Checks.TryGetValue(kind, out var proof))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                if (!proof.Imported(current)) return;
                if (!stored.TryGetValue(kind, out var entry) || entry.Fingerprint != proof.Fingerprint)
                    throw new InvalidDataException("Missing original verification.");
                PriorTrials.RequireOriginal(current, kind, ReloadStore.Location(root, current, kind), entry);
            }

            internal ReloadHistory Save(string root, ReloadRun run, AdvancedTrial kind, Action<string> log)
            {
                if (reader is not { } current || !Checks.TryGetValue(kind, out var proof))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                if (run.Completed is { } completed && completed.Reader == current && completed.Evidence == proof)
                    return Persist(root, current, proof, true, log);
                if (run.Completed is null && run.Executed && stored.ContainsKey(kind))
                    return Persist(root, current, proof, false, log);
                return this;
            }

            private ReloadHistory Persist(string root, GameIdentity current, ReloadEvidence proof, bool completed, Action<string> log)
            {
                var kind = proof.Kind;
                ReloadRecord entry;
                try
                {
                    // A normal use cannot create, upgrade or renew a receipt.
                    entry = completed ? ReloadRecord.Create(current, proof) : stored[kind];
                    if (entry.ExeHash == current.ExeHash ? !entry.Matches(current, kind) :
                        completed || !entry.ValidFor(current, kind) || entry.Fingerprint is null ||
                        entry.Fingerprint != proof.Fingerprint)
                        throw new InvalidDataException("Receipt contract mismatch.");
                    PriorTrials.Restore(root, current, kind, ReloadStore.Location(root, current, kind), entry);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    log($"Command receipt not saved for {kind}: {error.Message}");
                    // Only a trial completed here can outlive a failed disk write.
                    return new(current, proof.Imported(current) ? evidence.Without(kind) : evidence,
                        stored.Remove(kind), issues.SetItem(kind, ReceiptState.SaveFailed));
                }
                return new(current, evidence, stored.SetItem(kind, entry), issues.Remove(kind));
            }

            internal ReloadHistory Recheck(GameIdentity current, AdvancedReview live)
            {
                if (this != ForProcess(current)) throw new InvalidOperationException(L.Errors.StateMoved);
                var next = evidence;
                foreach (var (kind, proof) in Checks)
                    if (proof.Imported(current) && (!stored.TryGetValue(kind, out var entry) ||
                        entry.ExeHash != proof.Fingerprint!.Source || entry.Fingerprint != proof.Fingerprint))
                        next = next.Without(kind);
                foreach (var (kind, record) in stored)
                {
                    bool previous = record.ExeHash != current.ExeHash;
                    var fresh = previous ? record.RebindPrevious(current, kind, live) : record.Rebind(current, kind, live);
                    if (fresh is null) next = next.Without(kind);
                    else if (fresh is not null && !next.Checks.ContainsKey(kind)) next = next.Add(current, fresh);
                }
                return next == evidence ? this : new(current, next, stored, issues);
            }

            internal IEnumerable<AdvancedTrial> Unmatched => stored.Keys.Except(Checks.Keys);
        }
    }
}
#endif
