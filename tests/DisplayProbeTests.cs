using System.Runtime.InteropServices;

namespace FramePerfect;

internal static class DisplayProbeTests
{
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDesktopWindow();

    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    internal static void Run()
    {
        var probe = new DisplayProbe();

        // Null swap chain never probes.
        Check(!probe.ShouldProbe(0, 0, 2560, 1600, false, true, true, false, false), "null swap chain");

        // First valid swap chain probes immediately, then steady-state active combined windowed never probes.
        Check(probe.ShouldProbe(100, 1, 2560, 1600, false, true, true, false, false), "initial probe");
        probe.Record(100, 1, 2560, 1600, false, true, true, false, succeeded: true, hasDisplaySize: true);
        Check(!probe.ShouldProbe(101, 1, 2560, 1600, false, true, true, false, true), "active steady next frame");
        Check(!probe.ShouldProbe(100_000, 1, 2560, 1600, false, true, true, false, true), "active steady long run");

        // Focus loss while windowed does not probe; returning to foreground probes immediately.
        Check(!probe.ShouldProbe(100_100, 1, 2560, 1600, false, false, true, false, true), "windowed focus loss");
        Check(probe.ShouldProbe(100_200, 1, 2560, 1600, false, true, true, false, true), "windowed focus return");
        probe.Record(100_200, 1, 2560, 1600, false, true, true, false, succeeded: true, hasDisplaySize: true);

        // Active output ending probes immediately; idle state throttles to IdlePollMs.
        Check(probe.ShouldProbe(100_300, 1, 2560, 1600, false, true, false, false, true), "active output ended");
        probe.Record(100_300, 1, 2560, 1600, false, true, false, false, succeeded: true, hasDisplaySize: true);
        Check(!probe.ShouldProbe(100_300 + DisplayProbe.IdlePollMs - 1, 1, 2560, 1600, false, true, false, false, true), "idle before interval");
        Check(probe.ShouldProbe(100_300 + DisplayProbe.IdlePollMs, 1, 2560, 1600, false, true, false, false, true), "idle at interval");
        probe.Record(101_300, 1, 2560, 1600, false, true, false, false, succeeded: true, hasDisplaySize: true);

        // Exclusive fullscreen throttles to ExclusivePollMs and probes immediately on focus loss.
        probe.Record(102_000, 1, 2560, 1600, false, true, false, true, succeeded: true, hasDisplaySize: true);
        Check(!probe.ShouldProbe(102_000 + DisplayProbe.ExclusivePollMs - 1, 1, 2560, 1600, false, true, false, true, true), "exclusive before interval");
        Check(probe.ShouldProbe(102_000 + DisplayProbe.ExclusivePollMs, 1, 2560, 1600, false, true, false, true, true), "exclusive at interval");
        Check(probe.ShouldProbe(102_050, 1, 2560, 1600, false, false, false, true, true), "exclusive focus loss");
        probe.Record(102_050, 1, 2560, 1600, false, false, false, true, succeeded: true, hasDisplaySize: true);

        // Swap-chain pointer change triggers immediate probe.
        probe.Record(103_000, 1, 2560, 1600, false, true, true, false, succeeded: true, hasDisplaySize: true);
        Check(probe.ShouldProbe(103_016, 2, 2560, 1600, false, true, true, false, true), "swap-chain changed");
        probe.Record(103_016, 2, 2560, 1600, false, true, true, false, succeeded: true, hasDisplaySize: true);

        // Device size change triggers immediate probe.
        Check(probe.ShouldProbe(103_032, 2, 1920, 1080, false, true, true, false, true), "device size changed");
        probe.Record(103_032, 2, 1920, 1080, false, true, true, false, succeeded: true, hasDisplaySize: true);

        // Resize completion edge (resizing: true -> false) triggers immediate probe, start edge does not.
        Check(!probe.ShouldProbe(103_048, 2, 1920, 1080, true, true, true, false, true), "resize started");
        Check(probe.ShouldProbe(103_064, 2, 1920, 1080, false, true, true, false, true), "resize finished");
        probe.Record(103_064, 2, 1920, 1080, false, true, true, false, succeeded: true, hasDisplaySize: true);

        // Exiting fullscreen trial triggers immediate probe.
        probe.MarkTrial();
        Check(probe.ShouldProbe(103_080, 2, 1920, 1080, false, true, true, true, true), "trial ended");
        probe.Record(103_080, 2, 1920, 1080, false, true, true, false, succeeded: true, hasDisplaySize: true);
        Check(!probe.ShouldProbe(103_096, 2, 1920, 1080, false, true, true, false, true), "post-trial steady");

        // Transient failure backs off for RetryPollMs on same swap chain, but new swap chain bypasses backoff.
        probe.Record(104_000, 2, 1920, 1080, false, true, true, false, succeeded: false, hasDisplaySize: true);
        Check(!probe.ShouldProbe(104_000 + DisplayProbe.RetryPollMs - 1, 2, 1920, 1080, false, true, true, false, true), "failure backoff active");
        Check(probe.ShouldProbe(104_000 + DisplayProbe.RetryPollMs - 1, 3, 1920, 1080, false, true, true, false, true), "new swap chain bypasses backoff");
        Check(probe.ShouldProbe(104_000 + DisplayProbe.RetryPollMs, 2, 1920, 1080, false, true, true, false, true), "failure retry after backoff");
        probe.Record(104_250, 2, 1920, 1080, false, true, true, false, succeeded: true, hasDisplaySize: true);

        // Missing display size after success retries after RetryPollMs.
        probe.Record(105_000, 2, 1920, 1080, false, true, true, false, succeeded: true, hasDisplaySize: false);
        Check(!probe.ShouldProbe(105_000 + DisplayProbe.RetryPollMs - 1, 2, 1920, 1080, false, true, true, false, false), "missing size before retry");
        Check(probe.ShouldProbe(105_000 + DisplayProbe.RetryPollMs, 2, 1920, 1080, false, true, true, false, false), "missing size retry");

        // Fresh probe failing before first success must still back off on same swap chain and retry afterward.
        var fresh = new DisplayProbe();
        Check(fresh.ShouldProbe(0, 10, 1920, 1080, false, true, true, false, false), "fresh initial probe");
        fresh.Record(0, 10, 1920, 1080, false, true, true, false, succeeded: false, hasDisplaySize: false);
        Check(!fresh.ShouldProbe(DisplayProbe.RetryPollMs - 1, 10, 1920, 1080, false, true, true, false, false), "fresh failure backoff");
        Check(fresh.ShouldProbe(DisplayProbe.RetryPollMs, 10, 1920, 1080, false, true, true, false, false), "fresh failure retry");

        // Borderless -> exclusive at the same size only shows in ScreenMode. The chain follows later.
        var modes = new DisplayProbe();
        modes.ObserveMode(0, 2);
        modes.Record(0, 1, 2560, 1440, false, true, true, false, succeeded: true, hasDisplaySize: true);
        bool Due(long at) => modes.ShouldProbe(at, 1, 2560, 1440, false, true, true, false, true);
        modes.ObserveMode(60_000, 2);
        Check(!Due(60_000), "unchanged screen mode");
        modes.ObserveMode(60_016, 1);
        Check(Due(60_016), "screen mode changed");
        modes.Record(60_016, 1, 2560, 1440, false, true, true, false, succeeded: true, hasDisplaySize: true);
        Check(!Due(60_016 + DisplayProbe.RetryPollMs - 1) && Due(60_016 + DisplayProbe.RetryPollMs), "screen mode settling");
        modes.Record(70_000, 1, 2560, 1440, false, true, true, false, succeeded: true, hasDisplaySize: true);
        Check(!Due(70_000 + DisplayProbe.ExclusivePollMs - 1) && Due(70_000 + DisplayProbe.ExclusivePollMs), "fullscreen requested but still windowed");
        modes.ObserveMode(80_000, 2);
        Check(Due(80_000), "screen mode restored");
        modes.Record(80_000 + DisplayProbe.ModeSettleMs, 1, 2560, 1440, false, true, true, false, succeeded: true, hasDisplaySize: true);
        Check(!Due(200_000), "borderless steady after settling");

        // Win32 layout and refresh-rate helper checks.
        Check(DisplayProbe.MonitorInfoSize == 104, $"MonitorInfoEx size {DisplayProbe.MonitorInfoSize} != 104");
        Check(DisplayProbe.WindowHz(0) == 0, "WindowHz(0) != 0");
        int desktopHz = 0;
        if (OperatingSystem.IsWindows())
        {
            desktopHz = DisplayProbe.WindowHz(GetDesktopWindow());
            Check(desktopHz == 0 || desktopHz >= 24, $"unexpected desktop Hz: {desktopHz}");
        }
        Console.WriteLine($"PASS display probe gating and Win32 WindowHz (MonitorInfoEx=104, desktopHz={desktopHz})");
    }
}
