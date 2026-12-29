using System.Runtime.InteropServices;

namespace FramePerfect;

public sealed partial class Plugin
{
    [DllImport("kernel32.dll", EntryPoint="GetModuleHandleW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    internal static extern nint NrModule(string name);

    private readonly string nrProfile = ReadNrProfile();
    private bool nrRouted;
    private long nrCheck;
    private nint nrProvider, nrRuntime;
    private bool nrResumed;

    // ReShade owns these modules. Keep only identities across assembly changes,
    // never call an address from the previous assembly or decrement its DLL refs.
    private object? SaveNrRoute() => nrRouted && standalone==null ? (nrProfile,nrProvider,nrRuntime) : null;

    private void ResumeNrRoute(object? saved)
    {
        if(saved is not ValueTuple<string,nint,nint> state ||
           !NrIdentity.Matches(state,nrProfile,NrModule("renodx-dlss5.addon64"),NrModule("nvngx_dlssnr.dll")))return;
        nrProvider=state.Item2;
        nrRuntime=state.Item3;
        nrResumed=nrRouted=true;
        Write("NR · 接续同一运行库，保留 DLSS 历史");
    }

    private static string ReadNrProfile()=>Environment.ProcessPath is { } exe
        ? NrIdentity.Detect(Path.GetDirectoryName(exe)!) : "";

    private int nrLastState=-1;
    private long nrBaseline;
    private bool nrInput;

    private bool NrOwnsDlss()
    {
        if(Environment.TickCount64>=nextStandaloneCheck)
        {
            nextStandaloneCheck=Environment.TickCount64+1000;
            CheckStandalone();
        }
        if(standalone!=null){
            UpdateStandalone(standalone);
            return nrRouted;
        }
        var now = Environment.TickCount64;
        if (now >= nrCheck)
        {
            nrCheck = now + 1000;
            nint provider=NrModule("renodx-dlss5.addon64");
            nint runtime=NrModule("nvngx_dlssnr.dll");
            bool loaded=provider!=0;
            long frames=dlss?.SuccessfulFrames??0;
            if(!loaded || provider!=nrProvider || frames<nrBaseline){
                nrBaseline=frames;
                nrInput=false;
            }
            if(loaded && frames>nrBaseline && fg is {UseXe:false,DlssPending:false,AdapterReady:true})
                nrInput=true;
            int state=(loaded?1:0)|(runtime!=0?2:0)|(nrInput?4:0);
            if(state!=nrLastState){
                nrLastState=state;
                Write($"NR · {nrProfile} · RenoDX 已加载={loaded} · 推理库已加载={runtime!=0} · 已收到 DLSS 输入={nrInput}");
            }
            bool changed=provider!=nrProvider || (nrRuntime!=0 && runtime!=nrRuntime);
            nrProvider=provider;
            nrRuntime=runtime;
            if(changed)nrResumed=false;
            if(loaded){
                if(nrReadProvider!=provider)RefreshNr();
                else try{nrMasterState=fg!.NrMaster(provider,-1,0);}catch{nrMasterState=-1;}
            }
            RouteNr(loaded && (nrMasterState==1 || (nrMasterState<0 && nrRouted)));
        }
        return nrRouted;
    }
}
