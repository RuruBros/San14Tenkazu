using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace San14Tenkazu;

// Strict quiescence: never write a partly executing instruction or a routine with a return
// address on a suspended stack. All scans are conservative; an uncertain stack refuses the edit.
internal sealed class RuntimeProcessFreeze : IDisposable
{
    private const int ThreadSuspendCount = 35;
    private const int MaximumThreadPasses = 64;
    private readonly IntPtr process;
    private bool suspended;
    // Threads this lease suspended one by one, when the process-wide call did not do it.
    private readonly List<IntPtr> threads = [];
    private int answer;
    private RuntimeProcessFreeze(IntPtr process) { this.process = process; }

    // processWide: false skips the process-wide call, so that checks exercise the thread-by-thread path everywhere.
    internal static RuntimeProcessFreeze Acquire(IntPtr process, int pid, (ulong Start, ulong End)[] ranges, bool processWide = true)
    {
        var lease = new RuntimeProcessFreeze(process);
        try
        {
            // Only STATUS_SUCCESS is the kernel's own answer. Software that hooks the call can answer with another
            // non-negative status and suspend nothing (Fasoo DRM's f_sps.dll answers 1). The answer is therefore not
            // trusted: unless every thread's suspend count reads back as held, the threads are suspended one by one,
            // and CheckThread reads each count again before anything is written.
            lease.answer = processWide ? NtSuspendProcess(process) : 1;
            if (lease.answer < 0) throw new Win32Exception(L.RuntimeErrors.SuspendFailed($"{lease.answer:X8}"));
            lease.suspended = processWide && lease.answer == 0;
            if (!lease.suspended || !AllSuspended(pid)) lease.SuspendThreads(pid);
            int[] ids = Threads(pid);
            foreach (int id in ids) lease.CheckThread(id, ranges);
            if (!ids.SequenceEqual(Threads(pid))) throw new InvalidOperationException(L.RuntimeErrors.ThreadsChanged);
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    private static int[] Threads(int pid)
    {
        using var p = Process.GetProcessById(pid);
        return p.Threads.Cast<ProcessThread>().Select(t => t.Id).Order().ToArray();
    }

    private static bool AllSuspended(int pid)
    {
        foreach (int id in Threads(pid))
        {
            IntPtr thread = OpenThread(0x0040, false, (uint)id);
            if (thread == IntPtr.Zero) return false;
            try { if (SuspendCount(thread) is not > 0) return false; }
            finally { CloseHandle(thread); }
        }
        return true;
    }

    // null when the count cannot be read.
    private static uint? SuspendCount(IntPtr thread)
    {
        byte[] count = new byte[4];
        return NtQueryInformationThread(thread, ThreadSuspendCount, count, count.Length, out _) < 0 ? null : BitConverter.ToUInt32(count);
    }

    // A thread still running can start another, so the list is read again until a pass finds none left to suspend.
    private void SuspendThreads(int pid)
    {
        var held = new HashSet<int>();
        for (int pass = 0; pass < MaximumThreadPasses; pass++)
        {
            bool found = false;
            foreach (int id in Threads(pid))
            {
                if (held.Contains(id)) continue;
                found = true;
                IntPtr thread = OpenThread(0x0002, false, (uint)id);
                // One that ended since it was listed is gone from the next pass; CheckThread refuses any other.
                if (thread == IntPtr.Zero) continue;
                if (SuspendThread(thread) == uint.MaxValue)
                {
                    int error = Marshal.GetLastWin32Error();
                    CloseHandle(thread);
                    throw new Win32Exception(error);
                }
                threads.Add(thread); held.Add(id);
            }
            if (!found) return;
        }
        throw new InvalidOperationException(L.RuntimeErrors.ThreadsChanged);
    }

    private void CheckThread(int id, (ulong Start, ulong End)[] ranges)
    {
        IntPtr thread = OpenThread(0x0008 | 0x0040, false, (uint)id);
        if (thread == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        IntPtr buffer = Marshal.AllocHGlobal(1248);
        IntPtr aligned = (IntPtr)((buffer.ToInt64() + 15) & ~15L);
        try
        {
            if (SuspendCount(thread) is not > 0) throw new Win32Exception(L.RuntimeErrors.SuspendFailed($"{answer:X8}"));
            Marshal.Copy(new byte[1232], 0, aligned, 1232);
            Marshal.WriteInt32(aligned, 48, 0x00100001); // AMD64 CONTEXT_CONTROL
            if (!GetThreadContext(thread, aligned)) throw new Win32Exception(Marshal.GetLastWin32Error());
            ulong rip = unchecked((ulong)Marshal.ReadInt64(aligned, 248));
            ulong rsp = unchecked((ulong)Marshal.ReadInt64(aligned, 152));
            bool Affected(ulong value) => ranges.Any(r => value >= r.Start && value < r.End);
            if (Affected(rip)) throw new InvalidOperationException(L.RuntimeErrors.FunctionExecuting);
            byte[] basic = new byte[48];
            int status = NtQueryInformationThread(thread, 0, basic, basic.Length, out _);
            if (status < 0) throw new Win32Exception(L.RuntimeErrors.ThreadQueryFailed($"{status:X8}"));
            ulong teb = BitConverter.ToUInt64(basic, 8);
            byte[] bounds = Read(teb + 8, 16);
            ulong top = BitConverter.ToUInt64(bounds), bottom = BitConverter.ToUInt64(bounds, 8);
            if (rsp < bottom || rsp > top || top - rsp > 4 * 1024 * 1024)
                throw new InvalidOperationException(L.RuntimeErrors.StackRangeUnknown);
            byte[] stack = Read(rsp, checked((int)(top - rsp)));
            for (int offset = 0; offset + 8 <= stack.Length; offset += 8)
                if (Affected(BitConverter.ToUInt64(stack, offset)))
                    throw new InvalidOperationException(L.RuntimeErrors.ReturnAddressExecuting);
        }
        finally { Marshal.FreeHGlobal(buffer); CloseHandle(thread); }
    }

    private byte[] Read(ulong address, int length)
    {
        if (length == 0) return [];
        byte[] bytes = new byte[length];
        if (!ReadProcessMemory(process, (IntPtr)unchecked((long)address), bytes, (UIntPtr)length, out var read) || read.ToUInt64() != (ulong)length)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return bytes;
    }

    // Every thread is resumed before a failure is reported: one that stays suspended would hang the game.
    public void Dispose()
    {
        int failure = 0;
        for (int i = threads.Count - 1; i >= 0; i--)
        {
            if (ResumeThread(threads[i]) == uint.MaxValue && failure == 0) failure = Marshal.GetLastWin32Error();
            CloseHandle(threads[i]);
        }
        threads.Clear();
        if (suspended)
        {
            int status = NtResumeProcess(process);
            if (status < 0) throw new Win32Exception(L.RuntimeErrors.ResumeFailed($"{status:X8}"));
            suspended = false;
        }
        if (failure != 0) throw new Win32Exception(L.RuntimeErrors.ResumeFailed($"{failure:X8}"));
    }

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtQueryInformationThread(IntPtr thread, int info, byte[] value, int size, out int returned);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint SuspendThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetThreadContext(IntPtr thread, IntPtr context);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] buffer, UIntPtr size, out UIntPtr read);
}
