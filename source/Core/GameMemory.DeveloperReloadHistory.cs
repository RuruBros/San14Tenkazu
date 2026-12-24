#if LOCAL_DEVELOPER
using System.Collections.Immutable;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        internal sealed record ReloadGrants(ReloadHistory History,
            ImmutableDictionary<AdvancedTrial, ReloadAvailability> States,
            ImmutableDictionary<AdvancedTrial, AdvancedPermit> Permits)
        {
            internal void Revoke()
            {
                foreach (var permit in Permits.Values) permit.Revoke();
            }
        }

        // Reconnecting to another save never dispatches a command. Require
        // new code samples, a stable paused world, and the new data scope.
        internal static (AdvancedReview Report, ReloadGrants Grants) ReviewReloads(ReloadHistory history,
            GameIdentity reader, GameLayout layout, GameSnapshot expected, CompatibilityReview? review, CancellationToken token)
        {
            CheckReload(history.Count > 0 && history == history.ForProcess(reader) &&
                expected.Pace == GamePace.Paused && (reader.ReadOnly
                    ? review is not null && review.Scope.Reader == reader && !review.Scope.InspectionOnly &&
                        review.Scope.Matches(reader, layout, expected.Session)
                    : review is null && reader.Edition?.Native == GameBuildProfiles.NovemberNative));
            ulong play = CommandWorld.Play(expected);
            var inspection = new ReloadReader(reader);
            var report = ReviewAdvanced(reader, layout, play, token);
            var sample = inspection.ReadPair(layout, play, false, token);
            CheckReload(CommandWorld.Capture(expected, sample.Catalog) == sample.First);
            return (report, BindReloads(history, reader, layout, sample.State, review, report, inspection, token));
        }

        private static ReloadGrants BindReloads(ReloadHistory history, GameIdentity reader, GameLayout layout,
            GameSnapshot state, CompatibilityReview? review, AdvancedReview report, ReloadReader inspection,
            CancellationToken token, AdvancedTrial? justRestored = null)
        {
            CheckReload(history == history.ForProcess(reader));
            history = history.Recheck(reader, report);
            var states = ImmutableDictionary.CreateBuilder<AdvancedTrial, ReloadAvailability>();
            foreach (var pending in history.Unmatched) states.Add(pending, ReloadAvailability.Changed);
            var id = review is null ? reader : reader.ForData(review);
            foreach (var (kind, proof) in history.Checks)
            {
                token.ThrowIfCancellationRequested();
                var status = proof.Inspect(reader, layout, state, review, report);
                if (status == ReloadAvailability.Ready && kind == AdvancedTrial.Surrender &&
                    !CommandObservation.CompleteSurrenderWorld(layout, state))
                    status = ReloadAvailability.Unavailable;
                // The live trial just checked its exact selected target in the
                // restored snapshot. Other commands must find a new valid plan.
                if (kind == justRestored) CheckReload(status == ReloadAvailability.Ready);
                else if (status == ReloadAvailability.Ready)
                {
                    try
                    {
                        if (ReloadTarget.FirstPlan(state, kind, token) is { } plan)
                        {
                            inspection.CheckList(plan.Target, state, false);
                            inspection.RequirePlan(kind, id, state, plan.Request);
                            inspection.CheckList(plan.Target, state, false);
                        }
                        else status = ReloadAvailability.NoTarget;
                    }
                    catch (Exception error) when (error is InvalidOperationException or InvalidDataException or
                        System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
                    {
                        status = ReloadAvailability.Unavailable;
                    }
                }
                states.Add(kind, status);
            }

            token.ThrowIfCancellationRequested();
            if (states.Values.Contains(ReloadAvailability.Ready)) inspection.RequireFrame();
            inspection.RequireWorld(layout, CommandWorld.Play(state));
            token.ThrowIfCancellationRequested();
            var permits = ImmutableDictionary.CreateBuilder<AdvancedTrial, AdvancedPermit>();
            if (reader.ReadOnly)
            {
                foreach (var (kind, status) in states)
                    if (status == ReloadAvailability.Ready)
                        permits.Add(kind, new AdvancedPermit(id, kind,
                            fingerprint: history.Checks[kind].Fingerprint ?? throw new InvalidDataException("Missing trial fingerprint.")));
            }
            return new(history, states.ToImmutable(), permits.ToImmutable());
        }
    }
}
#endif
