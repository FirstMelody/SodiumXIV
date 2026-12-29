using Dalamud.Game.Gui.Dtr;
using Dalamud.IoC;
using Dalamud.Plugin.Services;

namespace FramePerfect;

internal sealed unsafe partial class FrameGeneration
{
    // Both output paths already count submissions. Keep their numeric result
    // so DTR never needs to parse a HUD label or assume a requested multiplier.
    private sealed record OutputSample(long Time,int Fps);
    private volatile OutputSample? outputSample;

    private void RecordOutput(long now,long submissions,long ms){
        outputSample=ms is >=1000 and <=2000&&submissions>0
            ?new(now,(int)Math.Round(submissions*1000.0/ms)):null;
    }

    internal int? ActualFps(long now,int? original){
        if(Paused)return original;
        if(Combined||Flip){
            if(!showing)return original;
        }else if(!Enabled||!InWorld||Rate.Length==0)return original;
        var sample=outputSample;
        return sample!=null&&now-sample.Time is >=0 and <1600?sample.Fps:null;
    }
}

public sealed partial class Plugin
{
    [PluginService] internal static IDtrBar DtrBar {get;private set;}=null!;
    private IDtrBarEntry? dtrEntry;
    private long nextDtr;
    private string? dtrText;

    private void SetDtr(bool show){
        quality.ShowDtr=show;
        quality.Save();
        nextDtr=0;
    }

    internal static string DtrText(int? original,int? actual,int? gpu)=>
        $"原始 {original?.ToString()??"--"} · 实际 {actual?.ToString()??"--"} · GPU {(gpu.HasValue?gpu+"%":"--")}";

    // Run on Framework.Update. Use the same history sample as /sodium report,
    // independently of whether any ImGui window or HUD is being drawn.
    private void UpdateDtr(long now){
        if(now<nextDtr||shuttingDown!=0)return;
        nextDtr=now+500;
        try{
            if(!quality.ShowDtr||fg is not {} gen||!ClientState.IsLoggedIn){
                if(dtrEntry is {Shown:true})dtrEntry.Shown=false;
                dtrText=null;
                return;
            }
            var entry=dtrEntry??=DtrBar.Get("SodiumXIV");
            // 15.0.5 redeclares UserHidden on IDtrBarEntry. Use the getter shared with 15.0.4.
            if(((IReadOnlyDtrBarEntry)entry).UserHidden)return;
            Sample sample;
            lock(timeline)sample=timeline[(cursor+timeline.Length-1)%timeline.Length];
            int? original=sample.Count>=2&&sample.Mean>0&&now-sample.Time is >=0 and <1600
                ?(int)Math.Round(1000.0/sample.Mean):null;
            int? gpu=gen.AdapterReady?gpuLoad.Read(gen.AdapterLuid)?.Percent:null;
            var text=DtrText(original,gen.ActualFps(now,original),gpu);
            if(text!=dtrText){entry.Text=text;dtrText=text;}
            if(!entry.Shown)entry.Shown=true;
        }catch(Exception ex){
            nextDtr=now+30000;
            Write("服务器信息栏更新失败 · "+ex.Message);
        }
    }
}
