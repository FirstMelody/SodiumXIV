using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FramePerfect;

internal static unsafe class LightProbe
{
    internal const int ConnectingPollMs = 2500, ConnectedPollMs = 10000;
    private const uint Th32csSnapProcess = 0x00000002u;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed char szExeFile[260];
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int Process32FirstW(nint hSnapshot, PROCESSENTRY32W* lppe);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int Process32NextW(nint hSnapshot, PROCESSENTRY32W* lppe);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int CloseHandle(nint hObject);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int IsWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int IsWindowVisible(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    internal static int PollIntervalMs(bool verified, bool connected) =>
        verified && connected ? ConnectedPollMs : ConnectingPollMs;

    internal static bool IsSingleProcess(string exeName, int selfPid)
    {
        var snap = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snap == 0 || snap == -1) return false;
        try
        {
            PROCESSENTRY32W entry = default;
            entry.dwSize = (uint)sizeof(PROCESSENTRY32W);
            if (Process32FirstW(snap, &entry) == 0) return false;
            int matches = 0;
            bool foundSelf = false;
            do
            {
                var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(entry.szExeFile);
                if (MemoryExtensions.Equals(name, exeName, StringComparison.OrdinalIgnoreCase))
                {
                    matches++;
                    if ((int)entry.th32ProcessID == selfPid) foundSelf = true;
                    if (matches > 1) return false;
                }
            } while (Process32NextW(snap, &entry) != 0);
            return matches == 1 && foundSelf;
        }
        finally
        {
            CloseHandle(snap);
        }
    }

    internal static bool IsOwnVisibleWindow(long hwnd, int selfPid) =>
        hwnd != 0 &&
        IsWindow((nint)hwnd) != 0 &&
        IsWindowVisible((nint)hwnd) != 0 &&
        GetWindowThreadProcessId((nint)hwnd, out var pid) != 0 &&
        pid == (uint)selfPid;

    internal static long ResolveWindow(long currentWindow, int selfPid)
    {
        if (IsOwnVisibleWindow(currentWindow, selfPid)) return currentWindow;
        using var self = Process.GetCurrentProcess();
        return self.MainWindowHandle;
    }
}
