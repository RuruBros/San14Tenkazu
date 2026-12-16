using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using San14Tenkazu;
using San14Tenkazu.Tests;
using W = System.Windows;
using WC = System.Windows.Controls;
using WM = System.Windows.Media;
using WMI = System.Windows.Media.Imaging;
using WT = System.Windows.Threading;

internal static partial class RenderChecks
{
    private static void CheckEditRegressions(string storage)
    {
        Directory.CreateDirectory(storage);
        Environment.SetEnvironmentVariable("SAN14_NO_GPU", "1");
        var app = new W.Application { ShutdownMode = W.ShutdownMode.OnExplicitShutdown };
        SynchronizationContext.SetSynchronizationContext(new WT.DispatcherSynchronizationContext(WT.Dispatcher.CurrentDispatcher));
        CheckDisconnectedAiDraft(storage);
        CheckStaleTileFailure();
        var surface = new MapSurface();
        var retired = RetireMapData(surface);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int alive = retired.Count(r => r.IsAlive);
        GC.KeepAlive(surface);
        Require(alive == 0, $"Map retained {alive} of {retired.Length} disconnected snapshots");
        Console.WriteLine($"AI draft retained until discard, stale tiles redrawn, snapshots alive {alive}/{retired.Length}, gameAccess=false");
    }

    private static void PumpEditCheck(Func<bool> complete)
    {
        var watch = Stopwatch.StartNew();
        while (!complete())
        {
            if (watch.ElapsedMilliseconds > 15000) throw new TimeoutException("Edit regression fixture timed out");
            var frame = new WT.DispatcherFrame();
            WT.Dispatcher.CurrentDispatcher.BeginInvoke(WT.DispatcherPriority.Background, new Action(() => frame.Continue = false));
            WT.Dispatcher.PushFrame(frame);
            Thread.Sleep(1);
        }
    }

    private static void CheckDisconnectedAiDraft(string storage)
    {
        var editor = OfflineEditor(() => false, storage, storage, storage);
        static object? Field(object obj, string name) => obj.GetType().GetField(name, Hidden)!.GetValue(obj);
        void Set(string name, object? value) => typeof(EditorWindow).GetField(name, Hidden)!.SetValue(editor, value);
        bool Pending() => (bool)typeof(EditorWindow).GetProperty("HasPendingEdits", Hidden)!.GetValue(editor)!;
        void Run(string method, params object[] args)
        {
            var task = (Task)typeof(EditorWindow).GetMethod(method, Hidden)!.Invoke(editor, args)!;
            PumpEditCheck(() => task.IsCompleted);
            task.GetAwaiter().GetResult();
        }
        var identity = new GameIdentity(111, DateTime.UtcNow, 0x140000000, "fixture", true, TestGame.Classes);
        var trees = Enum.GetValues<AiTreeKind>().Select(k => new AiTree(k, 0, 0,
            [new AiNode(0, 1, 0, null, -1, 0, [], null, null)])).ToArray();
        var view = new AiView(trees, () => null, (_, _) => Task.FromResult(false));
        Set("game", identity);
        Set("snapshot", new TestGame().Build());
        Set("aiView", view);
        Set("aiTrees", trees);
        var map = (MapView)Field(editor, "map")!;
        map.ShowAi(view);
        ((WC.CheckBox)Field(view, "supplyProtection")!).IsChecked = true;
        Require(Pending(), "AI fixture did not create a draft");
        Run("WaitForSessionAsync", identity, new GameSessionObservation(GameSessionPhase.Title, 0, 0, []));
        Require(Pending() && view.Pending && Field(map, "ai") is null, "Disconnected AI draft lost or still attached");
        Run("OpenAiAsync");
        Require(ReferenceEquals(view, Field(map, "ai")) && view.Pending, "Reopened AI draft replaced");
        typeof(EditorWindow).GetMethod("FinishDiscard", Hidden)!.Invoke(editor, [true, false, null]);
        Require(Pending(), "Cancelled discard cleared AI draft");
        typeof(EditorWindow).GetMethod("FinishDiscard", Hidden)!.Invoke(editor, [true, true, null]);
        Require(!Pending() && Field(editor, "aiView") is null && Field(map, "ai") is null, "Discard retained AI view");
        editor.Close();
    }

    private static void CheckStaleTileFailure()
    {
        using var gate = new ManualResetEventSlim();
        int started = 0, redrawn = 0;
        var image = WMI.BitmapSource.Create(1, 1, 96, 96, WM.PixelFormats.Bgra32, null, new byte[4], 4);
        image.Freeze();
        var tiles = new MapTiles((key, owners, counties, game) =>
        {
            if (counties is null)
            {
                Interlocked.Increment(ref started);
                if (!gate.Wait(10000)) throw new TimeoutException();
                throw new IOException("Old content failed");
            }
            Interlocked.Increment(ref redrawn);
            return image;
        }, firstLevel: 1);
        tiles.Update(new W.Rect(40, 40, 5, 5), 8);
        int wanted = tiles.Pending;
        Require(SpinWait.SpinUntil(() => Volatile.Read(ref started) > 0, 5000), "No tile worker started");
        tiles.SetCounties([1, 2, 3]);
        gate.Set();
        PumpEditCheck(() => tiles.Pending == 0);
        Require(wanted > 0 && redrawn == wanted, $"Refreshed {redrawn}/{wanted} tiles after stale failure");
        tiles.Enabled = false;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] RetireMapData(MapSurface surface)
    {
        var refs = new List<WeakReference>();
        void Warm(string name, params object[] args) => typeof(MapSurface).GetMethod(name, Hidden)!.Invoke(surface, args);
        for (int i = 0; i < 8; i++)
        {
            var data = new TestGame().Officer(i + 1, "sample", 0, 1, 5).Build();
            refs.Add(new WeakReference(data));
            surface.SetSnapshot(data);
            // Each cache can have been last used on a different frame.
            if (i == 0) Warm("UnitSurname", data, data.Officers[0]);
            else if (i == 1) Warm("UnitForceMark", data, 0);
            else if (i == 2) Warm("SaveShieldLayout");
            else Warm("UnitOrder");
        }
        surface.SetSnapshot(null);
        return refs.ToArray();
    }
}
