using System;
using System.IO;
using System.Runtime.InteropServices;
namespace FramePerfect;

// Serialize calls at the owner's render thread. Stop after removing event
// subscriptions and draining callers. Never unload on a failed stop.
internal sealed unsafe class SodiumNRHost
{
    private nint module;
    private readonly delegate* unmanaged<nint,nint,int> presentGame;
    private readonly delegate* unmanaged<int> frame,beginEvaluation,modelState,trimDisabled;
    private readonly delegate* unmanaged<uint,void> setBudgetWidth;
    private readonly SodiumNR.Api* control;
    private readonly delegate* unmanaged<nint,nint,nint,nint,nint,uint> evaluate;
    private readonly object gate = new();
    private bool started;
    private int forwarding;
    [StructLayout(LayoutKind.Sequential)]
    internal struct Guides
    {
        public nint Motion, Depth;
        public uint Width, Height, Flags;
        public float ScaleX, ScaleY;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct Surface
    {
        public uint Size, Encoding, Reset, Multiplier;
        public nint Color;
        public Guides Game, Fg;
    }
    private nint Export(string name) => NativeLibrary.GetExport(module,"SodiumNR_"+name);
    internal SodiumNRHost(string dll)
    {
        if (!Path.IsPathFullyQualified(dll)) throw new ArgumentException(nameof(dll));
        module=NativeLibrary.Load(dll);
        try {
            frame=(delegate* unmanaged<int>)Export("Frame");
            if(NativeLibrary.TryGetExport(module,"SodiumNR_TrimDisabled",out var trim))
                trimDisabled=(delegate* unmanaged<int>)trim;
            if(NativeLibrary.TryGetExport(module,"SodiumNR_SetBudgetWidth",out var limit))
                setBudgetWidth=(delegate* unmanaged<uint,void>)limit;
            beginEvaluation=NativeLibrary.TryGetExport(module,"SodiumNR_BeginEvaluation",out var check)
                ?(delegate* unmanaged<int>)check:frame;
            if(NativeLibrary.TryGetExport(module,"SodiumNR_ModelState",out var read))
                modelState=(delegate* unmanaged<int>)read;
            if(NativeLibrary.TryGetExport(module,"SodiumNR_PresentGame",out var present))
                presentGame=(delegate* unmanaged<nint,nint,int>)present;
            control=SodiumNR.Bind(Export("GetApi"));
            evaluate=(delegate* unmanaged<nint,nint,nint,nint,nint,uint>)Export("Evaluate");
            foreach (var name in new[]{"Start","Stop","Probe","Created","Releasing",
                                      "BackgroundDelay","Present","Offline"}) Export(name);
        } catch { NativeLibrary.Free(module); module=0; throw; }
    }
    internal bool Start(nint context,string directory,string? import=null)
    {
        lock(gate) {
            if (module==0 || started || !Path.IsPathFullyQualified(directory)) return false;
            fixed(char* root=directory, ini=import)
                return started=((delegate* unmanaged<nint,char*,char*,int>)Export("Start"))(context,root,ini)!=0;
        }
    }
    // Called under StandaloneBridge's lifetime lease. Atomic setter only:
    // no contention with inference, and a clear request must never be dropped.
    internal bool SetBudgetWidth(uint width){
        if(!started||setBudgetWidth==null)return false;
        setBudgetWidth(width);
        return true;
    }
    internal string MemoryReport()
    {
        if(!Monitor.TryEnter(gate))return "忙";
        try{
            if(!started||!NativeLibrary.TryGetExport(module,"SodiumNR_MemoryV1",out var query))return "无计数接口";
            ulong* v=stackalloc ulong[8];
            if(((delegate* unmanaged<ulong*,uint,int>)query)(v,8)==0)return "忙";
            return $"工作集 {v[0]} ({v[1]>>20} MiB) · 待释放 {v[2]} ({v[3]>>20} MiB) · 推理实例 {v[4]} 待释放 {v[5]} · 共享表面组 {v[6]} 待释放 {v[7]}";
        }finally{Monitor.Exit(gate);}
    }
    internal int TrimDisabled()
    {
        if(trimDisabled==null)return -1;
        if(!Monitor.TryEnter(gate))return 0;
        try{return started && forwarding==0 ? trimDisabled() : 0;}
        finally{Monitor.Exit(gate);}
    }
    internal bool TryStop()
    {
        lock(gate) {
            if(module==0) return true;
            if(forwarding!=0 || (started && ((delegate* unmanaged<int>)Export("Stop"))()==0)) return false;
            started=false;
            NativeLibrary.Free(module);
            module=0;
            return true;
        }
    }
    internal bool Control(SodiumNR.Config? request,out SodiumNR.Status status)
    {
        status=default;
        if(!System.Threading.Monitor.TryEnter(gate))return false;
        try {
            return started && SodiumNR.TryAccess(control,request,out status);
        } finally {System.Threading.Monitor.Exit(gate);}
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct Row
    {
        internal fixed byte Key[48];
        internal float Value,Stock,Low,High;
        internal uint Kind;
    }

    internal int ModelState()
    {
        if(!Monitor.TryEnter(gate))return -2;
        try {
            return started && modelState!=null ? modelState() : -2;
        } finally {Monitor.Exit(gate);}
    }

    internal bool Settings(List<NrSetting> items,bool write)
    {
        if(!Monitor.TryEnter(gate))return false;
        try
        {
            if(!started || !NativeLibrary.TryGetExport(module,"SodiumNR_SettingsV1",out var ptr))return false;
            var api=(delegate* unmanaged<Row*,uint,uint,int>)ptr;
            int count=api(null,0,0);
            if(count is <1 or >192 || (write && items.Count!=count))return false;
            Row* rows=stackalloc Row[count];
            if(api(rows,(uint)count,0)!=count)return false;
            for(int i=0;i<count;i++)
            {
                var row=rows+i;
                string key=Marshal.PtrToStringAnsi((nint)row->Key)!;
                if(write)
                {
                    if(items[i].Key!=key || !items[i].Valid)return false;
                    row->Value=items[i].Edit;
                }
                else items.Add(new NrSetting(key,row->Value,row->Low,row->High,row->Kind,true){Stock=row->Stock});
            }
            if(!write)return true;
            if(api(rows,(uint)count,1)!=count)return false;
            foreach(var item in items)item.Saved=item.Edit;
            return true;
        }
        finally {Monitor.Exit(gate);}
    }

    internal bool Probe() { lock(gate) return started && ((delegate* unmanaged<int>)Export("Probe"))()!=0; }
    internal bool BeginEvaluation() { lock(gate) return started && forwarding==0 && beginEvaluation()!=0; }
    internal bool Frame() { lock(gate) return started && forwarding==0 && frame()!=0; }
    internal bool Created(nint handle,uint feature,nint parameters)
    {
        lock(gate) return started && forwarding==0 &&
            ((delegate* unmanaged<nint,uint,nint,int>)Export("Created"))(handle,feature,parameters)!=0;
    }
    internal bool Releasing(nint handle)
    {
        lock(gate) return started && forwarding==0 && ((delegate* unmanaged<nint,int>)Export("Releasing"))(handle)!=0;
    }
    internal uint Evaluate(nint ctx,nint handle,nint parameters,delegate* unmanaged<nint,uint> original,nint data)
    {
        lock(gate) {
            if(!started || forwarding!=0) return original(data);
            forwarding++;
            try {return evaluate(ctx,handle,parameters,(nint)original,data);}
            finally {forwarding--;}
        }
    }
    internal uint BackgroundDelay(bool studio,bool fg)
    {
        lock(gate) return started && forwarding==0 ?
            ((delegate* unmanaged<uint,uint,uint>)Export("BackgroundDelay"))(studio?1u:0u,fg?1u:0u):0;
    }
    internal void PresentGame(nint swap)
    {
        if(presentGame==null || !Monitor.TryEnter(gate))return;
        try { if(started && forwarding==0)presentGame(swap,0); }
        finally {Monitor.Exit(gate);}
    }
    internal bool Present(Surface frame)
    {
        if(!System.Threading.Monitor.TryEnter(gate)) return false;
        try {
            frame.Size=(uint)sizeof(Surface);
            return started && forwarding==0 && ((delegate* unmanaged<Surface*,int>)Export("Present"))(&frame)!=0;
        } finally {System.Threading.Monitor.Exit(gate);}
    }
    internal uint Offline(Surface frame,nint source,delegate* unmanaged<nint,int> cancel,nint data)
    {
        lock(gate) {
            if(!started || forwarding!=0) return 0;
            frame.Size=(uint)sizeof(Surface);
            forwarding++;
            try {return ((delegate* unmanaged<Surface*,nint,nint,nint,uint>)Export("Offline"))(&frame,source,(nint)cancel,data);}
            finally {forwarding--;}
        }
    }
}
