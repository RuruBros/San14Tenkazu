using WT = System.Windows.Threading;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private readonly WT.DispatcherTimer automaticGameTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly CancellationTokenSource automaticGameCancellation = new();
    private readonly AutomaticGameAccess automaticGameAccess;
    private readonly AutomaticGameSettings automaticGameSettings;
    private readonly Func<Task> automaticConnect;
    private bool automaticGameChecking, automaticGameConnecting, automaticGameCloseRequested;
    private GameIdentity? automaticGameFailure;
    private RuntimeRulePreference? automaticFailedPreference;
    private string automaticNotice = "";
    private string automaticPendingEvidence = "";

    private void AutomaticPendingEditsNotice()
    {
        string evidence = $"Automatic reconnection blocked: lists={lists.Pending}, ai={aiView?.Pending == true}, registered={registeredEditor?.HasPending == true}, sessionDataUnavailable={sessionDataUnavailable}, activeCard={OpenEditor?.Target}, disconnectedCards=[{string.Join(", ", disconnectedEditors.Select(card => card.Target))}], cachedCards=[{string.Join(", ", Editors.Where(card => card.Pending > 0).Select(card => $"{card.Target}:{card.Pending}"))}]";
        if (automaticPendingEvidence != evidence) { automaticPendingEvidence = evidence; AddLog(evidence); }
        AutomaticNotice(L.AutomaticSettings.PendingEdits);
    }

    private void AutomaticNotice(string message)
    {
        status.Text = message;
        if (automaticNotice != message) { automaticNotice = message; AddLog(message); }
    }

    private async Task PollAutomaticGameAsync()
    {
        if (automaticGameChecking || busy || refreshing || runtimeRulesChecking || runtimeRulesChanging
            || environmentChecking || environmentChanging || seasonClosing || seasonDisconnecting
            || gamePreparationCancellation is not null || automaticGameCancellation.IsCancellationRequested) return;
        automaticGameChecking = true;
        GameIdentity? candidate = null;
        RuntimeRulePreference? preference = null;
        try
        {
            if (game is { } connected && await Task.Run(() => automaticGameAccess.Same(connected))) return;
#if LOCAL_DEVELOPER
            if (game is not null) ObserveReloadProcess(null);
#endif
            if (game is not null && (HasPendingEdits || registeredEditor?.HasPending == true))
            { AutomaticPendingEditsNotice(); return; }
            if (game is not null && !await DisconnectAsync(L.AutomaticSettings.Waiting)) return;
            if (automaticGameFailure is { } failed && await Task.Run(() => automaticGameAccess.Same(failed)))
            {
                // An unregistered executable has no runtime preference file to watch.
                if (failed.Edition is null) return;
                preference = runtimeRuleFile.For(failed).Read();
                if (preference == automaticFailedPreference) return;
            }
            var observation = await Task.Run(() => automaticGameSettings.Poll(id =>
                {
                    candidate = id;
                    preference = runtimeRuleFile.For(id).Read();
                    return preference;
                }, id => runtimeRuleFile.For(id).ReceiptPath(id),
                (id, expected) => runtimeRuleFile.For(id).Read() == expected, automaticGameCancellation.Token));
            if (automaticGameCancellation.IsCancellationRequested) return;
            candidate = observation.Identity;
#if LOCAL_DEVELOPER
            ObserveReloadProcess(candidate);
#endif
            if (candidate is {} observed && observation.Session is {} session) ObserveSession(observed, session);
            switch (observation.Phase)
            {
                case AutomaticGamePhase.Absent:
                    automaticGameFailure = null; compatibilityNotice = null; AutomaticNotice(L.AutomaticSettings.Waiting); break;
                case AutomaticGamePhase.Starting:
                    AutomaticNotice(L.AutomaticSettings.Starting); break;
                case AutomaticGamePhase.RulesApplied:
                    AutomaticNotice(L.AutomaticSettings.RulesApplied); break;
                case AutomaticGamePhase.SessionWaiting:
                    automaticGameFailure = null;
                    AutomaticNotice(observation.Session?.WaitingMessage ?? L.Connection.SessionWaiting); break;
                case AutomaticGamePhase.Unsupported:
                    if (candidate is {} unsupported)
                        AddLog($"Unsupported game executable: PID={unsupported.ProcessId}, SHA-256={unsupported.ExeHash}");
                    compatibilityNotice = L.Connection.BuildUnsupported;
                    AutomaticNotice(L.Connection.BuildUnsupported);
                    automaticGameFailure = candidate; automaticFailedPreference = preference;
                    break;
                case AutomaticGamePhase.Connect:
                    if (HasPendingEdits || registeredEditor?.HasPending == true) { AutomaticPendingEditsNotice(); break; }
                    automaticPendingEvidence = "";
                    automaticGameConnecting = true;
                    try { await automaticConnect(); }
                    finally { automaticGameConnecting = false; }
                    if (game != candidate && !connectionWaitingForSession) { automaticGameFailure = candidate; automaticFailedPreference = preference; }
                    else { automaticGameFailure = null; automaticNotice = ""; }
                    break;
            }
        }
        catch (OperationCanceledException) when (automaticGameCancellation.IsCancellationRequested) { }
        catch (Exception error)
        {
            // Find can fail before an identity is available; deduplicate the notice then retry.
            automaticGameFailure = candidate ?? automaticGameSettings.Observed;
            automaticFailedPreference = preference;
            AutomaticNotice(L.AutomaticSettings.Failed + " " + error.Message);
        }
        finally
        {
            automaticGameChecking = false; UpdateControls();
            // The window close that arrived during this poll (OnEditorClosing) goes through now.
            if (automaticGameCloseRequested) { automaticGameCloseRequested = false; Close(); }
        }
    }
}
