using System.Globalization;
using W = System.Windows;
using WC = System.Windows.Controls;
using WI = System.Windows.Input;
using WM = System.Windows.Media;

namespace San14Tenkazu;

internal sealed record LiveGameReads(Func<GameIdentity, GameLayout> Layout,
    Func<GameIdentity, GameLayout, GameSnapshot?, GameSnapshot> Snapshot)
{
    internal static readonly LiveGameReads Live = new(GameMemory.ReadCurrentLayout, GameMemory.ReadSnapshot);
}

// The connection to the game: finding it, reading it again every two seconds, and AUTO(데모) 플레이.
internal sealed partial class EditorWindow
{
    private string sessionEvidence = "";
    private bool connectionWaitingForSession;
    private bool sessionDataUnavailable;
    private readonly HashSet<EditorCard> disconnectedEditors = [];
    private readonly LiveGameReads liveReads;
    private bool liveRefreshDeferred;
    private bool connectionClosed;

    private void BeginLayoutRecovery(string message)
    {
        if (!layoutRecovering) ++ruleRevision;
        ClearCompatibility();
        layoutRecovering = true;
        status.Text = message;
        UpdateControls();
    }

    private async Task HandleSessionUnavailableAsync(GameIdentity identity, GameSessionObservation session)
    {
        if (game != identity) return;
        var sessionLayout = identity.SessionLayout;
        if (sessionLayout is not null && snapshot?.Session is { } previous && session.IsChildTransitionOf(previous, sessionLayout))
        {
            ObserveSession(identity, session);
            BeginLayoutRecovery(L.Connection.SessionWaiting);
            return;
        }
        await WaitForSessionAsync(identity, session);
    }

    private bool AcceptLiveSnapshot(GameIdentity identity, GameLayout found, GameSnapshot data)
    {
        if (data.Session is { } session) ObserveSession(identity, session);
        bool replaced = !layout!.SameStorage(found);
        if (replaced || PlayState(snapshot) != PlayState(data)) ClearAdvancedReview();
#if LOCAL_DEVELOPER
        if (snapshot is { } previous && (previous.PlayerForce != data.PlayerForce ||
            previous.DemoFlag != data.DemoFlag || previous.Date != data.Date && reloadStates.ContainsValue(ReloadAvailability.NoTarget)))
            ClearReloadAccess();
#endif
        if (replaced) undoHistory.RemoveAll(h => h.Rule is null);
        if (compatibilityReview is { } review && !review.Scope.Matches(identity, found, data.Session))
            ClearCompatibility();
        layout = found;
        if (layoutRecovering)
            status.Text = ConnectedStatus(identity);
        layoutRecovering = false;
        snapshot = data;
        map.SetSnapshot(data);
        MergeSnapshot();
        ObservePlayerForce(data);
        return replaced;
    }

    private void ObserveSession(GameIdentity identity, GameSessionObservation session)
    {
#if LOCAL_DEVELOPER
        ObserveReloadProcess(identity);
        ObserveNativeSuiteSession(identity, session);
#endif
        string evidence = $"Game session: PID={identity.ProcessId}, startUtc={identity.StartTimeUtc:O}, SHA-256={identity.ExeHash}, {session.Evidence}";
        if (sessionEvidence == evidence) return;
        sessionEvidence = evidence;
        AddLog(evidence);
    }

    private async Task WaitForSessionAsync(GameIdentity identity, GameSessionObservation session)
    {
        ObserveSession(identity, session);
        connectionWaitingForSession = true;
        ClearAdvancedReview();
        // Keep the card whose draft is tracked now. When disconnecting failed and live reads recovered, the flag is
        // still set while the user opens another card; that card's draft must be retained as well.
        if (OpenEditor is { Pending: > 0 } open) disconnectedEditors.Add(open);
        sessionDataUnavailable = true;
        // Invalidate in-flight rule reads and remove live data immediately, even if
        // native cleanup needs a retry. Drafts are retained until explicit discard.
        layoutRecovering = true;
        snapshot = null;
        writesAllowed = false;
        ResetRules();
        map.SetSnapshot(null);
        map.HideEditors();
        FillLists();
        demoNoticed = false;
        if (!await DisconnectAsync(null) && !connectionClosed && game is not null) liveTimer.Start();
        compatibilityNotice = session.WaitingMessage;
        AutomaticNotice(session.WaitingMessage);
    }

