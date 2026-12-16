using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    [DllImport("kernel32.dll", EntryPoint="GetModuleHandleW", CharSet=CharSet.Unicode, ExactSpelling=true)]
    private static extern nint NrModule(string name);

    private readonly string nrProfile = ReadNrProfile();
    private bool nrRouted;
    private long nrCheck;
    private nint nrProvider, nrRuntime;
    private bool nrResumed;

    // ReShade owns these modules. Keep only identities across assembly changes,
    // never call an address from the previous assembly or decrement its DLL refs.
    private object? SaveNrRoute() => nrRouted ? (nrProfile,nrProvider,nrRuntime) : null;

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
        if (nrProfile.Length == 0) return false;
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
            if (changed && (nrRouted||loaded))
            {
                nrResumed=false;
                if(loaded!=nrRouted)fg?.RetryXe();
                nrRouted = loaded;
                dlss?.RequestHistoryReset("NR route");
                Write(loaded ? "NR · 保留游戏 DLSS 输入，暂停 XeSS 替换" : "NR · 已恢复超分选择");
            }
        }
        return nrRouted;
    }

    private void DrawNeuralRendering()
    {
        if (!ImGui.CollapsingHeader("DLSS 5 神经渲染（实验）")) return;
        if (nrProfile.Length == 0)
        {
            nint installed=NrModule("renodx-dlss5.addon64");
            if(installed!=0){
                nrProvider=installed;
                ImGui.TextWrapped("已加载 RenoDX，当前未接管游戏 DLSS 通道。");
                DrawNrControls();
                return;
            }
            ImGui.TextWrapped("未安装实验配置。退出游戏后使用 scripts/nr.py 选择原版或 RTX 20/30/40 系 FP16 兼容版。");
            return;
        }
        ImGui.TextUnformatted(nrProfile switch { "fp16"=>"FP16 · 第三方未签名兼容版", "native"=>"原版 · RTX 50 系", _=>"自动识别 · 本地 RenoDX 配置" });
        if (!nrRouted)
        {
            ImGui.TextWrapped("未检测到 RenoDX。请检查 ReShade 完整插件支持和禁用列表。");
            return;
        }
        ImGui.TextWrapped("保留游戏 DLSS 通道。XeSS 选择在移除实验配置后恢复。");
        ImGui.TextUnformatted(nrInput?"已收到游戏 DLSS 输入":"等待游戏 DLSS 输入");
        if(nrResumed)ImGui.TextUnformatted("热重载 · 已接续原运行库");
        ImGui.TextWrapped(nrRuntime == 0
            ? "尚未检测到 NR 运行库。请在游戏中启用 DLSS 并检查 ReShade 日志。"
            : "NR 运行库已加载。推理状态请以 RenoDX 为准。");
        DrawNrControls();
        if (ImGui.SmallButton("重置 DLSS 历史")) dlss?.RequestHistoryReset("manual NR reset");
    }
}
