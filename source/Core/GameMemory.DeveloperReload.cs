#if LOCAL_DEVELOPER
using System.Collections.Immutable;
using System.Diagnostics;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    internal sealed partial class AdvancedPermit
    {
        internal sealed record ReloadResult(GameLayout Layout, GameSnapshot State, GameCatalog Catalog,
            CompatibilityReview? Review, AdvancedReview Evidence, ReloadGrants? Grants, IReadOnlySet<FieldDef>? Held);

        private static void CheckReload(bool valid)
        {
            if (!valid) throw new InvalidOperationException(L.Errors.StateMoved);
        }

        private sealed class ReloadReader(GameIdentity reader)
        {
            internal void Responding()
            {
                using var process = Process.GetProcessById(reader.ProcessId);
                CheckReload(IsSameGame(reader) && process.MainWindowHandle != IntPtr.Zero && process.Responding);
            }

            internal void RequireWorld(GameLayout current, ulong play)
            {
                Responding();
                CheckReload(play != 0 && FindGame() == reader && current.SameStorage(ReadCurrentLayout(reader)) &&
                    RequirePlayingSession(reader).Entries[2].Address == play);
            }

            internal void RequireFrame()
            {
                var native = GameBuildProfiles.NovemberNative;
                var handle = OpenRead(reader.ProcessId);
                try
                {
                    ulong slot = checked(reader.ModuleBase + native.UpdateSlotRva);
                    RequireEditPage(handle, slot, 8, 0x02, reader.ModuleBase);
                    CheckReload(ReadPointers(handle, slot, 1)[0] == reader.ModuleBase + native.UpdateRva &&
                        ProfiledFrameCodeMatches(handle, reader, native));
                }
                finally { CloseHandle(handle); }
            }

            internal void CheckList(ReloadTarget? target, GameSnapshot state, bool listed)
            {
                if (target?.Kind != AdvancedTrial.OwnedItems) return;
                var profile = GameCommandProfile.ForReview(reader.Edition ?? CompatibilityReview.ReaderEdition(reader)!);
                var item = state.Items.Single(i => i.Index == target.Source);
                var handle = OpenRead(reader.ProcessId);
                try
                {
                    ulong world = ReadPointers(handle, CommandWorldSlot(reader), 1)[0];
                    CheckReload(world != 0 && ReadOwnedItems(handle, reader, world, profile)?.Contains(item.Address) == listed);
                }
                finally { CloseHandle(handle); }
            }

            internal sealed record Pair(GameSnapshot State, GameCatalog Catalog, CommandWorld First, CommandWorld Second);

            internal Pair ReadPair(GameLayout current, ulong play, bool listed, CancellationToken token, ReloadTarget? target = null)
            {
                token.ThrowIfCancellationRequested();
                RequireWorld(current, play);
                var first = ReadSnapshot(reader, current);
                var a = CommandWorld.Capture(first, ReadCatalog(reader, current));
                CheckReload(CommandWorld.Play(first) == play);
                CheckList(target, first, listed);
                CheckReload(ReadPace(reader, current) == GamePace.Paused);
                token.ThrowIfCancellationRequested();
                var second = ReadSnapshot(reader, current, first);
                var catalog = ReadCatalog(reader, current);
                var b = CommandWorld.Capture(second, catalog);
                CheckReload(CommandWorld.Play(second) == play && second.Pace == GamePace.Paused && a == b);
                if (target?.Kind == AdvancedTrial.Surrender)
                    CheckReload(CommandObservation.CompleteSurrenderWorld(current, first) &&
                        CommandObservation.CompleteSurrenderWorld(current, second));
                CheckList(target, second, listed);
                if (GameChecks.WriteBlock(false, true, GameChecks.Run(second, catalog), [GameChecks.World]) is { } block)
                    throw new InvalidDataException(block);
                RequireWorld(current, play);
                return new(second, catalog, a, b);
            }

            internal GameDataProfile CommandFields(AdvancedTrial kind, GameIdentity id, RecordEdit[] edits)
            {
                var current = id.DataProfile ?? throw new InvalidOperationException(L.Compatibility.Unavailable);
                var source = reader.ReadOnly ? CompatibilityReview.Reference(reader)! : current;
                var fields = edits.SelectMany(e => e.Changes).Select(c => c.Field).Distinct().ToArray();
                CheckReload(fields.Length > 0 && fields.All(f => kind switch
                {
                    AdvancedTrial.OwnedItems => f == ItemFields.Owner || f == ItemFields.State || f == ItemFields.Place,
                    AdvancedTrial.Alliance => ForceFields.IsAgreement(f),
                    _ => false
                }));
                // The original scope is retained. No field is added to the
                // editor's data profile, even after a successful trial.
                var local = current with { Fields = source.Fields.Where(p => fields.Contains(p.Key)).ToImmutableDictionary() };
                ProfiledEdits.RequireFields(local, edits);
                CheckFieldCode(local, fields);
                return local;
            }

            internal void RequirePlan(AdvancedTrial kind, GameIdentity id, GameSnapshot state, object request)
            {
                if (request is RecordEdit[] edits) CommandFields(kind, id, edits);
                if (request is not CommandObservation.Grant grant) return;
                var fields = new List<FieldDef> { CityFields.Gold, CityFields.Food, CityFields.Troops, CityFields.Wounded };
                if (state.CastleByCity.ContainsKey(grant.baseId)) fields.Add(CityFields.Durability);
                var profile = id.DataProfile ?? throw new InvalidOperationException(L.Compatibility.Unavailable);
                if (ProfiledEdits.Block(profile, fields) is { } block) throw new InvalidOperationException(block);
                CheckFieldCode(profile, fields);
            }

            private void CheckFieldCode(GameDataProfile profile, IEnumerable<FieldDef> fields)
            {
                var handle = OpenRead(reader.ProcessId);
                try
                {
                    ProfiledEdits.RequireCode(profile, fields, guard =>
                    {
                        ulong address = checked(reader.ModuleBase + guard.Rva);
                        RequireEditPage(handle, address, guard.Length, PageExecuteRead, reader.ModuleBase);
                        return ReadBytes(handle, address, guard.Length);
                    });
                }
                finally { CloseHandle(handle); }
            }
        }

        // This boundary runs once, after read-only preflight and immediately
        // before publishing a frame or attempting the first record write.
        internal sealed class ReloadAttempt(ReloadHistory history, string root, GameIdentity reader, AdvancedTrial kind, bool use)
        {
            internal bool Invalidated { get; private set; }
            internal bool Attempted { get; private set; }

            internal void Begin(CancellationToken token)
            {
                if (Invalidated) throw new InvalidOperationException(L.Errors.StateMoved);
                token.ThrowIfCancellationRequested();
                if (use)
                {
                    try { history.RequireSource(root, reader, kind); }
                    catch { Invalidated = true; throw; }
                }
                token.ThrowIfCancellationRequested();
                Invalidated = true;
                history.Withdraw(root, reader, kind);
                Attempted = true;
            }
        }

        // The only live route for a reload trial. A log, UI selection or
        // successful native return alone can never grant access.
        internal sealed class ReloadRun(ReloadTarget target, GameIdentity reader, GameLayout layout,
            GameSnapshot expected, AdvancedReview baseline, CompatibilityReview? review, AdvancedPermit? access, ReloadHistory history,
            string root)
        {
            private readonly ReloadAttempt attempt = new(history, root, reader, target.Kind, access is not null);
            internal bool Attempted => attempt.Attempted;
            internal bool Invalidated => attempt.Invalidated || access is { revoked: true } || codeRejected;
            private bool codeRejected;
            internal bool Executed { get; private set; }
            private readonly ReloadReader inspection = new(reader);
            internal (GameIdentity Reader, ReloadEvidence Evidence)? Completed { get; private set; }
            private int started;
            private AdvancedTrial Kind => target.Kind;

            private void RequireEligible(CompatibilityReview? compatible, GameLayout current, GameSnapshot sample, AdvancedReview report)
            {
                CheckReload(reader.Permit is null && sample.Pace == GamePace.Paused &&
                    AdvancedTrialPolicy.PlayerEligible(sample, Kind) &&
                    TrialFingerprint.Current(reader, Kind, report) &&
                    AdvancedTrialPolicy.SameEvidence(baseline, report, Kind) &&
                    (reader.ReadOnly
                        ? compatible is not null && AdvancedTrialPolicy.Candidate(compatible, reader, current, sample, report, Kind)
                        : compatible is null && reader.Edition?.Native == GameBuildProfiles.NovemberNative &&
                            GameCommandProfile.Supports(reader, target.Command)));
            }

            private void Dispatch(GameIdentity id, ReloadReader.Pair before, object request, Action begin)
            {
                var state = before.State;
                int source = target.Source, destination = target.Destination;
                switch (request)
                {
                    case RecordEdit[] edits when Kind is AdvancedTrial.OwnedItems or AdvancedTrial.Alliance:
                        var local = inspection.CommandFields(Kind, id, edits);
                        WithProfiledEditSession(id, layout, (handle, fresh) =>
                        {
                            CheckReload(CommandWorld.Play(fresh) == CommandWorld.Play(state) &&
                                CommandWorld.Capture(reader.ReadOnly ? ReadSnapshot(reader, layout) : fresh, before.Catalog) == before.First);
                            inspection.CheckList(target, fresh, false);
                            return ApplyProfiledEdits(handle, id, local, layout, fresh, edits, beforeChange: begin);
                        });
                        if (Kind == AdvancedTrial.Alliance) CheckReload(SyncForceAgreements(id, layout, edits).Count == 1);
                        else CheckReload(SyncOwnedItems(id, edits, requireAddition: true).Count == 0);
                        break;
                    case CommandObservation.Grant grant:
                        GiveBase(id, layout, source, BaseGrants.Address(state, source), grant.ruler, state.OfficerById[grant.ruler].Address, begin);
                        var received = ReadSnapshot(reader, layout, state);
                        CheckReload(CommandObservation.Confirm(target.Command, grant, state, received, false));
                        var kept = BaseGrants.KeptValues(state, received, source);
                        CheckReload(!kept.Refused);
                        var back = kept.Edits.Where(e => e.Changes.Count > 0).ToArray();
                        if (back.Length != 0) Apply(id, back, expectedLayout: layout);
                        break;
                    case OfficerCaptivity.Request capture:
                        ApplyCaptivity(id, layout, PrepareCaptivity(id, layout, state, capture), begin);
                        break;
                    case CommandObservation.Move:
                        var officer = state.OfficerById[source];
                        ApplyTransfer(id, layout, state, officer, Transfer.Move, destination,
                            Transfers.Plan(state, officer, Transfer.Move, destination), begin);
                        break;
                    case OfficerRevival.Request revive:
                        ApplyRevival(id, layout, state, revive, begin);
                        break;
                    case CityIndependence.Request city:
                        MakeCityIndependent(id, layout, city, begin);
                        break;
                    case ForceSurrenders.Request surrender:
                        SurrenderForce(id, layout, surrender, begin);
                        break;
                    case CommandObservation.Demo:
                        CheckReload(EndDemoPlay(id, layout, source, begin).ByGame);
                        break;
                    default: throw new InvalidOperationException(L.Compatibility.Unavailable);
                }
            }

            internal ReloadResult Run(Func<GameIdentity, IReadOnlySet<GameFeature>> inspectTables,
                Action<object> record, Action<ReloadPhase> progress, CancellationToken token)
            {
                if (Interlocked.Exchange(ref started, 1) != 0 || AdvancedTrialPolicy.ReloadCommand(Kind) is null)
                    throw new InvalidOperationException(L.Compatibility.Unavailable);
                try
                {
                    return Execute(inspectTables, record, progress, token);
                }
                catch
                {
                    Completed = null;
                    if (Invalidated) access?.Revoke();
                    throw;
                }
            }

            private ReloadResult Execute(Func<GameIdentity, IReadOnlySet<GameFeature>> inspectTables,
                Action<object> record, Action<ReloadPhase> progress, CancellationToken token)
            {
                ulong play = CommandWorld.Play(expected);
                RequireEligible(review, layout, expected, baseline);
                if (access is not null)
                {
                    CheckReload(!access.Testing && reader.ReadOnly && ReferenceEquals(access.data.DataProfile, review!.Profile) &&
                        access.Allows(access.Identity, Kind));
                    access.RequireCurrent(access.Identity, layout, expected.Session);
                }
                inspection.RequireWorld(layout, play);
                token.ThrowIfCancellationRequested();
                var verified = reader.ReadOnly ? ReviewCompatibility(reader, layout, inspectTables) : null;
                var firstReport = ReviewAdvanced(reader, layout, play, token);
                access?.RequireEvidence(firstReport);
                var before = inspection.ReadPair(layout, play, false, token, target);
                RequireEligible(verified, layout, before.State, firstReport);
                CheckReload(before.First == CommandWorld.Capture(expected, before.Catalog));
                object request = target.Prepare(before.State);
                var temporary = verified is null ? null : new AdvancedPermit(reader.ForData(verified), Kind, before.State,
                    access?.sourceFingerprint ?? firstReport.Fingerprints.GetValueOrDefault(Kind));
                try
                {
                    var id = temporary?.Identity ?? reader;
                    CheckReload(GameCommandProfile.Supports(id, target.Command));
                    inspection.RequirePlan(Kind, id, before.State, request);
                    record(new { stage = "before", target, command = target.Command.ToString(), use = access is not null,
                        reader.ProcessId, reader.StartTimeUtc, reader.ModuleBase, reader.ExeHash, play, before.First, before.Second,
                        evidence = firstReport.Checks.Single(c => AdvancedTrialPolicy.Includes(Kind, c)).Evidence });
                    inspection.RequireWorld(layout, play);
                    inspection.RequireFrame();
                    access?.RequireCurrent(access.Identity, layout, before.State.Session);
                    temporary?.RequireCode();
                    token.ThrowIfCancellationRequested();
                    Dispatch(id, before, request, () =>
                    {
                        token.ThrowIfCancellationRequested();
                        access?.RequireCurrent(access.Identity, layout, before.State.Session);
                        temporary?.RequireCode();
                        attempt.Begin(token);
                    });
                    CheckReload(Attempted);
                }
                finally
                {
                    codeRejected = temporary is { revoked: true };
                    temporary?.Revoke();
                }

                inspection.RequireFrame();
                var changed = inspection.ReadPair(layout, play, true, token, target);
                CheckReload(CommandObservation.Confirm(target.Command, request, before.State, changed.State, false) &&
                    changed.First != before.First);
                if (Kind == AdvancedTrial.GiveBase)
                {
                    var kept = BaseGrants.KeptValues(before.State, changed.State, target.Source);
                    CheckReload(!kept.Refused && kept.Edits.All(e => e.Changes.Count == 0));
                }
                Executed = true;
                record(new { stage = "executed", changed.First, changed.Second });
                if (access is not null)
                {
                    access.RequireCurrent(access.Identity, layout, changed.State.Session);
                    var currentReport = ReviewAdvanced(reader, layout, play, token);
                    CheckReload(AdvancedTrialPolicy.SameEvidence(firstReport, currentReport, Kind));
                    return new(layout, changed.State, changed.Catalog, review, currentReport, null, null);
                }

                var recovery = new CommandRecovery(reader, play, before.First);
                progress(recovery.Phase);
                while (recovery.Phase != ReloadPhase.Loaded)
                {
                    if (token.WaitHandle.WaitOne(350)) token.ThrowIfCancellationRequested();
                    inspection.Responding();
                    var session = ReadSession(reader);
                    var previous = recovery.Phase;
                    recovery.Observe(reader, session);
                    if (recovery.Phase == previous) continue;
                    record(new { stage = recovery.Phase.ToString(), session.Evidence });
                    CheckReload(recovery.Phase != ReloadPhase.Failed);
                    progress(recovery.Phase);
                }

                ulong restored = recovery.LoadedWorld;
                var current = ReadCurrentLayout(reader);
                inspection.RequireWorld(current, restored);
                var fresh = reader.ReadOnly ? ReviewCompatibility(reader, current, inspectTables) : null;
                var report = ReviewAdvanced(reader, current, restored, token);
                var after = inspection.ReadPair(current, restored, false, token, target);
                RequireEligible(fresh, current, after.State, report);
                CheckReload(AdvancedTrialPolicy.SameEvidence(firstReport, report, Kind) &&
                    recovery.Confirm(reader, CommandWorld.Play(after.State), after.First, after.Second));
                var restoredId = fresh is null ? reader : reader.ForData(fresh);
                inspection.RequirePlan(Kind, restoredId, after.State, target.Prepare(after.State));
                var held = InspectFields(reader);
                record(new { stage = "restored", restored, after.First, after.Second,
                    evidence = report.Checks.Single(c => AdvancedTrialPolicy.Includes(Kind, c)).Evidence });
                token.ThrowIfCancellationRequested();
                inspection.RequireWorld(current, restored);
                Completed = (reader, ReloadEvidence.FromRecovery(reader, Kind, recovery, firstReport, report));
                var grants = BindReloads(history.Remember(this), reader, current, after.State, fresh, report, inspection, token, Kind);
                return new(current, after.State, after.Catalog, fresh, report, grants, held);
            }
        }
    }
}
#endif