    private string ConnectedStatus(GameIdentity identity) => identity.DataProfile is not null
        ? (writesAllowed ? L.Connection.ProfileEditing : L.Connection.ProfileReadOnly)
        : (writesAllowed ? L.Connection.Ready : L.Connection.ReadyReadOnly);

    private bool IsActiveConnection(GameIdentity identity) =>
        !connectionClosed && !seasonClosing && !seasonDisconnecting && !layoutRecovering && game == identity;

    private async Task ConnectAsync()
    {
        if (connectionClosed || busy || automaticGameChecking && !automaticGameConnecting) return;
        if (!ConfirmDiscard()) return;
        connectionWaitingForSession = false;
        sessionDataUnavailable = false;
        disconnectedEditors.Clear();
        scanCancellation = new CancellationTokenSource();
        CancellationToken token = scanCancellation.Token;
        SetBusy(true, scanning: true);
        GameIdentity? attemptedIdentity = null;
        try
        {
            status.Text = L.Connection.CheckingExe;
            GameIdentity identity = await Task.Run(GameMemory.FindGame, token);
            attemptedIdentity = identity;
            var session = await Task.Run(() => GameMemory.RequirePlayingSession(identity), token);
            token.ThrowIfCancellationRequested();
            ObserveSession(identity, session);
            string? executable = GameMemory.ExecutablePath(identity);
            StartFaceLibrary(executable);
            if (!await DisconnectAsync(null)) return;
            token.ThrowIfCancellationRequested();
            lists.TableDrafts.Clear();
            aiView?.DiscardDrafts();
            var found = await ResolveLayoutAsync(identity, token);
            var data = await ReadConnectionDataAsync(identity, found, executable, token);
            token.ThrowIfCancellationRequested();
            await ActivateConnectionAsync(identity, found, data);
        }
        catch (Exception) when (connectionClosed) { return; }
        catch (GameSessionUnavailableException ex)
        {
            connectionWaitingForSession = true;
            // FindGame may have succeeded before game was assigned.
            if (attemptedIdentity is {} observed)
            {
                if (game == observed && snapshot is not null) await HandleSessionUnavailableAsync(observed, ex.Observation);
                else await WaitForSessionAsync(observed, ex.Observation);
            }
            return;
        }
        catch (OperationCanceledException)
        {
            status.Text = L.Connection.SearchCancelled;
            AddLog(status.Text);
            return;
        }
        catch (Exception ex)
        {
            await DisconnectAsync(null);
            if (automaticGameConnecting) AutomaticNotice(L.AutomaticSettings.Failed + " " + ex.Message);
            else ReportError(ex);
            return;
        }
        finally
        {
            scanCancellation?.Dispose();
            scanCancellation = null;
            SetBusy(false, scanning: false);
        }
        if (attemptedIdentity is { } connected)
            await ReapplyConnectionSettingsAsync(connected, retry: true, initial: true);
    }

    private async Task<GameLayout> ResolveLayoutAsync(GameIdentity identity, CancellationToken token)
    {
        status.Text = L.Connection.FindingData;
        List<BasePointer> known = identity.Verified ? [] : builds.Pointers(identity.ExeHash);
        GameLayout found = await Task.Run(() => GameMemory.Resolve(identity,
            message => Dispatcher.InvokeAsync(() => status.Text = message), token, known), token);
        token.ThrowIfCancellationRequested();
        if (!identity.Verified && found.Pointers.Count > 0)
        {
            if (found.Pointers.SequenceEqual(known)) AddLog(L.Connection.KnownPlaces);
            else
            {
                Keep(() => builds.Remember(identity.ExeHash, found.Pointers), L.Connection.PlacesNotSaved);
                AddLog(L.Connection.PlacesFound(found.Pointers.Count));
            }
        }
        AddLog(L.Connection.Connected(identity.ProcessId, found.Tables.City, found.CountyCount, found.OfficerCount));
        if (found.UnitCount == 0) AddLog(L.Connection.NoUnits);
        return found;
    }

