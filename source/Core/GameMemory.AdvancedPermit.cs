namespace San14Tenkazu;

internal static partial class GameMemory
{
    // No deserialization, profile registration or process-wide cache. A permit
    // stays attached to one derived identity, not the editor's base connection.
    internal sealed partial class AdvancedPermit
    {
        private readonly GameIdentity data;
        private readonly AdvancedTrial kind;
        private volatile bool revoked;
        private readonly GameSnapshot? testStart;
        private readonly TrialFingerprint? sourceFingerprint;
        private readonly string? resources;
        internal void RequireTestState(GameSnapshot current)
        {
            if (testStart is { } start && (current.Date != start.Date || current.Hour != start.Hour ||
                !current.SamePlayerAs(start)))
                throw new InvalidOperationException(L.Errors.StateMoved);
        }
        internal bool Testing { get; }
        internal bool Restoring { get; private init; }
        internal GameIdentity Identity => data with { Permit = this };

        private AdvancedPermit(GameIdentity data, AdvancedTrial kind, GameSnapshot? start = null,
            TrialFingerprint? fingerprint = null, string? resources = null)
            => (this.data, this.kind, Testing, testStart, sourceFingerprint, this.resources) =
                (data, kind, start is not null, start, fingerprint, resources);

        internal void Revoke() => revoked = true;
        internal GameCommand? BoundCommand(GameIdentity id) =>
            Testing && Allows(id, kind) ? AdvancedTrialPolicy.ReloadCommand(kind) : null;
        internal bool Allows(GameIdentity id, AdvancedTrial target) =>
            !revoked && kind == target && id == Identity && ReferenceEquals(id.DataProfile, data.DataProfile);

        internal void RequireCurrent(GameIdentity id, GameLayout layout, GameSessionObservation? session)
        {
            if (!Allows(id, kind) || data.DataProfile?.Scope is not { InspectionOnly: false } scope)
                throw new InvalidOperationException(L.Compatibility.Unavailable);
            scope.Require(id, layout, session);
        }

        internal void RequireCode()
        {
            IntPtr handle = OpenRead(data.ProcessId);
            try { RequireCode(handle); }
            finally { CloseHandle(handle); }
        }

        internal void RequireCode(IntPtr handle, RuntimeRuleSettings? owned = null, ulong allocation = 0)
        {
            if (revoked) throw new InvalidOperationException(L.Compatibility.Unavailable);
#if LOCAL_DEVELOPER
            if (Restoring) return;
            try
            {
                if (sourceFingerprint is null) throw new InvalidDataException("Missing trial fingerprint.");
                var reader = data.DataProfile!.Scope!.Reader;
                if (featureSource is { } origin)
                    PriorTrials.RequireOriginal(reader, kind, origin.Path, origin.Entry);
                var measured = OpenTrialImage(reader, handle, owned, allocation).Measure(kind);
                if (!sourceFingerprint.MatchesLive(reader, kind, measured) || revoked)
                    throw new InvalidDataException(L.Connection.EditCodeChanged);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Revoke();
                throw new InvalidOperationException(L.Connection.EditCodeChanged, error);
            }
#else
            throw new InvalidOperationException(L.Compatibility.Unavailable);
#endif
        }

#if LOCAL_DEVELOPER
        private (string Path, FeatureRecord Entry)? featureSource { get; init; }
        private void RequireEvidence(AdvancedReview report)
        {
            if (!revoked && sourceFingerprint is not null && !report.FingerprintFailures.ContainsKey(kind) &&
                sourceFingerprint.MatchesLive(data.DataProfile!.Scope!.Reader, kind, report.Fingerprints.GetValueOrDefault(kind))) return;
            Revoke();
            throw new InvalidDataException(L.Connection.EditCodeChanged);
        }

        // Only a completed live trial can create a receipt. A reissued
        // permission can never certify itself or extend a past trial.
        private AdvancedReview? verifiedTrial;
        private TrialFingerprint? verifiedFingerprint;
        // No callbacks can supply a successful test result.
        // The temporary identity cannot escape through the journal or be used
        // by a normal edit. Release and re-sampling must both complete first.
        internal static AdvancedPermit Verify(CompatibilityReview review, AdvancedReview baseline, GameIdentity reader,
            GameLayout layout, GameSnapshot expected, AdvancedTrial kind, Action<object> record,
            string journal, SelectorSample? selector)
        {
            if (!AdvancedTrialPolicy.Candidate(review, reader, layout, expected, baseline, kind))
                throw new InvalidOperationException(L.Compatibility.Unavailable);
            var data = reader.ForData(review);
            var temporary = new AdvancedPermit(data, kind, expected, baseline.Fingerprints.GetValueOrDefault(kind));
            var id = temporary.Identity;
            void Confirm(AdvancedReview evidence)
            {
                var snapshot = ReadSnapshot(id, layout, expected);
                temporary.RequireCurrent(id, layout, snapshot.Session);
                if (snapshot.Date != expected.Date || snapshot.Hour != expected.Hour || !snapshot.SamePlayerAs(expected) ||
                    !AdvancedTrialPolicy.Candidate(review, reader, layout, snapshot, evidence, kind) ||
                    kind == AdvancedTrial.Extension && (selector is null || InspectSelector(reader, journal) != selector) ||
                    kind == AdvancedTrial.Runtime && snapshot.RuntimeRules != RuntimeRuleSettings.Original)
                    throw new InvalidOperationException(L.Errors.StateMoved);
            }

            try
            {
                var before = ReviewAdvanced(reader, layout, review.Scope.PlayState, CancellationToken.None);
                if (!AdvancedTrialPolicy.SameEvidence(baseline, before, kind))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                Confirm(before);
                record(new { stage = "scope-checked", reader.ProcessId, reader.StartTimeUtc, reader.ExeHash,
                    reader.ModuleBase, review.Scope.PlayState, group = kind.ToString(), before.ReferenceId });
                int completed;
                switch (kind)
                {
                    case AdvancedTrial.Ai:
                        completed = RoundTripProfiledAi(id, layout, expected, record);
                        break;
                    case AdvancedTrial.Extension:
                        RoundTripNovemberAiExtension(id, layout, LoadProfiledAi(id).Trees, AiBuildProfile.NovemberStock, record);
                        completed = 1;
                        break;
                    case AdvancedTrial.Runtime:
                        completed = RoundTripProfiledRuntimeRules(id, layout, expected, record);
                        break;
                    case AdvancedTrial.Calendar:
                    case AdvancedTrial.Camera:
                        completed = RoundTripCommand(id, layout, expected, kind, record);
                        break;
                    default: throw new ArgumentOutOfRangeException(nameof(kind));
                }

                var after = ReviewAdvanced(reader, layout, review.Scope.PlayState, CancellationToken.None);
                if (completed != AdvancedTrialPolicy.Expected(kind) || !AdvancedTrialPolicy.SameEvidence(before, after, kind))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                Confirm(after);
                record(new { stage = "verified-and-restored", group = kind.ToString(), completed, after.CheckedUtc,
                    rows = after.Checks.Where(c => AdvancedTrialPolicy.Includes(kind, c)).Select(c => new { c.Feature, c.Extension, c.Evidence }) });
                return new(data, kind, fingerprint: after.Fingerprints.GetValueOrDefault(kind))
                {
                    verifiedTrial = after,
                    verifiedFingerprint = TrialFingerprint.Stable(kind, before, after)
                };
            }
            finally { temporary.Revoke(); }
        }
#endif
    }
}
