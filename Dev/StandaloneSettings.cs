using Dalamud.Bindings.ImGui;

namespace FramePerfect;

public sealed partial class Plugin
{
    private StandaloneBridge? standalone;
    private long nextStandaloneCheck,nextNrRead;
    private SodiumNR.Status snapshot;
    private SodiumNR.Config? pendingNr;
    private float workScale;
    private bool editingScale;

    private void CheckStandalone()
    {
        if(NrModule("renodx-dlss5.addon64")!=0)
        {
            if(standalone!=null)
            {
                standalone.Dispose();
                standalone=null;
                nrProvider=0;
                nrCheck=0;
                nrRouted=false;
                dlss?.RequestHistoryReset("RenoDX loaded");
            }
            return;
        }
        if(standalone!=null || dlss?.HooksOk!=true || fg is not {Rtx:true} ||
            NrModule("nvngx_dlss.dll")==0)return;
        var directory=Path.Combine(qualityDir,"SodiumNR");
        if(!File.Exists(Path.Combine(directory,"standalone.enabled")) ||
            !File.Exists(Path.Combine(directory,"SodiumNR.dll")))return;
        try
        {
            if(NrModule("nvngx_dlssnr.dll")!=0)throw new InvalidOperationException("已有 NR 推理库驻留，跳过独立版");
            if(NrModule("SodiumNR.dll")!=0)throw new InvalidOperationException("旧实例尚未释放");
            standalone=new StandaloneBridge(directory,Write);
            snapshot=default;
            pendingNr=null;
            editingScale=false;
            nrSettings.Clear();
            fg.RetryXe();
            dlss.RequestHistoryReset("SodiumNR route");
            Write("SodiumNR · 已接入游戏 DLSS，等待 DX11 输入");
        }
        catch(Exception e)
        {
            Write("SodiumNR · "+e.Message);
            nextStandaloneCheck=Environment.TickCount64+10000;
        }
    }

    private void DrawStandalone(FrameGeneration gen,StandaloneBridge bridge)
    {
        Section("DLSS NR  ·  SodiumNR 独立版");
        var now=Environment.TickCount64;
        if(now>=nextNrRead && bridge.Control(null,out var status))
        {
            snapshot=status;
            nextNrRead=now+250;
        }
        if(bridge.Failure.Length!=0)ImGui.TextColored(Warn,bridge.Failure);
        else if(snapshot.Running==0)ImGui.TextColored(Subtle,"等待游戏 DLSS 输入");
        else
        {
            var c=pendingNr??snapshot.Desired;
            bool enabled=c.Enabled!=0;
            bool changed=Switch("启用神经渲染",ref enabled);
            int order=(int)c.Before;
            Choice("处理顺序",["先超分，再 NR","先 NR，再超分"],ref order);
            int follow=(int)c.Follow;
            Choice("推理尺寸",["固定比例","跟随游戏输入"],ref follow);
            changed|=order!=c.Before || follow!=c.Follow;
            c.Enabled=enabled?1u:0u;
            c.Before=(uint)order;
            c.Follow=(uint)follow;
            if(follow==0)
            {
                if(!editingScale)workScale=c.Scale*100;
                Row("推理比例");
                ImGui.SetNextItemWidth(-1);
                if(ImGui.SliderFloat("##nrScale",ref workScale,50,100,"%.1f%%",ImGuiSliderFlags.AlwaysClamp))
                    editingScale=true;
                if(ImGui.IsItemDeactivatedAfterEdit())
                {
                    editingScale=false;
                    c.Scale=Math.Clamp(workScale/100,.5f,1f);
                    changed=true;
                }
            }
            else editingScale=false;
            if(changed)pendingNr=c;
            if(pendingNr.HasValue && bridge.Control(pendingNr,out var updated))
            {
                snapshot=updated;
                pendingNr=null;
                dlss?.RequestHistoryReset("SodiumNR settings");
            }
            if(pendingNr.HasValue || snapshot.Requested!=snapshot.Committed)
                ImGui.TextColored(Subtle,"等待下一帧应用");
            else if(snapshot.Applied.Enabled==0)ImGui.TextColored(Subtle,"神经渲染已关闭");
            else
            {
                ImGui.TextUnformatted($"累计交付 {snapshot.Delivered} 帧  ·  跳过 {snapshot.Skipped} 帧");
                if(snapshot.WorkW!=0)
                    ImGui.TextUnformatted($"最近推理 {snapshot.WorkW} × {snapshot.WorkH}  ·  目标 {snapshot.TargetW} × {snapshot.TargetH}");
                if(snapshot.Sample!=0 && snapshot.TotalUs!=0)
                    ImGui.TextColored(Subtle,$"最近 GPU 采样  ·  模型 {snapshot.ModelUs/1000f:F2} ms  ·  总计 {snapshot.TotalUs/1000f:F2} ms");
            }
        }
        Section("DLSS 超分辨率");
        DrawDlssOptions(gen,true);
    }
}