    private async Task<GameSnapshot> ReadConnectionDataAsync(GameIdentity identity, GameLayout found,
        string? executable, CancellationToken token)
    {
        SetOperationProgress(L.OperationProgress.Reading);
        GameSnapshot data = await Task.Run(() => GameMemory.ReadSnapshot(identity, found), token);
        token.ThrowIfCancellationRequested();
        if (data.Session is {} loadedSession) ObserveSession(identity, loadedSession);
        var names = await Task.Run(() => GameMemory.ReadCountryNames(identity, found), token);
        var loadedCatalog = await Task.Run(() => GameMemory.ReadCatalog(identity, found), token);
        var held = await Task.Run(() => GameMemory.InspectFields(identity), token);
        await Task.Run(() => GameMemory.RequirePlayingSession(identity), token);
        var ranges = await Task.Run(() => EditorRangeEvidence.AtConnection(executable), token);
        token.ThrowIfCancellationRequested();
        cityEditor.RangeEvidence = ranges.City;
        formationEditor.RangeEvidence = ranges.Formation;
        personalityEditor.RangeEvidence = ranges.Personality;
        countryNames = names;
        unavailableFields = held;
        catalog = loadedCatalog;
        officerEditor.SetCatalog(catalog);
        forceEditor.SetNames(countryNames, catalog);
        if (catalog.Personalities.Length == 0 || catalog.Tactics.Length == 0) AddLog(L.Connection.NoNameLists);
        return data;
    }

    private async Task ActivateConnectionAsync(GameIdentity identity, GameLayout found, GameSnapshot data)
    {
        game = identity;
        compatibilityNotice = null;
        layout = found;
        snapshot = data;
        if (runtimeRulesWindow is { } rulesWindow)
        {
            bool preserve = rulesWindow.HasPendingChanges;
            runtimeRulesIdentity = identity; rulesWindow.SetOffline(!RuntimeRuleBuildProfile.Supports(identity) && identity.DataProfile is not null);
            rulesWindow.ShowSettings(data.RuntimeRules, preserve);
            if (!preserve && RuntimeRuleBuildProfile.Supports(identity) && runtimeRuleFile.For(identity).Read() is { } savedRules) rulesWindow.ShowSaved(savedRules, select: true);
        }
        layoutRecovering = false;
        SelectEnvironmentProfile(identity);
        if (GameCapabilities.Inspect(identity, GameFeature.Seasons).CanAttempt) AttachSeasons(identity);
        map.SetSnapshot(data);
        FillLists();
        TrustBuild(identity, found, data);
        if (!identity.ReadOnly && aiView is not null) await aiView.RereadAsync();
        if (!IsActiveConnection(identity)) return;
        liveTimer.Start();
        status.Text = ConnectedStatus(identity);
        AddLog(status.Text);
        if (found.State == 0) AddLog(L.Connection.NoGameState);
        demoNoticed = false;
        ObservePlayerForce(data);
    }

    // A close, disconnect or session change can run between any two awaits.
    private async Task ReapplyConnectionSettingsAsync(GameIdentity identity, bool retry, bool initial = false)
    {
#if LOCAL_DEVELOPER
        if (reloadCancellation is not null) return;
#endif
        if (identity.ReadOnly)
        {
            await ReviewConnectionAsync(identity, retry);
            _ = ReviewAdvancedAsync(identity);
            return;
        }
        if (initial && IsActiveConnection(identity)) await ReapplyAiAsync();
        if (IsActiveConnection(identity)) await ReapplyRuntimeRulesAsync(retry);
        if (IsActiveConnection(identity)) await ReapplyEnvironmentAsync(retry);
        if (initial && IsActiveConnection(identity))
        {
            ruleTimer.Start();
            await PollRulesAsync();
        }
        _ = ReviewAdvancedAsync(identity);
    }

