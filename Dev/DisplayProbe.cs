using System.Runtime.InteropServices;

namespace FramePerfect;

// Gates DXGI swap-chain queries away from steady-state frames and reads the
// current monitor refresh rate directly through Win32 without touching DXGI.
internal sealed unsafe class DisplayProbe
{
    internal const long ExclusivePollMs = 500;
    internal const long IdlePollMs = 1000;
    internal const long RetryPollMs = 250;
    internal const long ModeSettleMs = 5000;
    private const uint FullscreenMode = 1;

    private nint lastSource, lastAttemptSource;
    private uint lastWidth, lastHeight;
    private bool lastResizing, lastForeground, lastTrial, lastActiveOutput, hasSample;
    private long nextPollAt, retryAt, settleUntil;
    private uint? screenMode;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfoEx
    {
        public uint Size;
        public int MonitorLeft, MonitorTop, MonitorRight, MonitorBottom;
        public int WorkLeft, WorkTop, WorkRight, WorkBottom;
        public uint Flags;
        public fixed char Device[32];
    }

    internal static int MonitorInfoSize => sizeof(MonitorInfoEx);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetMonitorInfoW(nint monitor, MonitorInfoEx* info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int EnumDisplaySettingsW(char* name, int mode, byte* dm);

    internal static int DisplayHz(char* deviceName)
    {
        if (!OperatingSystem.IsWindows() || deviceName == null) return 0;
        byte* dm = stackalloc byte[220];
        new Span<byte>(dm, 220).Clear();
        *(ushort*)(dm + 68) = 220;
        return EnumDisplaySettingsW(deviceName, -1, dm) != 0 ? *(int*)(dm + 184) : 0;
    }

    internal static int WindowHz(nint hwnd)
    {
        if (!OperatingSystem.IsWindows() || hwnd == 0) return 0;
        var monitor = MonitorFromWindow(hwnd, 2);
        if (monitor == 0) return 0;
        MonitorInfoEx info = default;
        info.Size = (uint)sizeof(MonitorInfoEx);
        if (GetMonitorInfoW(monitor, &info) == 0) return 0;
        return DisplayHz(info.Device);
    }

    internal void MarkTrial()
    {
        lastTrial = true;
        nextPollAt = 0;
        retryAt = 0;
    }

    // Switching between borderless and exclusive at the same resolution changes
    // neither the chain nor its size. The saved ScreenMode does change, and the
    // swap chain follows some frames later.
    internal void ObserveMode(long now, uint mode)
    {
        if (mode == screenMode) return;
        if (screenMode.HasValue)
        {
            settleUntil = now + ModeSettleMs;
            nextPollAt = 0;
        }
        screenMode = mode;
    }

    internal bool ShouldProbe(long now, nint source, uint devWidth, uint devHeight,
        bool resizing, bool foreground, bool activeOutput, bool exclusiveOutput, bool hasDisplaySize)
    {
        if (source == 0) return false;
        if (retryAt != 0 && now < retryAt && source == lastAttemptSource)
        {
            lastResizing = resizing;
            lastForeground = foreground;
            lastActiveOutput = activeOutput;
            return false;
        }
        bool sourceChanged = !hasSample || source != lastSource;
        bool sizeChanged = devWidth != lastWidth || devHeight != lastHeight;
        bool resizeFinished = !resizing && lastResizing;
        bool trialEnded = lastTrial;
        bool focusTrigger = foreground != lastForeground && (foreground || exclusiveOutput);
        bool activeEnded = !activeOutput && lastActiveOutput;
        bool retryDue = retryAt != 0 && now >= retryAt;
        lastResizing = resizing;
        lastForeground = foreground;
        lastActiveOutput = activeOutput;
        if (sourceChanged || sizeChanged || resizeFinished || trialEnded || focusTrigger || activeEnded || retryDue)
            return true;
        if (!hasDisplaySize || exclusiveOutput || !activeOutput || screenMode == FullscreenMode || now < settleUntil)
            return now >= nextPollAt;
        return false;
    }

    internal void Record(long now, nint source, uint devWidth, uint devHeight,
        bool resizing, bool foreground, bool activeOutput, bool exclusiveOutput,
        bool succeeded, bool hasDisplaySize)
    {
        lastResizing = resizing;
        lastForeground = foreground;
        lastActiveOutput = activeOutput;
        lastAttemptSource = source;
        if (!succeeded)
        {
            retryAt = now + RetryPollMs;
            nextPollAt = now + RetryPollMs;
            return;
        }
        hasSample = true;
        lastTrial = false;
        retryAt = 0;
        lastSource = source;
        lastWidth = devWidth;
        lastHeight = devHeight;
        nextPollAt = now + (!hasDisplaySize || now < settleUntil ? RetryPollMs :
            exclusiveOutput || screenMode == FullscreenMode ? ExclusivePollMs : IdlePollMs);
    }
}
