namespace San14Tenkazu;

// The report is an observation, never an input to production authorization.
internal enum AdvancedAccess { Blocked, RegisteredChecks, SessionChecks }
internal enum IsolationState { NotSupported, NotMatched, MissingInput, Changed, OriginalRequired, Failed, Restored }
internal enum LiveCheckState { NotRun, Failed, Passed, Unconfirmed, ReloadRequired, ReloadObserved }
internal enum AdvancedTrial
{
    Ai, Extension, Runtime, Calendar, Camera, Season, Rain, Snow,
    OwnedItems, Alliance, GiveBase, Captivity, Transfer, Revival, Independence, Surrender, Demo
}

internal sealed record IsolationResult(IsolationState State, int Completed = 0, string? Failure = null)
{
    internal static readonly IsolationResult Unsupported = new(IsolationState.NotSupported);
    internal static readonly IsolationResult Skipped = new(IsolationState.NotMatched);
}

internal sealed record AdvancedVerification(AdvancedAccess Access, IsolationResult Isolation,
    LiveCheckState LiveExecution, LiveCheckState LiveRecovery)
{
    internal static AdvancedVerification Inspect(GameIdentity reader, AdvancedCheck check, IsolationResult isolated)
    {
        bool registered = reader.Edition is not null && GameCapabilities.Inspect(reader, check.Feature).CanAttempt;
        if (check.Feature == GameFeature.GameCalls)
            registered &= check.Command is { } command && GameCommandProfile.Supports(reader, command);
        return new(registered ? AdvancedAccess.RegisteredChecks : AdvancedAccess.Blocked,
            check.State == AdvancedState.Matched ? isolated : IsolationResult.Skipped,
            LiveCheckState.NotRun, LiveCheckState.NotRun);
    }
}