    private async Task ReloadAsync()
    {
        if (connectionClosed || busy || game is null || layout is null) return;
        if (!ConfirmDiscard()) return;
        GameIdentity identity = game.Value;
        GameLayout found = layout;
        SetBusy(true, scanning: false);
        SetOperationProgress(L.OperationProgress.Reading);
        try
        {
            if (identity.Verified || identity.DataProfile is not null)
                found = await Task.Run(() => GameMemory.ReadCurrentLayout(identity));
            if (connectionClosed || game != identity) return;
            var held = await Task.Run(() => GameMemory.InspectFields(identity));
            var data = await Task.Run(() => GameMemory.ReadSnapshot(identity, found));
            if (connectionClosed || game != identity) return;
            ClearCompatibility();
            unavailableFields = held;
            snapshot = data;
            if (!layout.SameStorage(found)) undoHistory.RemoveAll(h => h.Rule is null);
            layout = found;
            layoutRecovering = false;
            map.SetSnapshot(snapshot);
            lists.TableDrafts.Clear();
            aiView?.DiscardDrafts();
            FillLists();
            ReopenEditor();
            if (!identity.ReadOnly && aiView is not null) await aiView.RereadAsync();
            if (!IsActiveConnection(identity)) return;
            status.Text = L.Connection.Reread;
            ObservePlayerForce(snapshot);
        }
        catch (Exception) when (connectionClosed || game != identity) { return; }
        catch (GameSessionUnavailableException ex)
        {
            await HandleSessionUnavailableAsync(identity, ex.Observation);
        }
        catch (Exception ex)
        {
            await DisconnectAsync(L.Connection.ReadFailed);
            ReportError(ex);
        }
        finally { SetBusy(false, scanning: false); }
        await ReapplyConnectionSettingsAsync(identity, retry: true);
    }

    // Keeps the map and the current values live while the game runs.
    private async Task LiveRefreshAsync()
    {
        if (connectionClosed || busy || refreshing || reviewingCompatibility || game is null || layout is null) return;
        if (map.IsMoving) { liveRefreshDeferred = true; return; }
        liveRefreshDeferred = false;
        refreshing = true;
        GameIdentity identity = game.Value;
        GameLayout initialLayout = layout;
        GameSnapshot? before = snapshot;
        bool IsCurrent() => !connectionClosed && !busy && game == identity &&
            ReferenceEquals(layout, initialLayout) && ReferenceEquals(snapshot, before);
        GameLayout found = initialLayout;
        bool applying = false;
        bool replaced = false; // a load swapped the world: retry rules/environment that failed or self-stopped meanwhile
        try
        {
            if (identity.Verified || identity.DataProfile is not null)
            {
                found = await Task.Run(() => liveReads.Layout(identity));
                if (!IsCurrent()) return;
            }
            GameSnapshot data = await Task.Run(() => liveReads.Snapshot(identity, found, before));
            if (!IsCurrent()) return;
            // Input can start while the worker reads. Discard that sample and read fresh after
            // settling instead of applying old data in the middle of a drag or over a later write.
            if (map.IsMoving) { liveRefreshDeferred = true; return; }
            applying = true;
            replaced = AcceptLiveSnapshot(identity, found, data);
        }
        catch (Exception) when (connectionClosed || !applying && !IsCurrent()) { return; }
        catch (GameSessionUnavailableException ex)
        {
            await HandleSessionUnavailableAsync(identity, ex.Observation);
        }
        catch (Exception ex)
        {
            if (game == identity)
            {
                if ((identity.Verified || identity.DataProfile is not null) && GameMemory.IsSameGame(identity))
                {
                    if (!layoutRecovering) AddLog(L.Rules.Rechecking + " " + ex.Message);
                    BeginLayoutRecovery(L.Rules.Rechecking);
                }
                else await DisconnectAsync(L.Connection.Disconnected(ex.Message));
            }
        }
        finally
        {
            refreshing = false;
#if LOCAL_DEVELOPER
            if (!connectionClosed) UpdateDeveloperControls();
#endif
        }
        if (connectionClosed) return;
        if (replaced) AddLog(L.Connection.WorldReplaced);
        await ReapplyConnectionSettingsAsync(identity, retry: replaced);
    }

