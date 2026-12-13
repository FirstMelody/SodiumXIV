// Supporting types from FramePerfect 5e412fb.
using System.Runtime.InteropServices;
namespace FramePerfect;
internal enum CheckLevel
{
    Ok,
    Info,
    Recommend,
    Change,
}

internal sealed record SettingCheck(string Option, string Current, CheckLevel Level, string Advice);

internal static unsafe class TestRunner
{
    [DllImport("dwmapi.dll")]
    internal static extern int DwmGetCompositionTimingInfo(nint hwnd, DwmTimingInfo* info);

    // dwmapi.h DWM_TIMING_INFO, pack(1). Only the first 64 bytes are read; Rest keeps the size right (292 bytes).
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct DwmTimingInfo
    {
        public uint CbSize;
        public uint RateRefreshNum, RateRefreshDen;
        public ulong QpcRefreshPeriod;
        public uint RateComposeNum, RateComposeDen;
        public ulong QpcVBlank;
        public ulong CRefresh;
        public uint CDXRefresh;
        public ulong QpcCompose;
        public ulong CFrame;
        public fixed byte Rest[292 - 64];
    }
}
