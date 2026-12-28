// -lpSample <file>: copies the main thread's stack every few ms and walks the copy afterwards, so the thread is held only
// for the copy and nothing of the game's is patched. symbols.py names the engine's own functions.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static unsafe class Sampler
{
    [DllImport("kernel32")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32")] static extern IntPtr OpenThread(uint access, bool inherit, uint id);
    [DllImport("kernel32")] static extern uint SuspendThread(IntPtr h);
    [DllImport("kernel32")] static extern uint ResumeThread(IntPtr h);
    [DllImport("kernel32")] static extern int GetThreadContext(IntPtr h, byte* ctx);
    [DllImport("kernel32")] static extern void GetCurrentThreadStackLimits(out ulong low, out ulong high);
    [DllImport("kernel32", EntryPoint = "RtlMoveMemory")] static extern void Copy(byte* to, byte* from, UIntPtr n);
    [DllImport("ntdll")] static extern IntPtr RtlLookupFunctionEntry(ulong pc, out ulong image, IntPtr history);
    [DllImport("ntdll")] static extern IntPtr RtlVirtualUnwind(uint type, ulong image, ulong pc, IntPtr entry, byte* ctx, out IntPtr data, out ulong frame, IntPtr pointers);
    [DllImport("ntdll")] static extern IntPtr RtlPcToFileHeader(IntPtr pc, out IntPtr image);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern uint GetModuleFileNameW(IntPtr h, StringBuilder s, uint n);
    [DllImport("winmm")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("mono-2.0-bdwgc")] static extern IntPtr mono_get_root_domain();
    [DllImport("mono-2.0-bdwgc")] static extern IntPtr mono_jit_info_table_find(IntPtr domain, IntPtr ip);
    [DllImport("mono-2.0-bdwgc")] static extern IntPtr mono_jit_info_get_method(IntPtr ji);
    [DllImport("mono-2.0-bdwgc")] static extern IntPtr mono_method_full_name(IntPtr m, bool signature);

    const int CtxSize = 1232, Flags = 0x30, Rsp = 0x98, Rip = 0xF8, MaxStack = 1 << 20;
    static readonly int[] Kept = { 0x90, 0x98, 0xA0, 0xA8, 0xB0, 0xD8, 0xE0, 0xE8, 0xF0 }; // rbx rsp rbp rsi rdi r12-r15
    static ulong _high; static IntPtr _main; static byte* _ctx, _stack; static readonly Dictionary<ulong, int> Ids = new Dictionary<ulong, int>(); static readonly Dictionary<string, int> Names = new Dictionary<string, int>();
    static StreamWriter _out; static Func<double> _now;

    // Called on the main thread.
    internal static void Begin(string file, Func<double> now, double seconds)
    {
        ulong low; GetCurrentThreadStackLimits(out low, out _high); _main = OpenThread(0x1FFFFF, false, GetCurrentThreadId());
        _ctx = (byte*)(((long)Marshal.AllocHGlobal(CtxSize + 16) + 15) & ~15L); _stack = (byte*)(((long)Marshal.AllocHGlobal(2 * MaxStack) + 15) & ~15L);
        _out = new StreamWriter(file); _now = now; timeBeginPeriod(1);
        new Thread(() => { try { Loop(seconds); } catch (Exception e) { _out.WriteLine("ERROR " + e); } _out.Dispose(); }) { IsBackground = true, Priority = System.Threading.ThreadPriority.Highest }.Start();
    }

    // Nothing is allocated between the two: the main thread may hold a lock.
    static int Grab()
    {
        *(uint*)(_ctx + Flags) = 0x10000B; // control, integer, floating point
        if (SuspendThread(_main) == uint.MaxValue) return -1;
        int n = -1;
        if (GetThreadContext(_main, _ctx) != 0) { ulong sp = *(ulong*)(_ctx + Rsp); if (sp < _high && _high - sp <= MaxStack) { n = (int)(_high - sp); Copy(_stack, (byte*)sp, (UIntPtr)(ulong)n); } }
        ResumeThread(_main); return n;
    }

    static void Loop(double seconds)
    {
        // Every stub is compiled before it is needed with the thread held: once round on a thread of no importance.
        IntPtr real = _main; ulong realHigh = _high; var up = new ManualResetEvent(false); var done = new ManualResetEvent(false); ulong its = 0; uint id = 0;
        new Thread(() => { ulong l; GetCurrentThreadStackLimits(out l, out its); id = GetCurrentThreadId(); up.Set(); done.WaitOne(); }) { IsBackground = true }.Start();
        up.WaitOne(); Thread.Sleep(5); _main = OpenThread(0x1FFFFF, false, id); _high = its; int tried = Grab(); done.Set(); _out.WriteLine("NOTE tried on another thread: " + tried + " bytes");
        _main = real; _high = realHigh;
        double end = _now() + seconds * 1000; var line = new StringBuilder(); int count = 0; var w = Stopwatch.StartNew(); double held = 0;
        while (_now() < end)
        {
            double t = _now(); w.Restart(); int n = Grab(); held += w.Elapsed.TotalMilliseconds; count++;
            if (n > 0) { line.Length = 0; line.Append("S\t").Append(t.ToString("0")).Append('\t'); Walk((ulong)n, line); _out.WriteLine(line); }
            Thread.Sleep(4);
        }
        _out.WriteLine("END " + count + " samples, held " + held.ToString("0") + " ms");
    }

    static void Walk(ulong n, StringBuilder line)
    {
        ulong lo = _high - n, to = (ulong)_stack;
        for (int depth = 0; depth < 200; depth++)
        {
            foreach (int r in Kept) { ulong v = *(ulong*)(_ctx + r); if (v >= lo && v < _high) *(ulong*)(_ctx + r) = v - lo + to; }
            ulong ip = *(ulong*)(_ctx + Rip), sp = *(ulong*)(_ctx + Rsp); if (ip == 0 || sp < to || sp >= to + n - 8) break;
            line.Append(Id(ip)).Append(' ');
            ulong image; IntPtr entry = RtlLookupFunctionEntry(ip, out image, IntPtr.Zero);
            if (entry == IntPtr.Zero) { *(ulong*)(_ctx + Rip) = *(ulong*)sp; *(ulong*)(_ctx + Rsp) = sp + 8; }
            // A function that finds its frame by a register has it read through that register: it must point into the copy.
            else if (!FrameKnown((byte*)image + *(uint*)((byte*)entry + 8), to, to + n)) break;
            else { IntPtr d; ulong f; RtlVirtualUnwind(0, image, ip, entry, _ctx, out d, out f, IntPtr.Zero); }
        }
    }

    static bool FrameKnown(byte* unwind, ulong lo, ulong hi)
    {
        int register = unwind[3] & 15; if (register == 0) return true;
        ulong v = *(ulong*)(_ctx + 0x78 + 8 * register); return v >= lo && v < hi;
    }

    static int Id(ulong ip)
    {
        int id; if (Ids.TryGetValue(ip, out id)) return id;
        string name; IntPtr image; RtlPcToFileHeader((IntPtr)(long)ip, out image);
        if (image != IntPtr.Zero) { var s = new StringBuilder(520); GetModuleFileNameW(image, s, 520); name = "N\t" + s + "\t" + (ip - (ulong)image.ToInt64()).ToString("x"); }
        else { IntPtr ji = mono_jit_info_table_find(mono_get_root_domain(), (IntPtr)(long)ip); name = "M\t" + (ji == IntPtr.Zero ? "?" : Marshal.PtrToStringAnsi(mono_method_full_name(mono_jit_info_get_method(ji), false))); }
        if (!Names.TryGetValue(name, out id)) { Names[name] = id = Names.Count; _out.WriteLine("F\t" + id + "\t" + name); }
        return Ids[ip] = id;
    }
}