    private async Task<bool> DisconnectAsync(string? message)
    {
        if(seasonDisconnecting||seasonClosing||environmentChanging)return false;
#if LOCAL_DEVELOPER
        if(visualCancellation is not null || visualSession is not null)
        { await StopSelectedVisualAsync(); return false; }
        if(developerChanging)return false;
#endif
        bool wasBusy=busy;
        seasonDisconnecting=true;
        SetBusy(true,scanning:false);
        liveTimer.Stop();
        try
        {
            if(!await StopEnvironmentAsync(true)||!await StopSeasonsAsync(true)){AddLog(L.Seasons.DisconnectBlocked);return false;}
#if LOCAL_DEVELOPER
            await CompleteDeveloperNoticeDiagnostic(ownerRestored:true);
            CompleteProfiledRenderCheck("disconnect");
#endif
            ResetRules();
            undoHistory.Clear();   // the records' addresses mean nothing in another game
            map.HideEditors();
            map.HighlightForce = 0;
            history.Clear();
            historyAt = -1;
            ClearCompatibility();
            game = null;
            aiRetry.Stop();
            liveRefreshDeferred = false;
            if (runtimeRulesWindow is { } rulesWindow)
            {
                runtimeRulesIdentity = null; rulesWindow.SetOffline(true);
                rulesWindow.ShowSettings(null, preserveSelection: true);
            }
            layout = null;
            snapshot = null;
            layoutRecovering = false;
            aiView?.Disconnect();
            // Keep drafts accessible offline until the user confirms discarding them.
            if (aiView?.Pending == true) map.DetachAi();
            else ReleaseAiView();
            checks = [];
            writesAllowed = false;
            map.SetSnapshot(null);
            FillLists();
            if (message is not null)
            {
                status.Text = message;
                AddLog(message);
            }
            return true;
        }
        finally{seasonDisconnecting=false;SetBusy(wasBusy,scanning:false);}
    }

    // The latest snapshot into the lists and the open editor card; what the user typed stays.
    private void MergeSnapshot()
    {
        FillLists();
        RefreshEditor();
    }

    // ---- AUTO(데모) 플레이 --------------------------------------------------------------------------------------

    private static readonly string PlayerFile = Path.Combine(Program.DataFolder, "player.txt");

    // Remembers the player's force (also across runs) and offers [AUTO 중지] while the game is in AUTO(데모) 플레이.
    private void ObservePlayerForce(GameSnapshot data)
    {
        if (data.PlayerForce > 0 && data.Forces.TryGetValue(data.PlayerForce, out ForceInfo info) && lastPlayer != (info.Id, info.RulerId))
        {
            lastPlayer = (info.Id, info.RulerId);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(PlayerFile)!);
                File.WriteAllText(PlayerFile, $"{info.Id} {info.RulerId}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Only a default for the picker. */ }
        }
        if (data.IsDemoPlay && !demoNoticed)
        {
            demoNoticed = true;
            AddLog(L.Auto.Detected);
        }
        if (playButton.IsEnabled != (!busy && data.IsDemoPlay && game is { } current &&
            GameCommandProfile.Supports(current, GameCommand.Demo) && (current.DataProfile is null || writesAllowed))) UpdateControls();
    }

    private async Task ResumePlayAsync()
    {
        if (busy || layoutRecovering || game is not { } running || layout is null || snapshot is not { IsDemoPlay: true } data) return;
        if (NativeWorldWriteBlock(running) is { } blocked)
        {
            ReportError(new InvalidOperationException(blocked));
            return;
        }
        GameLayout where = layout;
        if (await Task.Run(() => GameMemory.ReadPace(running, where)) == GamePace.Running)
        {
            ReportError(new InvalidOperationException(L.Auto.PauseFirst));
            return;
        }
        if (ChoosePlayerForce(data) is not int force) return;
        GameIdentity identity = game.Value;
        GameLayout found = layout;
        SetBusy(true, scanning: false);
        try
        {
            AddLog(L.Auto.Request((data.PlayerForce > 0 ? data.ForceName(data.PlayerForce) : L.Terms.None), data.ForceName(force)));
            DemoEnd end = await RunNativeCommandAsync(NativeCommandKind.Demo, identity, found, new CommandObservation.Demo(force),
                () => GameMemory.EndDemoPlay(identity, found, force));
            GameSnapshot fresh = await Task.Run(() => GameMemory.ReadSnapshot(identity, found));
            snapshot = fresh;
            map.SetSnapshot(fresh);
            demoNoticed = false;
            ObservePlayerForce(fresh);
            status.Text = fresh.PlayerForce != force || fresh.IsDemoPlay ? L.Auto.StoppedButChanged
                : end.ByGame ? L.Auto.Stopped(fresh.ForceName(force))
                : L.Auto.StoppedValuesOnly(fresh.ForceName(force), end.Why);
            AddLog(status.Text);
            AddLog("  " + L.Auto.DelegationNote);
        }
        catch (Exception ex) { ReportError(ex); }
        finally { SetBusy(false, scanning: false); }
    }

