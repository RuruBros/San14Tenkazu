#if LOCAL_DEVELOPER
using System.Collections.Immutable;
using System.Diagnostics;
using San14Tenkazu.EnvironmentRules;
using San14Tenkazu.Seasons;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        internal sealed record FeatureGrants(AdvancedReview Report,
            ImmutableDictionary<AdvancedTrial, ReloadAvailability> States,
            ImmutableDictionary<AdvancedTrial, AdvancedPermit> Permits, string[] Diagnostics)
        {
            internal void Revoke()
            {
                foreach (var permit in Permits.Values) permit.Revoke();
            }
        }

        // Rebuild a scoped identity only after live read-only checks. No
        // callback can provide a report, an authorized identity, or a verdict.
        internal static FeatureGrants ReviewFeatures(FeatureHistory history, GameIdentity reader, GameLayout layout,
            GameSnapshot expected, CompatibilityReview? review, Func<string> resources, CancellationToken token, string root,
            string journal)
        {
            CheckReload(history.For(reader) && !history.Records.IsEmpty && expected.ActivePlayer.HasValue &&
                (reader.ReadOnly
                    ? review is not null && review.Scope.Reader == reader && !review.Scope.InspectionOnly &&
                        review.Scope.Matches(reader, layout, expected.Session)
                    : review is null && reader.Edition?.Native == GameBuildProfiles.NovemberNative));
            ulong play = RequireTrialWorld(expected);
            var inspection = new ReloadReader(reader);
            var data = review is null ? reader : reader.ForData(review);
            GameSnapshot Snapshot()
            {
                token.ThrowIfCancellationRequested();
                inspection.RequireWorld(layout, play);
                var now = ReadSnapshot(reader, layout, expected);
                RequireTrialSnapshot(expected, now);
                CheckReload(now.Pace == GamePace.Paused && ReadPace(reader, layout) == GamePace.Paused);
                return now;
            }

            bool Matches(FeatureRecord entry, GameSnapshot now, AdvancedTrial kind, AdvancedReview begin, AdvancedReview end, string? stamp) =>
                entry.ExeHash == reader.ExeHash
                    ? entry.CanRestore(reader, layout, now, review, kind, begin, end, stamp)
                    : entry.CanRestorePrevious(reader, layout, now, review, kind, begin, end, stamp);

            var states = ImmutableDictionary.CreateBuilder<AdvancedTrial, ReloadAvailability>();
            var messages = new List<string>();
            var first = ReviewAdvanced(reader, layout, play, token);
            var start = Snapshot();
            var assets = new Lazy<string>(resources);
            var probes = new Dictionary<AdvancedTrial, FeatureSample>();
            var handle = OpenRead(reader.ProcessId);
            AdvancedReview last;
            try
            {
                foreach (var (kind, entry) in history.Records)
                {
                    token.ThrowIfCancellationRequested();
                    states.Add(kind, ReloadAvailability.Changed);
                    if (!Matches(entry, start, kind, first, first, entry.Resources)) continue;
                    try
                    {
                        probes.Add(kind, SampleFeature(handle, reader, data, layout, start, kind, inspection, journal));
                        if (AdvancedTrialPolicy.IsVisual(kind) && assets.Value != entry.Resources)
                            probes.Remove(kind);
                    }
                    catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                    {
                        probes.Remove(kind);
                        states[kind] = error is SelectorRestartException ? ReloadAvailability.RestartRequired : ReloadAvailability.Unavailable;
                        messages.Add($"Read-only feature precheck failed for {kind}: {error.Message}");
                    }
                }

                last = ReviewAdvanced(reader, layout, play, token);
                var finish = Snapshot();
                foreach (var (kind, prior) in probes)
                {
                    token.ThrowIfCancellationRequested();
                    var record = history.Records[kind];
                    string? stamp = AdvancedTrialPolicy.IsVisual(kind) ? assets.Value : null;
                    if (!Matches(record, finish, kind, first, last, stamp)) continue;
                    try
                    {
                        var sample = SampleFeature(handle, reader, data, layout, finish, kind, inspection, journal);
                        if (prior.Same(sample)) states[kind] = ReloadAvailability.Ready;
                    }
                    catch (Exception error) when (error is not (OperationCanceledException or OutOfMemoryException))
                    {
                        states[kind] = error is SelectorRestartException ? ReloadAvailability.RestartRequired : ReloadAvailability.Unavailable;
                        messages.Add($"Read-only feature confirmation failed for {kind}: {error.Message}");
                    }
                }
            }
            finally { CloseHandle(handle); }

            inspection.RequireWorld(layout, play);
            CheckReload(ReadPace(reader, layout) == GamePace.Paused);
            token.ThrowIfCancellationRequested();
            var permits = ImmutableDictionary.CreateBuilder<AdvancedTrial, AdvancedPermit>();
            if (reader.ReadOnly)
                foreach (var (kind, state) in states)
                    if (state == ReloadAvailability.Ready)
                    {
                        var record = history.Records[kind];
                        permits.Add(kind, new AdvancedPermit(data, kind,
                            fingerprint: record.Fingerprint ?? last.Fingerprints[kind], resources: record.Resources)
                        {
                            featureSource = record.ExeHash == reader.ExeHash ? null :
                                (FeatureHistory.PathFor(root, reader, kind), record)
                        });
                    }
            return new(last, states.ToImmutable(), permits.ToImmutable(), messages.ToArray());
        }

        private sealed record FeatureSample(SeasonSnapshot? Scene = null, RoundTripChecks.Camera? Pose = null,
            SelectorSample? Selector = null)
        {
            internal bool Same(FeatureSample other) => Scene == other.Scene && Selector == other.Selector &&
                (Pose is { } a ? other.Pose is { } b && a.Same(b) : other.Pose is null);
        }

        private static FeatureSample SampleFeature(IntPtr handle, GameIdentity reader, GameIdentity data,
            GameLayout layout, GameSnapshot state, AdvancedTrial kind, ReloadReader inspection, string journal)
        {
            var build = GameBuildProfiles.NovemberNative;
            switch (kind)
            {
                case AdvancedTrial.Extension when reader.ReadOnly:
                    return new(Selector: SampleSelector(handle, reader, journal));
                case AdvancedTrial.Ai:
                case AdvancedTrial.Extension:
                    // Both reports already include the original file, code and
                    // independent round trips on fresh copies of the live trees.
                    return new();
                case AdvancedTrial.Runtime:
                    var profile = RuntimeRuleBuildProfile.ForReview((reader.Edition ?? CompatibilityReview.ReaderEdition(reader))!);
                    byte[] Read(ulong at, int size) => ReadBytes(handle, at, size);
                    var original = RuntimeRuleSettings.Original;
                    CheckReload(RuntimeRulePatches.DetectFull(Read, reader.ModuleBase, profile) == original &&
                        data.DataProfile?.AbilityTable is { } table &&
                        ReadOriginalAbilityTable(Read, reader.ModuleBase, table, profile, original));
                    RuntimeTraitList.VerifyOriginalTables(Read, reader.ModuleBase, 0, profile.Traits);
                    foreach (var mode in RuntimeVerificationModes())
                        RequireRuntimeRulePages(handle, data, RuntimeRulePatches.Plan(reader.ModuleBase, original, mode, profile),
                            original, mode, profile.Traits);
                    return new();
                case AdvancedTrial.Calendar:
                    RequireEditPage(handle, layout.State + CalendarEdits.DateOffset - 8, 21, PageReadWrite);
                    var clock = CalendarEdits.Read(new ProcessMemory(handle), layout.Tables.State, layout.State, reader.Classes.World);
                    var date = state.Date!.Value;
                    CheckReload(clock == new GameClock(new(date.Year, date.Month, date.Day), state.Hour));
                    return new();
                case AdvancedTrial.Camera:
                case AdvancedTrial.Season:
                case AdvancedTrial.Rain:
                case AdvancedTrial.Snow:
                    inspection.RequireFrame();
                    var scene = ReadSeasonWorld(reader, build);
                    CheckReload(scene.Identity.State == layout.State && state.Date is { } d &&
                        scene.Date.Year == d.Year && scene.Date.Month == d.Month && scene.Date.Day == d.Day);
                    var pose = ReadTrialPose(handle, reader, true);
                    CheckReload(pose.Finite);
                    if (kind == AdvancedTrial.Camera) _ = pose.Route();
                    else
                    {
                        CheckResident(reader, "SeasonBridge.dll", path => SeasonNativeBundle.VerifyDirectory(path, build));
                        if (kind is AdvancedTrial.Rain or AdvancedTrial.Snow)
                        {
                            CheckResident(reader, "EnvironmentBridge.dll", path => EnvironmentNativeBundle.VerifyDirectory(path, build));
                            _ = EnvironmentClimate.Pack(state);
                        }
                    }
                    return new(scene, pose);
                default: throw new InvalidOperationException(L.Compatibility.Unavailable);
            }
        }

        private static void CheckResident(GameIdentity reader, string name, Action<string> verify)
        {
            using var game = Process.GetProcessById(reader.ProcessId);
            var resident = game.Modules.Cast<ProcessModule>()
                .Where(m => Path.GetFileName(m.FileName).Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (resident.Length > 1) throw new InvalidDataException(L.Seasons.RestartRequired);
            if (resident.Length == 1) verify(Path.GetDirectoryName(resident[0].FileName)!);
        }
    }
}
#endif
