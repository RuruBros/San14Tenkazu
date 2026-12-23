namespace San14Tenkazu;

internal sealed record AutomaticGameAccess(Func<GameIdentity?> Find, Func<GameIdentity, bool> Same,
    Func<GameIdentity, RuntimeRuleSettings?> ReadRules, Func<GameIdentity, bool> DataReady,
    Func<GameIdentity, RuntimeRuleSettings, string, bool> Prepare,
    Func<GameIdentity, GameSessionObservation>? Session = null)
{
    internal static readonly AutomaticGameAccess Live = new(
        () => GameMemory.IsRunning() ? GameMemory.FindGame() : null, GameMemory.IsSameGame,
        GameMemory.ReadRuntimeRules, id => GameMemory.TryReadCurrentLayout(id) is not null,
        GameMemory.TryPrepareRuntimeRulesAutomatically, GameMemory.ReadSession);
}

internal enum AutomaticGamePhase { Absent, Starting, RulesApplied, Connect, Unsupported, SessionWaiting }
internal sealed record AutomaticGameObservation(GameIdentity? Identity, AutomaticGamePhase Phase, GameSessionObservation? Session = null);

// Called serially. Cache EXE verification per process, never per polling interval.
// Readiness is an observed table state, not proof that no load has previously occurred.
internal sealed class AutomaticGameSettings(AutomaticGameAccess access)
{
    private GameIdentity? observed;
    internal GameIdentity? Observed => observed;
    private RuntimeRulePreference? prepared;
    internal AutomaticGameObservation Poll(RuntimeRulePreference? preference, Func<GameIdentity, string> receipt,
        Func<bool> intentCurrent, CancellationToken cancellationToken)
        => Poll(_ => preference, receipt, (_, _) => intentCurrent(), cancellationToken);

    internal AutomaticGameObservation Poll(Func<GameIdentity, RuntimeRulePreference?> preferenceFor, Func<GameIdentity, string> receipt,
        Func<GameIdentity, RuntimeRulePreference?, bool> intentCurrent, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (observed is not { } cached || !access.Same(cached))
        { observed = access.Find(); prepared = null; }
        if (observed is not { } identity) return new(null, AutomaticGamePhase.Absent);
        if (!RuntimeRuleBuildProfile.Supports(identity))
        {
            if (identity.Verified && identity.Edition is null)
                throw new InvalidDataException(L.RuntimeErrors.PreferenceBuildChanged);
            if (identity.SessionLayout is null) return new(identity, AutomaticGamePhase.Unsupported);
            var readOnlySession = access.Session?.Invoke(identity);
            if (readOnlySession is not { IsPlaying: true }) return new(identity, AutomaticGamePhase.SessionWaiting, readOnlySession);
            return new(identity, access.DataReady(identity) ? AutomaticGamePhase.Connect : AutomaticGamePhase.Starting, readOnlySession);
        }
        var preference = preferenceFor(identity);
        preference?.CheckBuild(identity.ExeHash);
        // A saved option held back for this build must not prevent a basic connection.
        if (preference != null && identity.Modules?.Allows(preference.Settings) != true) preference = null;
        var session = access.Session?.Invoke(identity);
        AutomaticGameObservation Ready() => new(identity,
            session is { IsPlaying: false } ? AutomaticGamePhase.SessionWaiting : AutomaticGamePhase.Connect, session);
        // Raw tables also exist at the title. Keep their presence as the code-only
        // preparation guard, but require the active game state before connecting.
        if (access.DataReady(identity)) return Ready();
        if (preference is null) return new(identity, AutomaticGamePhase.Starting);
        var rules = access.ReadRules(identity);
        if (rules is null) return new(identity, AutomaticGamePhase.Starting);
        if (rules == preference.Settings) { prepared = preference; return new(identity, AutomaticGamePhase.RulesApplied); }
        if (prepared == preference) throw new InvalidDataException(L.Preparation.ChangedRules);
        // Only an original startup state is eligible for code-only preparation. A loaded
        // world uses the ordinary paused transaction, including experience conversion.
        if (rules != RuntimeRuleSettings.Original && (prepared is null || rules != prepared.Settings))
            throw new InvalidDataException(L.Preparation.ChangedRules);
        cancellationToken.ThrowIfCancellationRequested();
        if (!intentCurrent(identity, preference)) throw new InvalidOperationException(L.Rules.ProfileMoved);
        if (!access.Same(identity)) throw new InvalidOperationException(L.Errors.ProcessChanged);
        if (!access.Prepare(identity, preference.Settings, receipt(identity)))
        {
            session = access.Session?.Invoke(identity);
            return Ready();
        }
        if (!access.Same(identity) || access.ReadRules(identity) != preference.Settings)
            throw new InvalidDataException(L.Preparation.VerificationFailed);
        prepared = preference;
        return new(identity, AutomaticGamePhase.RulesApplied);
    }
}