    // Lists the forces with a ruler, biggest first; the current or last seen player force is picked by default.
    private int? ChoosePlayerForce(GameSnapshot data)
    {
        var choices = data.Forces.Values
            .Where(f => f.Id <= GameMemory.MaxPlayerForce && f.RulerId is not (0 or 0xFFFF))
            .Select(f => (Force: f, Cities: data.CitiesOf(f.Id).Count()))
            .OrderByDescending(c => c.Cities).ThenBy(c => c.Force.Id)
            .ToList();
        if (choices.Count == 0)
        {
            Tell(L.Auto.NoForces);
            return null;
        }

        (int Force, int Ruler)? remembered = data.PlayerForce > 0 && data.Forces.TryGetValue(data.PlayerForce, out ForceInfo current)
            ? (current.Id, current.RulerId) : lastPlayer;
        if (remembered is null)
        {
            try
            {
                string[] parts = File.ReadAllText(PlayerFile).Split(' ');
                remembered = (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or IndexOutOfRangeException) { /* No remembered force. */ }
        }
        // The remembered force is this game's under the same ruler. Under another ruler it is either that force
        // with an heir or another save's force of the same number: the user says which.
        int known = remembered is { } last ? choices.FindIndex(c => c.Force.Id == last.Force) : -1;
        if (known >= 0 && remembered is { } before && choices[known].Force.RulerId != before.Ruler &&
            !Confirm(L.Auto.SameForce(before.Force, data.CommanderName(before.Ruler), data.ForceName(before.Force)), title: L.Auto.Title)) known = -1;

        var items = new List<string>();
        for (int i = 0; i < choices.Count; i++)
        {
            string mark = data.PlayerForce == choices[i].Force.Id ? (" " + L.Auto.CurrentPlayer) : i == known ? (" " + L.Auto.LastPlayer) : "";
            items.Add(L.Auto.Choice(data.ForceName(choices[i].Force.Id), choices[i].Cities) + mark);
        }
        return PickFromList(L.Auto.Title, L.Auto.PickForce, L.Auto.PlayThisForce, items, Math.Max(known, 0)) is int picked ? choices[picked].Force.Id : null;
    }

    // A dialog with a list to pick one from (the forces of [AUTO 중지] and [항복시키기]): the index picked, or null.
    private int? PickFromList(string title, string prompt, string pick, IReadOnlyList<string> items, int selected)
    {
        var list = EditorCard.Choice(420);
        list.Margin = new W.Thickness(0, 0, 0, 10);
        foreach (string item in items) list.Items.Add(item);
        list.SelectedIndex = selected;
        var dialog = new W.Window
        {
            Title = title, Owner = this, WindowStartupLocation = W.WindowStartupLocation.CenterOwner, ResizeMode = W.ResizeMode.NoResize,
            ShowInTaskbar = false, SizeToContent = W.SizeToContent.WidthAndHeight, Background = CardSkin.Parchment
        };
        WM.TextOptions.SetTextFormattingMode(dialog, WM.TextFormattingMode.Display);
        var ok = new PlateButton(pick, primary: true) { MinWidth = 140, Margin = new W.Thickness(0, 0, 6, 0) };
        var cancel = new PlateButton(L.Window.Cancel) { MinWidth = 90 };
        ok.Click += () => dialog.DialogResult = true;
        cancel.Click += () => dialog.DialogResult = false;
        // Enter picks, Esc cancels, as the buttons of a dialog.
        dialog.PreviewKeyDown += (_, e) =>
        {
            if (list.IsDropDownOpen) return;
            if (e.Key == WI.Key.Enter) dialog.DialogResult = true;
            else if (e.Key == WI.Key.Escape) dialog.DialogResult = false;
        };
        var buttons = new WC.StackPanel { Orientation = WC.Orientation.Horizontal, Children = { ok, cancel } };
        dialog.Content = new WC.StackPanel
        {
            Margin = new W.Thickness(12),
            Children =
            {
                new WC.TextBlock
                {
                    MaxWidth = 420, TextWrapping = W.TextWrapping.Wrap, Margin = new W.Thickness(0, 0, 0, 8), FontFamily = CardSkin.Font, FontSize = CardSkin.FontSize, Foreground = CardSkin.Ink,
                    Text = prompt
                },
                list,
                buttons
            }
        };
        dialog.Loaded += (_, _) => list.Focus();
        return dialog.ShowDialog() == true && list.SelectedIndex >= 0 ? list.SelectedIndex : null;
    }
}
