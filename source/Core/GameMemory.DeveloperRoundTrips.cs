#if LOCAL_DEVELOPER
using System.Diagnostics;
using System.Runtime.InteropServices;
using Camera = San14Tenkazu.RoundTripChecks.Camera;

namespace San14Tenkazu;

internal static partial class GameMemory
{
    private static ulong RequireTrialWorld(GameSnapshot snapshot)
    {
        if (snapshot is not { ActivePlayer: not null, Pace: GamePace.Paused, Date: not null, Hour: >= 0 and <= 23,
            Session: { IsPlaying: true, Entries.Length: >= 3 } session } || session.Entries[2].Address == 0)
            throw new InvalidOperationException(L.Errors.StateMoved);
        return session.Entries[2].Address;
    }

    private static void RequireTrialSnapshot(GameSnapshot expected, GameSnapshot now)
    {
        if (now.Session is not { IsPlaying: true, Entries.Length: >= 3 } session ||
            session.Entries[2].Address != RequireTrialWorld(expected) || !now.SamePlayerAs(expected) ||
            now.Hour != expected.Hour || now.Date != expected.Date)
            throw new InvalidOperationException(L.Errors.StateMoved);
    }

    internal static int VerifyRegisteredCommand(GameIdentity reader, GameLayout layout, GameSnapshot expected,
        AdvancedReview baseline, AdvancedTrial kind, Action<object> record)
    {
        if (reader.Edition?.Native != GameBuildProfiles.NovemberNative || reader.Permit is not null)
            throw new InvalidOperationException(L.Compatibility.Unavailable);
        var play = RequireTrialWorld(expected);
        var before = ReviewAdvanced(reader, layout, play, CancellationToken.None);
        if (!AdvancedTrialPolicy.SameEvidence(baseline, before, kind))
            throw new InvalidOperationException(L.Errors.StateMoved);
        int count = RoundTripCommand(reader, layout, expected, kind, record);
        var after = ReviewAdvanced(reader, layout, play, CancellationToken.None);
        if (!AdvancedTrialPolicy.SameEvidence(before, after, kind))
            throw new InvalidOperationException(L.Errors.StateMoved);
        RequireTrialSnapshot(expected, ReadSnapshot(reader, layout, expected));
        record(new { stage = "verified-and-restored", group = kind.ToString(), after.CheckedUtc });
        return count;
    }

