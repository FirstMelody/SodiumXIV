namespace FramePerfect;

public sealed partial class Plugin
{
    private bool includeNr,includeLight;

    private void SelectEffects(GraphicsPreset p){
        includeNr=p.Nr!=null;
        includeLight=p.Light!=null;
    }

    private string EffectBlock(bool nr,bool light){
        if(nr){
            if(standalone==null&&(nrProvider==0||nrReadProvider!=nrProvider||nrMasterState is not (0 or 1)))
                return "请先连接可控制的 NR 运行库。";
            if(standalone!=null&&(snapshot.Running==0||standalone.Failure.Length!=0))
                return "等待 SodiumNR 启动。";
            if(requestedSwitch!=null||pendingNr!=null||nrRouteDraft!=null||editingScale||nrSettings.Exists(x=>x.Dirty))
                return "请先应用或撤销 NR 修改，等待切换完成。";
        }
        if(light){
            if(LightBlocked is {Length:>0} blocked)return blocked;
            if(lightLook==null||lwLoaded||!LightInstalled||LwBlock!=""||lwRunning)
                return "请先连接内置 Lightwarden。";
            if(LightEnabled&&(FullPanelAvailable?capturePanel==null:lightLink==null))
                return "正在连接 Lightwarden 面板。";
        }
        return "";
    }

    private GraphicsPreset CaptureEffects(GraphicsPreset current,bool nr,bool light){
        var reason=EffectBlock(nr,light);
        if(reason!="")throw new InvalidOperationException(reason);
        return current with{Nr=nr?CaptureNrProfile():null,Light=light?CaptureLightProfile():null};
    }

    // RenoDX also exposes process, hotkey and screenshot controls via its INI.
    private IEnumerable<NrSetting> RenoControls=>nrSettings.Where(x=>x.Kind!=3&&
        x.Key.StartsWith("NR",StringComparison.Ordinal)&&!x.Key.EndsWith("Key",StringComparison.Ordinal)&&
        !x.Key.StartsWith("NRScreen",StringComparison.Ordinal)&&!x.Key.StartsWith("NRShot",StringComparison.Ordinal));

    private NrProfile CaptureNrProfile(){
        if(standalone is {} bridge){
            if(!EnsureNrSettings(bridge))throw new InvalidOperationException("NR 正忙，请重试。");
            return new(snapshot.Desired.Enabled!=0,ExportNr(snapshot.Desired));
        }
        var controls=RenoControls.ToArray();
        if(controls.Length==0)throw new InvalidOperationException("未读取到 RenoDX 画质参数。");
        return new(nrMasterState==1,NrPreset.Export(controls.Select(x=>(x.Key,x.Saved))),true);
    }

    private Dictionary<string,float> ParseNrProfile(NrProfile nr){
        if(nr.RenoDx!=(standalone==null))throw new InvalidOperationException("预设与当前 NR 运行库不匹配。");
        var values=nr.RenoDx
            ?NrPreset.Parse(nr.Settings,RenoControls.Select(x=>(x.Key,x.Low,x.High,x.Kind is not (0 or 4))))
            :ReadNrValues(nr.Settings);
        if(values.Count!=(nr.RenoDx?RenoControls.Count():nrSettings.Count+3))
            throw new InvalidDataException("NR 参数不完整或版本不匹配。");
        return values;
    }

    private string ApplyNrProfile(NrProfile nr){
        var values=ParseNrProfile(nr);
        bool weights=false,restart=false;
        try{
            foreach(var x in nrSettings){
                if(!values.TryGetValue(x.Key,out var value)||value==x.Saved)continue;
                x.Edit=value;
                weights|=x.Model;
                restart|=!x.Live;
            }
            if(standalone is {} bridge){
                if(nrSettings.Exists(x=>x.Dirty)&&!bridge.Settings(nrSettings,true))
                    throw new IOException("NR 正忙，请重试。");
                pendingNr=new SodiumNR.Config{
                    Enabled=nr.Enabled?1u:0u,Before=(uint)values["NRHookPoint"],
                    Follow=(uint)values["NRFollowInputRes"],Scale=values["NRResolutionScale"]
                };
                nextNrRead=0;
            }else{
                foreach(var x in nrSettings.Where(x=>x.Dirty))
                    if(!fg!.NrApply(nrReadProvider,nrHost,x))throw new IOException("RenoDX 写入失败，请重新读取。");
                int desired=nr.Enabled?1:0;
                if(nrMasterState!=desired){
                    var key=(int)(nrSettings.Find(x=>x.Key=="NRToggleKey")?.Saved??0);
                    nrMasterState=fg!.NrMaster(nrReadProvider,desired,key);
                    if(nrMasterState!=desired)throw new IOException("RenoDX 开关切换失败。");
                    RouteNr(nr.Enabled);
                }
            }
        }finally{
            foreach(var x in nrSettings)x.Edit=x.Saved;
        }
        return restart?" · 部分 NR 设置需重启游戏":weights?" · NR 权重需重载插件":"";
    }

    private LightProfile CaptureLightProfile(){
        if(!LightEnabled)return new(false,"",mix);
        return new(true,FullPanelAvailable?capturePanel!():lightLook!.Export(),mix);
    }

    private void LoadLightProfile(LightProfile light,bool apply){
        if(light.Enabled){
            if(light.Mix is not (1 or 3))throw new InvalidDataException("光照混合模式无效。");
            if(FullPanelAvailable){
                // When off, the controller is detached but the verified master remains.
                if(!apply&&!LightEnabled&&master!=null)AttachLightingPanel(preparePreset:true);
                if(loadPanel==null)throw new InvalidOperationException("等待 Lightwarden 控制器连接。");
                loadPanel(light.Settings,apply);
            }else{
                var look=apply?lightLook!:new LightLook();
                look.Import(light.Settings);
                if(apply)EditLook();
            }
            if(apply){mix=light.Mix;setUserOnly?.Invoke(false);}
        }
        if(apply){
            SetLightEnabled(light.Enabled);
            SaveLightLook();
            if(lightSaveError!="")throw new IOException(lightSaveError);
        }
    }

    private void ApplyEffects(GraphicsPreset p){
        try{
            var reason=EffectBlock(p.Nr!=null,p.Light!=null);
            if(reason!="")throw new InvalidOperationException(reason);
            var note=p.Nr is {} nr?ApplyNrProfile(nr):"";
            if(p.Light is {} light)LoadLightProfile(light,true);
            PresetStatus("已应用 · "+p.Name+note);
        }catch(Exception e){
            Write("预设附加设置 · "+e);
            PresetStatus("画质已切换，附加设置未全部应用 · "+e.Message,true);
            visible=true;page=PresetPage;
        }
    }

    private void SavePersonalPreset(FrameGeneration gen,string name,int index=-1){
        try{
            var profile=CaptureEffects(CurrentPreset(gen),includeNr,includeLight) with{Name=name};
            var profiles=quality.GraphicsPresets;
            var old=index<0?null:profiles[index];
            if(index<0)profiles.Add(profile);
            else profiles[index]=profile;
            try{quality.Save();}
            catch{
                if(old==null)profiles.RemoveAt(profiles.Count-1);
                else profiles[index]=old;
                throw;
            }
            selectedPreset=GraphicsPreset.Names.Length+(index<0?profiles.Count-1:index);
            newPresetName="";confirmPreset=null;
            PresetStatus((index<0?"已保存 · ":"已覆盖 · ")+name);
        }catch(Exception e){PresetStatus("保存失败 · "+e.Message,true);}
    }
}
