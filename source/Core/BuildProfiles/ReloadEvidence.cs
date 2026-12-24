using System.Collections.Immutable;

namespace San14Tenkazu;

internal enum ReloadAvailability { Ready, NeedsPlayer, NeedsDemo, NoTarget, Changed, Unavailable, RestartRequired }

// This value is evidence only. It contains no game addresses from the restored
// world, target, permit, or snapshot. The live issuer owns its own collection.
internal sealed record ReloadEvidence(AdvancedTrial Kind, DateTime CheckedUtc, AdvancedCheck Check)
{
    internal TrialFingerprint? Fingerprint { get; init; }
    internal bool Imported(GameIdentity reader) => Fingerprint is { } stamp && stamp.Source != reader.ExeHash;

    internal static ReloadEvidence FromRecovery(GameIdentity reader, AdvancedTrial kind, CommandRecovery recovery,
        AdvancedReview before, AdvancedReview restored)
    {
        if (!recovery.ConfirmedFor(reader) || AdvancedTrialPolicy.ReloadCommand(kind) is null ||
            !TrialFingerprint.Current(reader, kind, before) || !AdvancedTrialPolicy.SameEvidence(before, restored, kind))
            throw new InvalidOperationException(L.Errors.StateMoved);
        return new(kind, restored.CheckedUtc, restored.Checks.Single(row => AdvancedTrialPolicy.Includes(kind, row)))
        {
            Fingerprint = before.Fingerprints[kind]
        };
    }

    internal ReloadAvailability Inspect(GameIdentity reader, GameLayout layout, GameSnapshot state,
        CompatibilityReview? review, AdvancedReview current)
    {
        if (AdvancedTrialPolicy.ReloadCommand(Kind) is not { } command || reader.Permit is not null ||
            state.Pace != GamePace.Paused || CommandWorld.Play(state) == 0 || state.Date is null ||
            state.Hour is < 0 or > 23 || state.PlayerForce < 0)
            return ReloadAvailability.Unavailable;
        var proof = new AdvancedReview(GameBuildProfiles.NovemberNative.Id, BuildAdapter.November2026, CheckedUtc, [Check]);
        if (!AdvancedTrialPolicy.SameChecks(proof, current, Kind) || !TrialFingerprint.Current(reader, Kind, current) ||
            Fingerprint is not { } stamp || !stamp.MatchesLive(reader, Kind, current.Fingerprints.GetValueOrDefault(Kind)))
            return ReloadAvailability.Changed;
        if (!AdvancedTrialPolicy.PlayerEligible(state, Kind))
            return Kind == AdvancedTrial.Demo ? ReloadAvailability.NeedsDemo : ReloadAvailability.NeedsPlayer;
        bool eligible = reader.ReadOnly
            ? review is not null && AdvancedTrialPolicy.Candidate(review, reader, layout, state, current, Kind)
            : review is null && reader.Edition?.Native == GameBuildProfiles.NovemberNative &&
                GameCommandProfile.Supports(reader, command);
        return eligible ? ReloadAvailability.Ready : ReloadAvailability.Unavailable;
    }
}

// Immutable snapshots allow the UI to discard late results from a superseded
// connection. The reader is the base process identity, never a scoped identity.
internal sealed class ReloadEvidenceSet
{
    internal static readonly ReloadEvidenceSet Empty = new(null, ImmutableDictionary<AdvancedTrial, ReloadEvidence>.Empty);
    private readonly GameIdentity? reader;
    internal ImmutableDictionary<AdvancedTrial, ReloadEvidence> Checks { get; }

    private ReloadEvidenceSet(GameIdentity? reader, ImmutableDictionary<AdvancedTrial, ReloadEvidence> checks)
        => (this.reader, Checks) = (reader, checks);

    internal ReloadEvidenceSet ForProcess(GameIdentity? current) =>
        current is not null && current == reader ? this : Empty;

    internal ReloadEvidenceSet Add(GameIdentity id, ReloadEvidence proof)
    {
        if (id.Permit is not null || id.DataProfile?.Scope is not null ||
            (id.Edition ?? CompatibilityReview.ReaderEdition(id))?.Native != GameBuildProfiles.NovemberNative ||
            AdvancedTrialPolicy.ReloadCommand(proof.Kind) is null || !AdvancedTrialPolicy.Includes(proof.Kind, proof.Check))
            throw new InvalidOperationException(L.Compatibility.Unavailable);
        return new(id, ForProcess(id).Checks.SetItem(proof.Kind, proof));
    }

    internal ReloadEvidenceSet Without(AdvancedTrial kind)
    {
        if (!Checks.ContainsKey(kind)) return this;
        return Checks.Count == 1 ? Empty : new(reader, Checks.Remove(kind));
    }
}
