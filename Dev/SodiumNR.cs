using System;
using System.Runtime.InteropServices;
namespace FramePerfect;

internal static unsafe class SodiumNR
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Config
    {
        public uint Enabled, Before, Follow;
        public float Scale;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Status
    {
        public uint Size, Version, Capabilities, Running;
        public Config Desired, Applied;
        public ulong Requested, Committed, Delivered, Skipped, Sample;
        public uint WorkW, WorkH, TargetW, TargetH, ModelUs, TotalUs;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Api
    {
        public uint Size, Version;
        public delegate* unmanaged[Cdecl]<Status*, uint, int> Read;
        public delegate* unmanaged[Cdecl]<Config*, uint, int> Submit;
    }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern bool GetModuleHandleExW(uint flags, string name, out nint module);

    // Pass the provider selected by the host. Never load another copy from disk.
    internal static bool TryAccess(nint expected, Config? request, out Status status, string name="renodx-dlss5.addon64")
    {
        status=default;
        if (expected==0 || !GetModuleHandleExW(0,name,out var module)) return false;
        try {
            if (module!=expected || !NativeLibrary.TryGetExport(module,"SodiumNR_GetApi",out var query)) return false;
            var api=((delegate* unmanaged[Cdecl]<uint,Api*>)query)(1);
            if (api==null || api->Size<sizeof(Api) || api->Version!=1 ||
                api->Read==null || api->Submit==null) return false;
            if (request is Config config && api->Submit(&config,(uint)sizeof(Config))==0) return false;
            Status snapshot=default;
            if (api->Read(&snapshot,(uint)sizeof(Status))==0 || snapshot.Version!=1 ||
                snapshot.Size!=sizeof(Status) || snapshot.Running==0) return false;
            status=snapshot;
            return true;
        } finally { NativeLibrary.Free(module); }
    }
}
