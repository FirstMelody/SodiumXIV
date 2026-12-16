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
    internal struct Api
    {
        public uint Size, Version;
        public delegate* unmanaged[Cdecl]<Status*, uint, int> Read;
        public delegate* unmanaged[Cdecl]<Config*, uint, int> Submit;
    }

    // The host owns the DLL reference and holds its lifetime lock.
    internal static Api* Bind(nint export)
    {
        var api=((delegate* unmanaged[Cdecl]<uint,Api*>)export)(1);
        if(api==null || api->Size<sizeof(Api) || api->Version!=1 ||
           api->Read==null || api->Submit==null)throw new InvalidOperationException("SodiumNR 控制接口版本不匹配");
        return api;
    }

    internal static bool TryAccess(Api* api,Config? request,out Status status)
    {
        status=default;
        if(request is Config config && api->Submit(&config,(uint)sizeof(Config))==0)return false;
        Status snapshot=default;
        if(api->Read(&snapshot,(uint)sizeof(Status))==0 || snapshot.Version!=1 ||
           snapshot.Size!=sizeof(Status) || snapshot.Running==0)return false;
        status=snapshot;
        return true;
    }
}
