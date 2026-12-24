#if LOCAL_DEVELOPER
using System.Text.Json;

namespace San14Tenkazu;

internal sealed partial class EditorWindow
{
    private bool CanRunProfiledAi(AdvancedTrial kind) => !developerChanging && !busy && !refreshing && !HasPendingEdits &&
        !RulesPending && !environmentChanging && layout is not null &&
        (kind != AdvancedTrial.Extension || !SelectorRestartRequired) &&
        game is { } identity && (AiBuildProfile.IsNovember(identity)
            ? advancedReview is { } report && TrialFingerprint.Current(identity, kind, report)
            : CandidateAvailable(identity, kind)) &&
        snapshot is { Pace: GamePace.Paused, ActivePlayer: not null, Session.IsPlaying: true } &&
        (environmentController is null || environmentController.Status is { Phase: EnvironmentRules.EnvironmentPhase.Off, Restored: true }) &&
        (identity.ReadOnly && seasonController is null ||
            seasonController?.Status is { Phase: Seasons.SeasonPhase.Off, OriginalRestored: true, Requested: false });

    private Task RunProfiledAiEdit() => RunProfiledAiDiagnostic(extension: false);
    private Task RunProfiledAiExtension() => RunProfiledAiDiagnostic(extension: true);

    private async Task RunProfiledAiDiagnostic(bool extension)
    {
        var kind = extension ? AdvancedTrial.Extension : AdvancedTrial.Ai;
        if (!CanRunProfiledAi(kind) || developerMenu is not { } window || game is not { } identity ||
            layout is not { } found || snapshot is not { } expected ||
            !Confirm(extension ? L.DeveloperUi.ProfiledAiExtensionConfirm : L.DeveloperUi.ProfiledAiConfirm, defaultNo: true) ||
            !CanRunProfiledAi(kind) || game != identity || layout is not { } current || !current.SameStorage(found))
            return;
        developerChanging = true;
        SetBusy(true, scanning: false);
        UpdateDeveloperControls();
        string? path = null;
        try
        {
            string directory = Path.Combine(seasonStorageRoot, "compatibility");
            Directory.CreateDirectory(directory);
            string prefix = extension ? "profiled-ai-extension" : "profiled-ai";
            path = Path.Combine(directory, $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.jsonl");
            using var output = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            void Record(object row) => output.WriteLine(JsonSerializer.Serialize(row));
            try
            {
                if (extension)
                {
                    var trees = identity.ReadOnly ? null : LoadAiTrees(quiet: true) ?? throw new InvalidOperationException(L.Ai.TreeChanged);
                    string stamp = aiStamp;
                    await CheckAndPublishTrialAsync(kind, identity, found, expected, Record, () =>
                    {
                        GameMemory.RoundTripNovemberAiExtension(identity, found, trees!, stamp, Record);
                        return 1;
                    });
                    window.AppendCompatibility(L.DeveloperUi.ProfiledAiExtensionRestored + " " + path);
                }
                else
                {
                    int passed = await CheckAndPublishTrialAsync(kind, identity, found, expected, Record,
                        () => GameMemory.RoundTripProfiledAi(identity, found, expected, Record));
                    window.AppendCompatibility(L.DeveloperUi.ProfiledAiResult(passed) + " " + path);
                }
            }
            catch (Exception error)
            {
                Record(new { stage = "failed", recoveryConfirmed = false, error = error.ToString() });
                throw;
            }
        }
        catch (Exception error)
        {
            window.AppendCompatibility(L.DeveloperUi.ExecutionFailed + error.Message + (path is null ? "" : " · " + path));
            AddLog($"Profiled AI edits: {error}; journal={path}");
        }
        finally
        {
            developerChanging = false;
            SetBusy(false, scanning: false);
            UpdateDeveloperControls();
        }
    }
}
#endif
