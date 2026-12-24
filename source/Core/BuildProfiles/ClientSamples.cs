#if LOCAL_DEVELOPER
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace San14Tenkazu;

// Request the client of this one verified HWND. There is no desktop fallback.
// PrintWindow can block in the owner, so callers bound the wait and recover
// independently. The worker owns all GDI objects until the call returns.
internal sealed class ClientSamples
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, Bits;
        internal uint Compression, ImageSize, X, Y, Used, Important;
    }

    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr source);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref Header info, uint mode,
        out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();

    private readonly GameIdentity game;
    private readonly IntPtr window;
    private readonly int width, height;

    internal ClientSamples(GameIdentity id)
    {
        game = id;
        using var process = Process.GetProcessById(id.ProcessId);
        window = process.MainWindowHandle;
        if (!GetClientRect(window, out var rect)) throw new IOException("No game client area");
        width = rect.Right;
        height = rect.Bottom;
        Check();
    }

    private void Check()
    {
        if (!GameMemory.IsSameGame(game) || window == IntPtr.Zero || !IsWindowVisible(window) || IsIconic(window) ||
            GetWindowThreadProcessId(window, out uint pid) == 0 || pid != game.ProcessId ||
            !GetClientRect(window, out var rect) || width != rect.Right || height != rect.Bottom ||
            width is < 640 or > 8192 || height is < 360 or > 4320)
            throw new IOException("Game client is unavailable or changed");
    }

    internal Task<byte[]> SampleAsync(CancellationToken token) =>
        Task.Run(Sample, token).WaitAsync(TimeSpan.FromSeconds(2), token);

    private byte[] Sample()
    {
        Check();
        var info = new Header { Size = (uint)Marshal.SizeOf<Header>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
        var dc = CreateCompatibleDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) throw new IOException("Client memory DC unavailable");
        IntPtr image = IntPtr.Zero, prior = IntPtr.Zero;
        try
        {
            image = CreateDIBSection(dc, ref info, 0, out var pixels, IntPtr.Zero, 0);
            if (image == IntPtr.Zero || pixels == IntPtr.Zero) throw new IOException("Client buffer unavailable");
            prior = SelectObject(dc, image);
            Check();
            if (prior == IntPtr.Zero || prior == new IntPtr(-1) || !PrintWindow(window, dc, 3) || !GdiFlush())
                throw new IOException("Game client did not supply a frame");
            Check();
            const int w = VisualEvidence.Width, h = VisualEvidence.Height;
            var result = new byte[w * h * 3];
            for (int y = 0; y < h; ++y)
            for (int x = 0; x < w; ++x)
            {
                // Exclude the border and HUD. Keep RGB values only in memory.
                int row = height / 5 + y * height * 3 / (5 * h);
                int col = width / 5 + x * width * 3 / (5 * w);
                int value = Marshal.ReadInt32(pixels, 4 * (row * width + col));
                int offset = 3 * (y * w + x);
                result[offset] = (byte)value;
                result[offset + 1] = (byte)(value >> 8);
                result[offset + 2] = (byte)(value >> 16);
            }
            return result;
        }
        finally
        {
            if (prior != IntPtr.Zero && prior != new IntPtr(-1)) SelectObject(dc, prior);
            if (image != IntPtr.Zero) DeleteObject(image);
            DeleteDC(dc);
        }
    }
}
#endif
