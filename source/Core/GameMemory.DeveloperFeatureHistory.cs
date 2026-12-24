#if LOCAL_DEVELOPER
using System.Collections.Immutable;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        internal sealed class FeatureHistory
        {
            private readonly GameIdentity? reader;
            private readonly ImmutableDictionary<AdvancedTrial, ReceiptState> issues;
            internal ImmutableDictionary<AdvancedTrial, FeatureRecord> Records { get; }

            private FeatureHistory(GameIdentity? reader, ImmutableDictionary<AdvancedTrial, FeatureRecord> records,
                ImmutableDictionary<AdvancedTrial, ReceiptState> issues) =>
                (this.reader, Records, this.issues) = (reader, records, issues);

            internal static readonly FeatureHistory Empty = new(null, ImmutableDictionary<AdvancedTrial, FeatureRecord>.Empty,
                ImmutableDictionary<AdvancedTrial, ReceiptState>.Empty);

            internal bool For(GameIdentity current) => reader == current && ReloadRecord.Supports(current);
            internal ReceiptState Status(AdvancedTrial kind) => Records.TryGetValue(kind, out var entry)
                ? entry.ExeHash == reader?.ExeHash ? ReceiptState.Stored : ReceiptState.Previous
                : issues.GetValueOrDefault(kind);

            internal FeatureHistory Discover(string root, GameIdentity current, AdvancedReview live, CancellationToken token)
            {
                if (!For(current) || !current.ReadOnly) return this;
                var records = Records.ToBuilder();
                var held = issues.ToBuilder();
                PriorTrials.Discover(root, "feature-receipts", current, live, FeatureRecord.Kinds, records, held, token);
                return new(current, records.ToImmutable(), held.ToImmutable());
            }

            internal static string PathFor(string root, GameIdentity current, AdvancedTrial kind)
            {
                if (!ReloadRecord.Supports(current) || !FeatureRecord.Kinds.Contains(kind))
                    throw new InvalidDataException(L.Compatibility.Unavailable);
                return Path.Combine(root, "compatibility", "feature-receipts", current.ExeHash, kind + ".dpapi");
            }

            internal static FeatureHistory Open(string root, GameIdentity current, Action<string> log)
            {
                if (!ReloadRecord.Supports(current)) return Empty;
                var records = Empty.Records.ToBuilder();
                var rejected = Empty.issues.ToBuilder();
                foreach (var kind in FeatureRecord.Kinds)
                {
                    try
                    {
                        var row = ReloadStore.ReadValue<FeatureRecord>(PathFor(root, current, kind));
                        if (row is null) continue;
                        if (!row.Matches(current, kind)) throw new InvalidDataException("Feature contract mismatch.");
                        records.Add(kind, row);
                    }
                    catch (Exception error) when (error is not OutOfMemoryException)
                    {
                        rejected.Add(kind, ReceiptState.Rejected);
                        log($"Feature receipt rejected for {kind}: {error.Message}");
                    }
                }
                return new(current, records.ToImmutable(), rejected.ToImmutable());
            }

            internal FeatureHistory Withdraw(string root, GameIdentity current, AdvancedTrial kind)
            {
                if (!For(current)) throw new InvalidOperationException(L.Errors.StateMoved);
                PriorTrials.Withdraw(root, current, kind, PathFor(root, current, kind));
                return new(current, Records.Remove(kind), issues.Remove(kind));
            }

            // The registered path cannot issue permissions. For an unregistered
            // game only the permit returned by the actual round trip has a
            // verifiedTrial. Rechecks and diagnostic reports cannot create one.
            internal FeatureHistory Save(string root, GameIdentity current, AdvancedTrial kind,
                AdvancedReview? baseline, int completed, AdvancedPermit? permit, VisualSession? visual, Action<string> log,
                AdvancedReview? registeredConfirmation = null)
            {
                if (!For(current) || !FeatureRecord.Kinds.Contains(kind)) return this;
                try
                {
                    if (baseline is null || AdvancedTrialPolicy.IsVisual(kind) != (visual is not null) ||
                        visual is not null && (visual.Kind != kind || !visual.Executed || !visual.Recovered ||
                            !visual.Confirmed || visual.Screen?.Passed != true || visual.Verified is null))
                        throw new InvalidOperationException("Incomplete feature trial.");
                    var fresh = visual?.Verified ?? baseline;
                    if (current.ReadOnly)
                    {
                        if (permit is null || permit.Testing || !permit.Allows(permit.Identity, kind) ||
                            permit.data.DataProfile?.Scope?.Reader != current || permit.verifiedTrial is not { } verified ||
                            visual is not null && verified != visual.Verified)
                            throw new InvalidOperationException("Missing authenticated trial.");
                        fresh = verified;
                    }
                    else if (permit is not null || current.Edition?.Native != GameBuildProfiles.NovemberNative)
                        throw new InvalidOperationException("Wrong registered edition.");
                    if (!AdvancedTrialPolicy.SameEvidence(baseline, fresh, kind))
                        throw new InvalidOperationException("Feature evidence changed.");
                    var stamp = visual is not null ? visual.Fingerprint : current.ReadOnly ? permit?.verifiedFingerprint :
                        registeredConfirmation is null ? null : TrialFingerprint.Stable(kind, baseline, registeredConfirmation);
                    if (stamp is null || stamp != baseline.Fingerprints.GetValueOrDefault(kind))
                        throw new InvalidDataException("Missing or unstable trial fingerprint.");
                    var entry = FeatureRecord.Create(current, kind, fresh, completed, visual?.ResourceStamp, visual?.Screen);
                    PriorTrials.Restore(root, current, kind, PathFor(root, current, kind), entry);
                    return new(current, Records.SetItem(kind, entry), issues.Remove(kind));
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    log($"Feature receipt not saved for {kind}: {error.Message}");
                    return new(current, Records.Remove(kind), issues.SetItem(kind, ReceiptState.SaveFailed));
                }
            }

            // A display operation may put back only its original protected
            // history and only once both controllers have stopped cleanly.
            internal FeatureHistory RestoreAfterUse(string root, GameIdentity current, VisualSession run, Action<string> log)
            {
                if (!For(current) || !run.Recovered || !Records.TryGetValue(run.Kind, out var previous)) return this;
                try
                {
                    PriorTrials.Restore(root, current, run.Kind, PathFor(root, current, run.Kind), previous);
                    return this;
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    log($"Feature receipt not restored for {run.Kind}: {error.Message}");
                    return new(current, Records.Remove(run.Kind), issues.SetItem(run.Kind, ReceiptState.SaveFailed));
                }
            }
        }
    }
}
#endif
