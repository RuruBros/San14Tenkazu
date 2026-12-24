#if LOCAL_DEVELOPER
namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private bool CandidateAvailable(GameIdentity reader, AdvancedTrial kind) =>
        reader.ReadOnly && !advancedPermits.ContainsKey(kind) && !layoutRecovering && !reviewingCompatibility && advancedInspection is null &&
        compatibilityReview is { } review && advancedReview is { } report && layout is { } found &&
        snapshot is { } data && !runtimeRulesChanging && !runtimeRulesChecking && !rulePolling && !environmentChecking &&
        !seasonStarting && !seasonStopping && !seasonClosing && !seasonDisconnecting && !automaticGameChecking &&
        developerRenderTrial is null && developerNoticeDiagnostic is null &&
        AdvancedTrialPolicy.Candidate(review, reader, found, data, report, kind);

    private void RecordLiveResult(GameIdentity reader, Func<AdvancedCheck, bool> matches,
        LiveCheckState execution, LiveCheckState recovery, AdvancedTrial? granted = null)
    {
        if (game != reader || advancedReview is not { } report) return;
        advancedReview = report.Observe(matches, execution, recovery, granted);
        SaveAdvancedReport(reader, advancedReview);
    }

    private async Task<int> CheckAndPublishTrialAsync(AdvancedTrial kind, GameIdentity reader, GameLayout found,
        GameSnapshot expected, Action<object> record, Func<int> registered)
    {
        bool Matches(AdvancedCheck row) => AdvancedTrialPolicy.Includes(kind, row);
        var review = compatibilityReview;
        var baseline = advancedReview;
        if (baseline is null || !TrialFingerprint.Current(reader, kind, baseline))
            throw new InvalidOperationException(L.Compatibility.Unavailable);
        string journal = runtimeRuleFile.ReceiptPath(reader);
        GameMemory.AdvancedPermit.SelectorSample? selector = null;
        if (reader.ReadOnly && kind == AdvancedTrial.Extension)
        {
            try { selector = await Task.Run(() => GameMemory.AdvancedPermit.InspectSelector(reader, journal)); }
            catch (GameMemory.AdvancedPermit.SelectorRestartException) { HoldSelector(reader); throw; }
            if (!IsActiveConnection(reader) || !ReferenceEquals(advancedReview, baseline) || review is null ||
                !ReferenceEquals(compatibilityReview, review) || layout is not { } active ||
                !review.Scope.Matches(reader, active, snapshot?.Session))
                throw new InvalidOperationException(L.Errors.StateMoved);
        }
        BeginFeatureTrial(reader, kind);
        if (advancedPermits.Remove(kind, out var prior)) prior.Revoke();
        GameMemory.AdvancedPermit? issued = null;
        try
        {
            int count;
            if (reader.ReadOnly)
            {
                if (review is null)
                    throw new InvalidOperationException(L.Compatibility.Unavailable);
                issued = await Task.Run(() => GameMemory.AdvancedPermit.Verify(review, baseline, reader, found, expected,
                    kind, record, journal, selector));
                if (!IsActiveConnection(reader) || !ReferenceEquals(compatibilityReview, review) ||
                    !ReferenceEquals(advancedReview, baseline) || layout is not { } current ||
                    !review.Scope.Matches(reader, current, snapshot?.Session))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                count = AdvancedTrialPolicy.Expected(kind);
            }
            else
            {
                var before = await Task.Run(() => GameMemory.ReviewAdvanced(reader, found, PlayState(expected), CancellationToken.None));
                if (!IsActiveConnection(reader) || !AdvancedTrialPolicy.SameEvidence(baseline, before, kind))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                count = await Task.Run(registered);
            }

            if (issued is not null)
            {
                if (kind == AdvancedTrial.Runtime && runtimeRulesWindow is { } window)
                {
                    window.SetOffline(false);
                    window.ShowSettings(RuntimeRuleSettings.Original);
                    window.SessionOnly = true;
                }
                if (kind is AdvancedTrial.Ai or AdvancedTrial.Extension && aiView?.Pending != true) ReleaseAiView();
                advancedPermits.Add(kind, issued);
            }
            AdvancedReview? confirmation = null;
            if (!reader.ReadOnly)
            {
                confirmation = await Task.Run(() => GameMemory.ReviewAdvanced(reader, found,
                    PlayState(expected), CancellationToken.None));
                if (!IsActiveConnection(reader) || !AdvancedTrialPolicy.SameEvidence(baseline, confirmation, kind))
                    throw new InvalidOperationException(L.Errors.StateMoved);
            }
            SaveFeatureTrial(reader, kind, baseline, count, issued, null, confirmation);
            RecordLiveResult(reader, Matches, LiveCheckState.Passed, LiveCheckState.Passed, issued is null ? null : kind);
            return count;
        }
        catch (Exception error)
        {
            issued?.Revoke();
            advancedPermits.Remove(kind);
            if (error is GameMemory.AdvancedPermit.SelectorRestartException) HoldSelector(reader);
            RecordLiveResult(reader, Matches, LiveCheckState.Failed, LiveCheckState.Unconfirmed);
            throw;
        }
    }
}
#endif