    private static int RoundTripCommand(GameIdentity id, GameLayout layout, GameSnapshot expected,
        AdvancedTrial kind, Action<object> record)
    {
        if (id.Edition?.Native != GameBuildProfiles.NovemberNative && !(id.HasPermit(kind) && id.Permit!.Testing))
            throw new InvalidOperationException(L.Compatibility.Unavailable);
        RequireTrialSnapshot(expected, ReadSnapshot(id, layout, expected));
        var date = expected.Date!.Value;
        GameClock original = new(new(date.Year, date.Month, date.Day), expected.Hour);
        var play = RequireTrialWorld(expected);
        record(new { stage = "command-before", group = kind.ToString(), id.ProcessId, id.StartTimeUtc, id.ExeHash,
            play, layout.State, original.Date.Year, original.Date.Month, original.Date.Day, original.Hour });
        switch (kind)
        {
            case AdvancedTrial.Calendar:
                RequireCalendarLayout(id, layout);
                var applied = WithProfiledEditSession(id, layout, (handle, current) =>
                {
                    RequireTrialSnapshot(expected, current);
                    CheckClockWrite(handle, id, layout);
                    RequireEditPage(handle, layout.State + CalendarEdits.DateOffset - 8, 21, PageReadWrite);
                    return RoundTripChecks.Clock(new ProcessMemory(handle), layout.Tables.State, layout.State,
                        id.Classes.World, original);
                });
                record(new { stage = "clock-restored", applied.Date.Day, applied.Hour, neighborsRestored = true });
                break;
            case AdvancedTrial.Camera:
                RoundTripCamera(id, layout, play, original, record);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputStamp { internal uint Size, Time; }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref InputStamp stamp);

    private static uint InputTime()
    {
        var stamp = new InputStamp { Size = (uint)Marshal.SizeOf<InputStamp>() };
        return GetLastInputInfo(ref stamp) ? stamp.Time : throw new InvalidOperationException(L.Errors.StateMoved);
    }

    private static Camera ReadTrialPose(IntPtr handle, GameIdentity id, bool idle)
    {
        if (NovemberCamera.Check(handle, id, idle) is { } error) throw new InvalidOperationException(error);
        var pos = ReadBytes(handle, id.ModuleBase + NovemberCamera.Keeper + MainCamera + 0x50, 24);
        return new(BitConverter.ToDouble(pos), BitConverter.ToDouble(pos, 8), BitConverter.ToDouble(pos, 16),
            BitConverter.ToSingle(ReadBytes(handle, id.ModuleBase + 0x1A23578, 4)),
            BitConverter.ToSingle(ReadBytes(handle, id.ModuleBase + 0x2144AD0, 4)));
    }

    private static void RoundTripCamera(GameIdentity id, GameLayout layout, ulong play, GameClock clock, Action<object> record)
    {
        uint input = InputTime();
        var build = GameBuildProfiles.NovemberNative;
        IntPtr handle = OpenRead(id.ProcessId);
        try
        {
            ulong Pointer(ulong address) => ReadPointers(handle, address, 1)[0];
            ulong manager = Pointer(id.ModuleBase + build.SceneManagerRva);
            ulong scene = manager == 0 ? 0 : Pointer(manager + GameBuildFacts.Scene.SceneOffset);
            Camera Sample(bool idle)
            {
                if (InputTime() != input || scene == 0 || Pointer(id.ModuleBase + build.SceneManagerRva) != manager ||
                    BitConverter.ToInt32(ReadBytes(handle, manager + GameBuildFacts.Scene.ManagerStateOffset, 4)) != 0 ||
                    Pointer(manager + GameBuildFacts.Scene.SceneOffset) != scene ||
                    RequirePlayingSession(id).Entries[2].Address != play ||
                    CalendarEdits.Read(new ProcessMemory(handle), layout.Tables.State, layout.State, id.Classes.World) != clock ||
                    Pointer(id.ModuleBase + build.UpdateSlotRva) != id.ModuleBase + build.UpdateRva)
                    throw new InvalidOperationException(L.Errors.StateMoved);
                return ReadTrialPose(handle, id, idle);
            }

            var origin = Sample(true);
            var route = origin.Route();
            record(new { stage = "camera-route", route.Origin, route.Destination, origin, scene });
            Camera Move(Camera from, int target)
            {
                if (ReadPace(id, layout) != GamePace.Paused) throw new InvalidOperationException(L.Calendar.PauseFirst);
                void Check()
                {
                    if (!layout.SameStorage(ReadCurrentLayout(id)) || !from.Same(Sample(true)))
                        throw new InvalidOperationException(L.Errors.StateMoved);
                }
                if (MoveCamera(id, target, Check) is { } refusal) throw new InvalidOperationException(refusal);
                var timer = Stopwatch.StartNew();
                while (timer.ElapsedMilliseconds < 2500)
                {
                    Thread.Sleep(100);
                    var now = Sample(false);
                    if (!now.Finite || now.BaseX != origin.BaseX || now.BaseZ != origin.BaseZ)
                        throw new InvalidOperationException(L.Errors.StateMoved);
                    if (timer.ElapsedMilliseconds < CameraFlight || !now.At(target)) continue;
                    var stopped = Sample(true);
                    if (stopped.Same(now) && stopped.At(target) && timer.ElapsedMilliseconds <= 2500) return stopped;
                }
                throw new TimeoutException(L.Calls.WhyNoCamera);
            }

            Camera? arrived = null;
            try
            {
                arrived = Move(origin, route.Destination);
                // Do not run a fallible journal callback while the camera is away.
                var restored = Move(arrived.Value, route.Origin);
                if (!origin.Same(restored) || !ProfiledFrameCodeMatches(handle, id, build))
                    throw new InvalidOperationException(L.Errors.StateMoved);
                record(new { stage = "camera-restored", arrived, restored });
            }
            catch
            {
                record(new { stage = "camera-unconfirmed", reachedDestination = arrived.HasValue, arrived });
                throw;
            }
        }
        finally { CloseHandle(handle); }
    }
}
#endif
