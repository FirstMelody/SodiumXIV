// SodiumXIV integration for Lightwarden. AGPL-3.0-or-later.
using Dalamud.Bindings.ImGui;
using Newtonsoft.Json.Linq;

namespace Lightwarden;

public sealed partial class Plugin
{
    private const int ClipboardLimit=4*1024*1024;
    private JObject BudgetSnapshot()=>new(){["mode"]=sodiumBudget.Mode,["target"]=sodiumBudget.Target};

    private static Options ReadBudget(JObject data){
        if(data["mode"]?.Type!=JTokenType.Integer || data["target"]?.Type!=JTokenType.Integer ||
           data.Value<int>("mode") is <0 or >LightBudget.Adaptive ||
           data.Value<int>("target") is <30 or >90)
            throw new InvalidDataException();
        return new(data.Value<int>("mode"),data.Value<int>("target"));
    }

    private static void PortableLook(Preset p){
        // No hotkeys, paths, capture settings, monitor calibration or upscaler ownership.
        foreach(var item in p.Machine.Properties().ToArray())
            if(PresetFields.Of(item.Name)!=PresetFields.Kind.Perf)item.Remove();
        p.Reshade?.Remove("machine");
        p.Pictures.Clear();
    }

    private static void DrawClipboardBudget(Preset p){
        if(!p.FromClipboard || p.SodiumPerformance==null)return;
        var b=ReadBudget(p.SodiumPerformance);
        ImGui.TextUnformatted("性能模式 · "+PerformanceModes[b.Mode]+
            (b.Mode==LightBudget.Adaptive?$" · {b.Target} FPS":""));
    }

    private static Preset ReadClipboardPreset(string text){
        if(text.Length>ClipboardLimit)throw new InvalidDataException();
        var p=PresetCore.FromText(text);
        if(p.Format!=Preset.FormatNow || p.PictureOnly)throw new InvalidDataException();
        if(p.SodiumPerformance!=null)ReadBudget(p.SodiumPerformance);
        PortableLook(p);
        p.FromClipboard=true;
        p.Name="剪贴板";
        p.Description="";
        p.WrittenBy="";
        return p;
    }

    private string ExportLook(out Preset p){
        lock(settingsLock){
            var lifted=Quality.Lift(config,config.QualityPicked,config.QualityLook);
            try {p=PresetCore.Capture(config,Defaults,"剪贴板","",true,true,PresetWrittenBy);}
            finally {Quality.Unlift(config,lifted);}
        }
        p.Reshade=PresetFxCapture(true);
        p.SodiumPerformance=BudgetSnapshot();
        PortableLook(p);
        var text=PresetCore.ToText(p);
        if(text.Length>ClipboardLimit)throw new InvalidDataException();
        return text;
    }

    // The host's preset tab and slash command run outside DrawPresetBar.
    // Keep the FX connection alive until queued loads and recompiles finish.
    private long initialFxReadUntil=Environment.TickCount64+5000;
    public void TickGraphicsPreset(bool watch){
        if(!loaded||(!watch&&presetFxPending==null&&presetFxAgain==null&&Environment.TickCount64>=initialFxReadUntil))return;
        if(AddonMinorNow<FxControls.AddonMinor)return;
        fx.Watch();
        fx.SetSaveMode(FxDefaults.AutoSave);
        fx.Tick();
        // Looking up defaults starts an asynchronous shader scan on first use.
        if((watch||initialFxReadUntil!=0)&&PresetFxReady)initialFxReadUntil=0;
        PresetFxTick();
    }

    public string CaptureGraphicsPreset(){
        if(SweepRunning||presetPlan!=null||presetFxPending!=null||presetFxAgain!=null)
            throw new InvalidOperationException("请先完成 Lightwarden 当前操作");
        TickGraphicsPreset(true);
        var text=ExportLook(out var p);
        if(p.Reshade==null)throw new InvalidOperationException("正在连接 Lightwarden 后期，请稍后重试");
        return text;
    }

    public void LoadGraphicsPreset(string text,bool apply){
        if(SweepRunning||presetPlan!=null)throw new InvalidOperationException("请先完成 Lightwarden 当前操作");
        var p=ReadClipboardPreset(text);
        p.Name="SodiumXIV";
        if(!apply){
            lock(settingsLock)PresetCore.Plan(p,config,Defaults);
            return;
        }
        PresetBeginLoad(p);
        presetPlanOpen=false;
        if(presetPlan==null)throw new InvalidDataException("Lightwarden 预设无效");
        presetPlan.ZonesTick=presetPlan.HasZones;
        PresetCommit();
        if(presetMsgBad)throw new InvalidOperationException("Lightwarden 预设应用失败");
    }

    private void DrawClipboard(){
        if(ImGui.GetItemRectMax().X+ImGui.GetFontSize()*12<ImGui.GetWindowPos().X+ImGui.GetWindowWidth())
            ImGui.SameLine();
        ImGui.BeginDisabled(SweepRunning);
        try{
            if(ImGui.Button("导出配置##lw")){
                try{
                    var text=ExportLook(out var p);
                    ImGui.SetClipboardText(text);
                    PresetSay(p.Reshade==null?"已复制 · 后期未连接":
                        presetFxNotLoaded.Count>0?"已复制 · 部分特效未加载":"Lightwarden 配置已复制");
                }catch(Exception){PresetSay("导出失败",true);}
            }
            ImGui.SameLine();
            if(ImGui.Button("导入配置##lw")){
                try{
                    var p=ReadClipboardPreset(ImGui.GetClipboardText()??"");
                    if(p.Reshade!=null&&!PresetFxReady){PresetSay("请等待后期连接",true);return;}
                    PresetSay("");
                    PresetBeginLoad(p);
                }catch(Exception){PresetSay("Lightwarden 配置无效",true);}
            }
        }finally{ImGui.EndDisabled();}
    }

    // Both imports and graphics profiles use the built-in commit / undo path.
    private void CommitClipboard(Preset p){
        if(presetPlanKind=="undo"){
            if(presetPlanUndo?["sodiumPerformance"] is JObject previous){
                var old=ReadBudget(previous);
                SetPerformance(old.Mode,old.Target);
            }
        }else if(p.FromClipboard){
            if(p.SodiumPerformance is {} data){
                var next=ReadBudget(data);
                SetPerformance(next.Mode,next.Target);
            }
            // Save must ask for a name, even if a local preset is named "剪贴板".
            config.PresetLoaded=config.PresetLoadedHash="";
            if(!presetMsgBad)PresetSay("Lightwarden 配置已导入");
        }
    }
}
