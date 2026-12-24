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
#endif
            throw new InvalidOperationException(L.Compatibility.Unavailable);
        }
    }
}
