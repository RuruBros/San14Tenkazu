#if LOCAL_DEVELOPER
using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        // Own both native lifetimes here. Neither a report nor a UI callback
        // can supply the render, pixel or recovery verdict.
        internal sealed class VisualSession(AdvancedTrial kind, string root, EnvironmentSettings settings,
            Func<GameIdentity, byte[]> sources, Func<GameIdentity, byte[], byte[]> sceneData, Action<string> log)
        {
            private SeasonController? season;
            private EnvironmentController? weather;
            private AdvancedPermit? temporary;
            private RenderObservation? observed;
            internal bool Recovered { get; private set; } = true;
            internal bool Confirmed { get; private set; }
            internal bool Executed { get; private set; }
            internal VisualEvidence.Metrics? Screen { get; private set; }
            internal string? ResourceStamp { get; private set; }
            internal AdvancedReview? Verified { get; private set; }
            internal TrialFingerprint? Fingerprint { get; private set; }
            internal AdvancedTrial Kind => kind;
            private bool started;

            private static void RequireOriginalFrame(GameIdentity id)
            {
                var build = GameBuildProfiles.NovemberNative;
                IntPtr handle = OpenRead(id.ProcessId);
                try
                {
                    if (!ProfiledFrameCodeMatches(handle, id, build) ||
                        ReadPointers(handle, id.ModuleBase + build.UpdateSlotRva, 1)[0] != id.ModuleBase + build.UpdateRva)
                        throw new InvalidOperationException(L.Calls.WhyCode);
                }
                finally { CloseHandle(handle); }
            }

            private sealed class SceneSource(GameIdentity id, SeasonSnapshot scene, bool fixedDate) : ISeasonDateSource
            {
                public async ValueTask<SeasonSnapshot> ReadAsync(CancellationToken cancellationToken)
                {
                    var current = await Task.Run(() => ReadSeasonSnapshot(id), cancellationToken).ConfigureAwait(false);
                    if (current.Identity != scene.Identity || fixedDate && current.Date != scene.Date)
                        throw new InvalidOperationException(L.Errors.StateMoved);
                    return current;
                }
            }

            internal async Task RecoverAsync()
            {
                bool stopped = true;
                try
                {
                    if (weather is not null) await weather.StopAsync().ConfigureAwait(false);
                }
                catch (Exception e) { stopped = false; log("Weather recovery failed: " + e); }
                try
                {
                    if (season is not null) await season.StopAsync().ConfigureAwait(false);
                }
                catch (Exception e) { stopped = false; log("Renderer recovery failed: " + e); }
                Recovered = stopped && (season is null || season.Status is { Phase: SeasonPhase.Off, OriginalRestored: true }) &&
                    (weather is null || weather.Status is { Phase: EnvironmentPhase.Off, Restored: true });
                if (!Recovered) throw new IOException(L.Seasons.Unrestored);
                Confirmed = VisualEvidence.Restored(kind, observed, season?.Status, weather?.Status, weather?.RecoveredGeneration ?? 0);
                if (weather is not null) await weather.DisposeAsync().ConfigureAwait(false);
                if (season is not null) await season.DisposeAsync().ConfigureAwait(false);
            }

            internal async Task<AdvancedPermit?> RunAsync(GameIdentity reader, CompatibilityReview? review,
                GameLayout layout, GameSnapshot expected, AdvancedReview baseline, AdvancedPermit? use,
                Action<object> record, CancellationToken cancellation)
            {
                if (started || !AdvancedTrialPolicy.IsVisual(kind)) throw new InvalidOperationException(L.Compatibility.Unavailable);
                started = true;
                var play = RequireTrialWorld(expected);
                bool testing = use is null;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                if (testing) deadline.CancelAfter(TimeSpan.FromSeconds(120));
                var token = deadline.Token;
                bool Ready(AdvancedReview report) => reader.ReadOnly
                    ? review is not null && AdvancedTrialPolicy.Candidate(review, reader, layout, expected, report, kind)
                    : reader.Edition?.Native == GameBuildProfiles.NovemberNative && AdvancedTrialPolicy.Ready(report, kind) &&
                        TrialFingerprint.Current(reader, kind, report);
                if (!Ready(baseline)) throw new InvalidOperationException(L.Compatibility.Unavailable);
                var before = ReviewAdvanced(reader, layout, play, token);
                use?.RequireEvidence(before);
                if (!Ready(before) || !AdvancedTrialPolicy.SameEvidence(baseline, before, kind))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                var data = reader.ReadOnly ? reader.ForData(review!) : reader;
                if (use is not null && (use.Testing || !use.Allows(use.Identity, kind) || use.data != data ||
                    !ReferenceEquals(use.data.DataProfile, data.DataProfile)))
                    throw new InvalidOperationException(L.Compatibility.Unavailable);
                if (testing && reader.ReadOnly)
                    temporary = new AdvancedPermit(data, kind, expected, before.Fingerprints.GetValueOrDefault(kind));
                var id = temporary?.Identity ?? use?.Identity ?? data;
                try
                {
                    var snapshot = ReadSnapshot(id, layout, expected);
                    RequireTrialSnapshot(expected, snapshot);
                    var scene = ReadSeasonSnapshot(id);
                    var date = expected.Date!.Value;
                    var clock = new GameClock(new(date.Year, date.Month, date.Day), expected.Hour);
                    if (scene.Identity.State != layout.State || scene.Date.Year != date.Year ||
                        scene.Date.Month != date.Month || scene.Date.Day != date.Day)
                        throw new InvalidOperationException(L.Errors.StateMoved);
                    record(new { stage = "visual-before", kind = kind.ToString(), testing, reader.ProcessId, reader.StartTimeUtc,
                        reader.ExeHash, play, scene.Identity, scene.Date, expected.Hour });
                    var samples = new List<byte[]>();
                    var client = testing ? new ClientSamples(id) : null;
                    uint input = testing ? InputTime() : 0;
                    RoundTripChecks.Camera pose = default;
                    if (testing)
                    {
                        IntPtr process = OpenRead(id.ProcessId);
                        try { pose = ReadTrialPose(process, id, true); }
                        finally { CloseHandle(process); }
                    }
                    void Check()
                    {
                        token.ThrowIfCancellationRequested();
                        var current = ReadSeasonSnapshot(id);
                        if (RequirePlayingSession(id).Entries[2].Address != play || !layout.SameStorage(ReadCurrentLayout(id)) ||
                            current.Identity != scene.Identity || testing && current.Date != scene.Date)
                            throw new InvalidOperationException(L.Errors.StateMoved);
                        if (!testing) return;
                        IntPtr handle = OpenRead(id.ProcessId);
                        try
                        {
                            if (CalendarEdits.Read(new ProcessMemory(handle), layout.Tables.State, layout.State, id.Classes.World) != clock ||
                                InputTime() != input || !pose.Same(ReadTrialPose(handle, id, true))) throw new InvalidOperationException(L.Errors.StateMoved);
                        }
                        finally { CloseHandle(handle); }
                    }
                    RenderObservation? ReadOn() => VisualEvidence.Capture(kind, season?.Status, weather?.Status, scene.Date, settings.Values);
                    async Task Collect(bool active)
                    {
                        for (int i = 0; i < 3; ++i)
                        {
                            await Task.Delay(450, token).ConfigureAwait(false);
                            Check();
                            if (active && observed?.Continues(ReadOn()) != true) throw new IOException(L.DeveloperUi.GameFrameRejected);
                            samples.Add(await client!.SampleAsync(token).ConfigureAwait(false));
                            Check();
                        }
                    }

                    if (testing)
                    {
                        await Collect(false).ConfigureAwait(false);
                        if (!VisualEvidence.BaselineReady(samples)) throw new InvalidDataException(L.DeveloperUi.VisualUnconfirmed);
                    }
                    var selected = settings with { Seasonal = kind == AdvancedTrial.Season, Effects = VisualEvidence.Effect(kind) };
                    selected.Validate();
                    // Check and consume the same resource bytes before either controller starts.
                    var bytes = sources(id);
                    var packed = sceneData(id, bytes);
                    ResourceStamp = FeatureRecord.ResourceHash(bytes, packed);
                    if (use is not null && use.resources != ResourceStamp)
                    {
                        use.Revoke();
                        throw new InvalidDataException(L.Errors.StateMoved);
                    }
                    season = new(new SceneSource(id, scene, testing), new SeasonPackagedBackend(id, Path.Combine(root, "native"),
                        log, () => bytes, sceneFromSources: _ => packed));
                    if (!selected.Seasonal)
                        weather = new(new EnvironmentNativeBackend(id, EnvironmentClimate.Pack(snapshot),
                            Path.Combine(root, "environment", "native"), log), log);
                    Check();
                    if (weather is not null) RequireOriginalFrame(id);
                    id.Permit?.RequireCode();
                    using var watch = CancellationTokenSource.CreateLinkedTokenSource(token);
                    async Task WatchAsync()
                    {
                        try
                        {
                            while (true)
                            {
                                await Task.Delay(350, watch.Token).ConfigureAwait(false);
                                Check();
                            }
                        }
                        catch (OperationCanceledException) when (watch.IsCancellationRequested) { }
                        catch (Exception error)
                        {
                            deadline.Cancel();
                            log("Visual state changed during startup: " + error);
                        }
                    }
                    var guard = WatchAsync();
                    Recovered = false;
                    try
                    {
                        if (weather is not null) await weather.ApplyAsync(selected, token).ConfigureAwait(false);
                        Check();
                        await season.SetSeasonalAsync(selected.Seasonal, token).ConfigureAwait(false);
                        await season.StartAsync(token).ConfigureAwait(false);
                        while (season.Status.Phase == SeasonPhase.Applying)
                        {
                            Check();
                            await Task.Delay(200, token).ConfigureAwait(false);
                        }
                        Check();
                        if (season.Status.Phase != SeasonPhase.On) throw new IOException(season.Status.Error ?? L.Seasons.Unrestored);
                        if (!testing)
                        {
                            watch.Cancel();
                            record(new { stage = "visual-enabled", selected.Seasonal, selected.Effects });
                            while (!token.IsCancellationRequested)
                            {
                                Check();
                                if (season.Status.Phase == SeasonPhase.Faulted || weather is not null &&
                                    (weather.Status.Phase != EnvironmentPhase.On || weather.Status.Actual != selected.Effects))
                                    throw new IOException(L.DeveloperUi.GameFrameRejected);
                                await Task.Delay(400, token).ConfigureAwait(false);
                            }
                            return null;
                        }
                        observed = ReadOn() ?? throw new IOException(L.DeveloperUi.GameFrameRejected);
                        record(new { stage = "visual-on", observed, selected.Effects, selected.Seasonal });
                        await Collect(true).ConfigureAwait(false);
                        var last = ReadOn();
                        if (!observed.Continues(last) || weather is not null && last!.Frames <= observed.Frames)
                            throw new IOException(L.DeveloperUi.GameFrameRejected);
                        Executed = true;
                    }
                    finally
                    {
                        watch.Cancel();
                        await RecoverAsync().ConfigureAwait(false);
                        await guard.ConfigureAwait(false);
                        if (weather is not null) RequireOriginalFrame(id);
                        record(new { stage = "visual-off", Executed, Recovered, Confirmed });
                    }
                    if (!Confirmed) throw new IOException(L.Seasons.Unrestored);
                    await Collect(false).ConfigureAwait(false);
                    Screen = VisualEvidence.Compare(kind, samples.ToArray());
                    record(new { stage = "screen-comparison", Screen });
                    if (!Screen.Passed) throw new InvalidDataException(L.DeveloperUi.VisualUnconfirmed);
                    var after = ReviewAdvanced(reader, layout, play, token);
                    if (!Ready(after) || !AdvancedTrialPolicy.SameEvidence(before, after, kind))
                        throw new InvalidOperationException(L.Errors.StateMoved);
                    RequireTrialSnapshot(expected, ReadSnapshot(id, layout, expected));
                    Check();
                    record(new { stage = "verified-and-restored", after.CheckedUtc, group = kind.ToString(), screenVerified = true });
                    Fingerprint = TrialFingerprint.Stable(kind, before, after);
                    Verified = after;
                    return reader.ReadOnly ? new AdvancedPermit(data, kind, fingerprint: Fingerprint,
                        resources: ResourceStamp) { verifiedTrial = after } : null;
                }
                finally { temporary?.Revoke(); }
            }
        }
    }
}
#endif
