"""Build the optional Chinese Lightwarden control assembly from the pinned AGPL sources."""
import os, sys, subprocess as sp, pathlib, shutil, re, zipfile, json
P=pathlib.Path
here=P(__file__).resolve().parent
dest=here.parents[1]/'Dev/obj/SodiumLight'
rev='ae0c4a66aea945c00300131a4d764fc9555b883c'  # Lightwarden 1.208.9
repo=P(os.environ.get('LW_SOURCE',dest/'upstream'))
def run(*args,**kw): return sp.run(args,check=True,**kw)
if not (repo/'.git').is_dir():
    run('git','init',repo)
if sp.run(['git','-C',repo,'cat-file','-e',rev],stderr=sp.DEVNULL).returncode:
    run('git','-C',repo,'fetch','--depth=1','https://github.com/hbyunjoe/FFXIV-Lightwarden.git',rev)
src=dest/'PanelSrc'
src.mkdir(parents=True,exist_ok=True)
run('git','-C',repo,'archive','--format=zip','-o',dest/'upstream.zip',rev,'plugin')
with zipfile.ZipFile(dest/'upstream.zip') as z:
    z.extractall(src)
src=src/'plugin'
# Only translate presentation arguments. Never translate filenames, identifiers,
# commands, cached preset values or strings used in protocol comparisons.
api=re.compile(r'\bImGui\.(Checkbox|SliderFloat[234]?|SliderInt[234]?|DragFloat[234]?|DragInt[234]?|RadioButton|Button|SmallButton|TabItemButton|BeginTabItem|Selectable|TreeNode|TreeNodeEx|CollapsingHeader|TextUnformatted|TextWrapped|TextDisabled|TextColored|SetTooltip|Combo|BeginCombo|ColorEdit3|ColorEdit4|InputInt|InputFloat[234]?|InputText|InputTextWithHint|ProgressBar|Begin|BeginPopupModal)\(')
def translate(s):
    edits=[]
    for m in api.finditer(s):
        start=m.end()
        if '//' in s[s.rfind('\n',0,start)+1:start] or m[1]=='ProgressBar': continue
        args=[]; depth=0; quoted=False; escape=False
        for j in range(start,min(start+5000,len(s))):
            ch=s[j]
            if quoted:
                if escape:escape=False
                elif ch=='\\':escape=True
                elif ch=='"':quoted=False
            elif ch=='"':quoted=True
            elif ch in '([{':depth+=1
            elif not depth and ch in ',)':
                args.append((start,j))
                if ch==')':break
                start=j+1
            elif ch in ')]}':depth-=1
        for k in {'TextColored':[1],'InputTextWithHint':[0,1],'BeginCombo':[0,1],'Combo':[0,2]}.get(m[1],[0]):
            if k>=len(args):continue
            a,b=args[k]; val=s[a:b].strip()
            if not val or val.startswith(('ref ','"##','out ','null')): continue
            func='Options' if k==2 else 'Label' if k==0 and not m[1].startswith(('Text','SetTool')) else 'Text'
            edits.append((a,b,'Zh.'+func+'('+val+')'))
    for a,b,v in sorted(edits,reverse=True): s=s[:a]+v+s[b:]
    return s

# Only rewrite reads through the plugin's live config. Upstream UI and preset
# serialization work with their original fields (c.*), including custom values.
caps={
    'ReflQuality':(2,1,0,0), 'GiQuality':(1,1,0,0),
    'LampShadowCount':(10,8,5,3),
    'GiLampsCharaMapLamps':(1,1,1,1), 'CloudsSteps':(56,48,32,32),
    'FogQuality':(2,1,1,0), 'AoQuality':(2,1,1,0),
    'SkinQuality':(2,2,1,1), 'SkinTransmissionLightsMax':(4,3,2,1),
}
disable_at={
    'PlanarFull':1, 'Planar':2, 'CloudsEvery':1, 'SoftShadowRays':1, 'LampGameMaps':1,
    'FogFine':1, 'FogFluid':2, 'GiLampsChara':2, 'CloudsLightInside':2,
    'GiThisFrame':3, 'ReflGear':3, 'FogLampShadows':3,
    'SkinTransmissionLights':3, 'GiLamps':4, 'Refl':4,
}
rules={k:f'Limit(config.{k},{",".join(map(str,v))})' for k,v in caps.items()}
rules.update({k:f'Below(config.{k},{v})' for k,v in disable_at.items()})
rules.update(ShadowMapSun='Shadow(config.ShadowMapSun)',ShadowMapLamps='Shadow(config.ShadowMapLamps)',
             ShadowMapScenery='SceneryShadow(config.ShadowMapScenery)',
             CharaBudget='Characters(config.CharaBudget)',CharaBudgetThick='Characters(config.CharaBudgetThick)',
             SoftShadowQuality='ShadowSamples(config.SoftShadowQuality)',GiEffectsHalfRate='HalfRate(config.GiEffectsHalfRate)')
matched=set()
def limit_read(m):
    key=m[1]
    matched.add(key)
    return 'sodiumBudget.'+rules[key]

integration=['Panel.cs','LightBudget.cs','Performance.cs','RestoringHook.cs','Clipboard.cs']
# Text built from live values can't use the TSV lookup.
wording={
    'Plugin.cs':[
        ('$"A crisp low layer with drifting wisps, within {fineR:0} m of you. "\n                        + "Needs \\"The mist moves round you\\".\\nCost: Low to Medium (an estimate), and 2 MB of video memory."',
         '$"在你周围 {fineR:0} m 内生成带飘散雾缕的清晰低层薄雾。需要开启“随周围气流移动的薄雾”。\\n开销：低至中（估算），并占用 2 MB 显存。"'),
        ('$"In a house: the room round you gets {shade * 100f:0} % of the fill light"','$"房屋内：周围房间补光 {shade * 100f:0}%"'),
        ('$", characters {(1f + (shade - 1f) * p.HouseShadeK) * 100f:0} %."','$" · 角色 {(1f + (shade - 1f) * p.HouseShadeK) * 100f:0}%"'),
        ('". No characters drawn with it last frame."','" · 上一帧无角色使用"'),
        ('var name = eyes ? "Eye emissive" : "Sphere-map shine";','var name = Zh.Text(eyes ? "Eye emissive" : "Sphere-map shine");'),
        ('name + ": needs the ReShade add-on " + ShineEyeAddon + "."','name + "：需要 ReShade 附加组件 " + ShineEyeAddon'),
        ('name + ": off with Lightwarden or Lighting controls off."','name + "：光照与后期或光照控制已关闭"'),
        ('name + ": at 1.00 (the game\'s) now."','name + "：当前为 1.00（游戏原值）"'),
        ('" (gear drawn with it last frame)." : " (no gear with a sphere map drawn last frame)."','"（已应用于装备）" : "（画面中无此类装备）"'),
        ('" (eyes drawn with it last frame)." : " (no eyes drawn with it last frame)."','"（已应用于眼睛）" : "（画面中无此类眼睛）"'),
        ('return $"{name}: x{v:0.00} now"','return $"{name}：当前 x{v:0.00}"'),
        ('var text = $"{name}: x{v:0.00} now"','var text = $"{name}：当前 x{v:0.00}"'),
        ('HouseShadeAddon) return $"Needs the add-on that came with this plugin (installed: {AddonVer(p.AddonMinorNow)})."','HouseShadeAddon) return $"渲染组件 {AddonVer(p.AddonMinorNow)} 版本过旧 · 请在运行库页升级"'),
        ('$"Needs the add-on that came with this plugin (installed: {AddonVer(p.AddonMinorNow)})." : p.shelter.WaterLine()','$"渲染组件 {AddonVer(p.AddonMinorNow)} 版本过旧 · 请在运行库页升级" : p.shelter.WaterLine()'),
        ('" An eye shader couldn\'t take it (see ReShade.log)."','" 部分眼部着色器不支持，详见 ReShade.log。"'),
    ],
    'Indoors.cs':[
        ('$"Halls and covered rooms: needs the add-on that came with this plugin (installed: {AddonVer(AddonMinorNow)})."','$"大厅与室内：渲染组件 {AddonVer(AddonMinorNow)} 版本过旧 · 请在运行库页升级"'),
    ],
    'Shelter.cs':[
        ('"The roofs\' map: {0:N0} part(s) of the buildings round you{1}{2}{3}. {4:0.0} ms a walk on the game\'s thread, a little each frame."',
         '"屋顶识别：周围 {0:N0} 个建筑部件{1}{2}{3} · 主线程 {4:0.0} 毫秒/轮，分帧执行"'),
        ('", most kept from an earlier visit"','"，多数来自已存结果"'),
        ('", read in {0:0.0} s"','"，读取 {0:0.0} 秒"'),
        ('", {0:N0} to go"','"，剩余 {0:N0}"'),
        ('", made again {0} time(s)"','"，重建 {0} 次"'),
        ('"Water: {0:N0} part(s) of it here, over {1:N0} square metres of the 256 m round you."','"水面：周围 256 m 内 {0:N0} 处，共 {1:N0} 平方米"'),
        ('"Halls and covered rooms: {0:N0} square metres of the 256 m round you"','"大厅与室内：周围 256 m 内 {0:N0} 平方米"'),
        ('"; where you stand: {0:0} % indoors."','" · 当前位置室内占比 {0:0}%"'),
    ],
    'SimplePage.cs':[
        ('$"Needs the ReShade add-on 1.164 or newer (this one is {AddonVer(p.AddonMinorNow)})."','$"渲染组件 {AddonVer(p.AddonMinorNow)} 版本过旧 · 请在运行库页升级"'),
        ('$" This screen tells Windows about {nits:0} nits."','$"\\n\\n屏幕向 Windows 报告的峰值约 {nits:0} 尼特。"'),
        ('$"Use the screen\'s {nits:0}##simplehdr"','$"使用屏幕峰值 {nits:0}##simplehdr"'),
        ('"On (paper white {0:0}, peak {1:0} nits)."','"已开启 · 纸白 {0:0} · 峰值 {1:0} 尼特"'),
    ],
}
for p in src.glob('*.cs'):
    if p.name in integration:continue
    s=p.read_text(encoding='utf-8-sig')
    if p.name in ('Plugin.cs','GposeAfPlugin.cs','CharaBudgetPlugin.cs','Indoors.cs'):
        # Some upstream scene features read the master setting directly.
        # Suppress only runtime reads. Keep the editor and saved flag untouched.
        s=re.sub(r'(?<![.\w])config\.Enabled\b(?!\s*=)',r'(!userOnly && config.Enabled)',s)
    if p.name in ('FootIk.cs','SunAngle.cs'):
        feet=p.name=='FootIk.cs'
        delegate='AnimUpdateDelegate' if feet else 'HandOverDelegate'
        edits={
            f'private Hook<{delegate}>? hook;':f'private RestoringHook<{delegate}>? hook;',
            f'interop.HookFromAddress<{delegate}>(':f'new RestoringHook<{delegate}>(',
        }
        if feet:
            # Never put an inline hook over an unknown active redirect. Only
            # allow pristine entries or the existing verified disabled chain.
            start=s.index('            var hookedBefore =')
            s=s[:start]+s[s.index('            ReadOnlySpan<byte> head',start):]
            edits.update({
                'if (!hookedBefore)\n            {':'var hookedBefore = false;\n            {',
                'hook!.Original(a1, a2);':'using var call = hook!.Enter();\n        call.Original(a1, a2);',
                '        CutRelease();\n        hook?.Disable();\n        Release();\n        hook?.Dispose();\n        hook = null;':
                    '        try { hook?.Dispose(); }\n        catch (Exception ex) { Plugin.Log.Error(ex, "Lightwarden: feet: unhook failed."); }\n        CutRelease();\n        Release();',
                '):X} hooked"':'):X} hooked via SafetyHook"',
            })
        else:
            edits.update({
                'var h = hook;':'using var call = hook!.Enter();',
                'h!.OriginalDisposeSafe(env, dayTime, timeScale);':'call.Original(env, dayTime, timeScale);',
                '        try { hook?.Disable(); } catch { }\n        try { hook?.Dispose(); } catch { }':
                    '        try { hook?.Dispose(); }\n        catch (Exception ex) { Plugin.Log.Error(ex, "Lightwarden: sun: unhook failed."); }',
                'ready (the environment':'ready via SafetyHook (the environment',
            })
        for old,new in edits.items():
            if s.count(old)!=1:raise RuntimeError(f'{p.name}: expected one {old!r}')
            s=s.replace(old,new)
    if p.name in ('Plugin.cs','FogFluid.cs','CloudsHn.cs','CharaBudgetPlugin.cs'):
        s=re.sub(r'\bconfig\.('+'|'.join(rules)+r')\b',limit_read,s)
    s=s.replace('ReShadePreset.ini','SodiumLightPreset.ini').replace('ReShade.ini','SodiumLight.ini')
    s=s.replace('"SodiumLight.ini"','Plugin.HostIni').replace('"SodiumLightPreset.ini"','(Plugin.ExternalReShade ? "ReShadePreset.ini" : "SodiumLightPreset.ini")')
    if p.name=='FirstLook.cs':
        # Never auto-apply/save the shipped picture to another user's preset.
        s=s.replace('c.FirstLook = p.Reshade != null ? 2 : 0;', 'c.FirstLook = !ExternalReShade && p.Reshade != null ? 2 : 0;')
    if p.name=='FxTabs.cs':
        s=s.replace('if (!c.EffectOrderOwed)', 'if (ExternalReShade || !c.EffectOrderOwed)')
    s=s.replace(' frames a second now',' 帧/秒').replace(' ms a frame',' 毫秒/帧')
    s=re.sub(r'ImGui\.TableSetupColumn\(("[^"\n]+")',r'ImGui.TableSetupColumn(Zh.Label(\1)',s)
    s=s.replace('Show experimental options ({ExpHidden} hidden on this page)','显示实验选项（本页隐藏 {ExpHidden} 项）')
    s=s.replace('"  (shipped)"','"（内置）"').replace('" (shipped)"','"（内置）"').replace('"  (picture style)"','"（画面风格）"')
    if p.name=='Plugin.cs':
        # These overlays subscribe directly to UiBuilder.Draw, outside the host window.
        overlays=re.findall(r'PluginInterface\.UiBuilder\.Draw \+= (\w+);',s)
        assert len(overlays)==5
        for overlay in overlays:
            start=f'private void {overlay}()\n    {{'
            assert s.count(start)==1,overlay
            s=s.replace(start,start+'\n        if (GameGui.GameUiHidden) return;')
        assert s.count('        GameOwnUpdate();')==1 and s.count('profFlags: (config.GpuMeter ?')==1
        s=s.replace('        GameOwnUpdate();','        GameOwnUpdate();\n        UpdatePerformance();')
        # Apply the performance cap after the GPose override. Preserve the
        # upstream editor, saved presets and BetterShadows exclusion.
        pose='if (config.ShadowMapGposeLamps && state == "GPose") ask = ask with { Lamps = ShadowMapSizes.Max };'
        reading='var vram = atmos.TryReadVram(out var vr) && vr.Fresh;'
        fit='ask, config.ShadowMapFit, vram ? vr.BudgetMb'
        update='try { UpdateShadowMaps(); }'
        for part in (pose,reading,fit,update):
            if s.count(part)!=1: raise RuntimeError('Lightwarden shadow integration changed: '+part)
        s=s.replace(pose+'\n        '+reading,reading+'\n        ask = ask with { Lamps = sodiumBudget.PoseLamps(ask.Lamps, config.ShadowMapGposeLamps, vram ? vr.BudgetMb : 0, vram ? vr.UsageMb : 0) };')
        if pose in s: raise RuntimeError('GPose shadow cap not installed')
        s=s.replace(fit,'ask, config.ShadowMapFit || sodiumBudget.InPose || sodiumBudget.MemoryLimited, vram ? vr.BudgetMb')
        shadow_call='shadowMaps.Set((!userOnly && config.Enabled) && config.ShadowMaps,'
        if s.count(shadow_call)!=1: raise RuntimeError('Lightwarden shadowMaps.Set anchor changed')
        s=s.replace(shadow_call,'shadowMaps.Set((!userOnly && config.Enabled) && config.ShadowMaps && !sodiumBudget.MemorySevere,')
        s=s.replace(update,'try { UpdateShadowMaps(); ReportShadows(Environment.TickCount64); }')
        selftest_call='try { selfTest = GameSelfTest.FromGame(Scanner, config.SelfTestUnverified); }'
        if s.count(selftest_call)!=1: raise RuntimeError('Lightwarden selfTest anchor changed')
        s=s.replace(selftest_call,'try { selfTest = GetOrRunSelfTest(Scanner, config.SelfTestUnverified); }')
        loaded_anchor='        loaded = true;\n        window = new BridgeWindow(this);'
        # Runtime files are upgraded together by the host, never copied by hand.
        old_addon=re.compile(r'WarnText\(\$"This plugin was made for the ReShade add-on \{AddonVer\(MadeForAddon\)\}".*?Open the GitHub releases##addonold.*?\n                \}\n',re.S)
        s,found=old_addon.subn('WarnText($"渲染组件 {AddonVer(minor)} · 请在运行库页升级到 {AddonVer(MadeForAddon)}");\n',s)
        if found!=1: raise RuntimeError('Lightwarden old add-on warning changed')
        if s.count(loaded_anchor)!=1: raise RuntimeError('Lightwarden loaded anchor changed')
        s=s.replace(loaded_anchor,'        loaded = true;\n        StartMapFamiliesWarmup();\n        window = new BridgeWindow(this);')
        sky_old='''        if (!Overcast.ZoneOn(zone, OvercastZoneUse(zone)))
            lock (zoneLock)
            {
                if (!mapFamiliesBroken)
                    try
                    {
                        if (mapFamilies == null) LoadMapFamilies();
                        if (zoneMapInfo.TryGetValue(zone, out var info) && info.Bg.Length > 0 && mapFamilies!.TryGetValue(info.Bg, out var family))
                            s = MapZone.SkyZone(zone, family, z => Overcast.ZoneOn(z, zoneMapInfo.TryGetValue(z, out var i) ? i.Use : uint.MaxValue));
                    }
                    catch (Exception ex)
                    {
                        mapFamiliesBroken = true;
                        Log.Warning($"Lightwarden: couldn't read which zones share a map ({ex.Message}): each zone keeps its own light edits.");
                    }
            }'''
        sky_new='''        if (!Overcast.ZoneOn(zone, OvercastZoneUse(zone)))
        {
            if (Volatile.Read(ref mapFamilies) == null && !mapFamiliesBroken) { StartMapFamiliesWarmup(); return zone; }
            lock (zoneLock)
            {
                if (!mapFamiliesBroken)
                    try
                    {
                        if (mapFamilies == null) LoadMapFamilies();
                        if (zoneMapInfo.TryGetValue(zone, out var info) && info.Bg.Length > 0 && mapFamilies!.TryGetValue(info.Bg, out var family))
                            s = MapZone.SkyZone(zone, family, z => Overcast.ZoneOn(z, zoneMapInfo.TryGetValue(z, out var i) ? i.Use : uint.MaxValue));
                    }
                    catch (Exception ex)
                    {
                        mapFamiliesBroken = true;
                        Log.Warning($"Lightwarden: couldn't read which zones share a map ({ex.Message}): each zone keeps its own light edits.");
                    }
            }
        }'''
        if s.count(sky_old)!=1: raise RuntimeError('Lightwarden SkyZoneFor anchor changed')
        s=s.replace(sky_old,sky_new)
        settings_zone_old='''        try
        {
            if (mapFamilies == null) LoadMapFamilies();
            if (!zoneMapInfo.TryGetValue(territory, out var info) || info.Bg.Length == 0 || !mapFamilies!.TryGetValue(info.Bg, out var family)
                || family.Length <= 1) return territory;
            var counts = ZoneEditCounts(family);
            return SceneLights.PickSettingsZone(territory, family, t => zoneMapInfo.TryGetValue(t, out var i) ? i.Use : uint.MaxValue,
                                                t => counts.TryGetValue(t, out var n) ? n : 0);
        }'''
        settings_zone_new='''        try
        {
            lock (zoneLock)
            {
                if (mapFamilies == null) LoadMapFamilies();
                if (!zoneMapInfo.TryGetValue(territory, out var info) || info.Bg.Length == 0 || !mapFamilies!.TryGetValue(info.Bg, out var family)
                    || family.Length <= 1) return territory;
                var counts = ZoneEditCounts(family);
                return SceneLights.PickSettingsZone(territory, family, t => zoneMapInfo.TryGetValue(t, out var i) ? i.Use : uint.MaxValue,
                                                    t => counts.TryGetValue(t, out var n) ? n : 0);
            }
        }'''
        if s.count(settings_zone_old)!=1: raise RuntimeError('Lightwarden SettingsZoneFor anchor changed')
        s=s.replace(settings_zone_old,settings_zone_new)
        s=s.replace('profFlags: (config.GpuMeter ?', 'profFlags: ((config.GpuMeter || PanelTiming) ?')
        s=s.replace('PluginInterface.GetPluginConfig() as Configuration ?? MigrateFromDofBridge()','PanelRead()')
        s=s.replace('PluginInterface.SavePluginConfig(', 'PanelSave(')
        s=s.replace('public Plugin()\n    {','public Plugin()\n    {\n        try {')
        s=s.replace('    }\n\n    private volatile bool loaded;', '        } catch { try { Dispose(); } catch {} throw; }\n    }\n\n    private volatile bool loaded;')
        s=s[:s.index('        PluginInterface.UiBuilder.OpenMainUi += Open;')]+s[s.index('        Log.Information($"Lightwarden: reader:'):]
        s=re.sub(r'^.*(?:windows\.Draw;|OpenMainUi -= Open|OpenConfigUi -= Open|Commands\.RemoveHandler|private bool commandShortAdded;).*\n','',s,flags=re.M)
        # SodiumXIV owns the one persistent switch, before this panel is even created.
        start=s.index('            var changed = Ui.Checkbox("Enable Lightwarden", ref c.Enabled);')
        end=s.index('changed |= Ui.Checkbox("Keep effects on through fades##hold"',start)
        s=s[:start]+'            var changed = '+s[end+len('changed |= '):]
        # Disposal may happen in an earlier callback in the same framework tick.
        assert s.count('        try { UpdateFrame(framework); }')==1
        s=s.replace('        try { UpdateFrame(framework); }','        if (!loaded) return;\n        try { UpdateFrame(framework); }')
        # The private runtime gates FX directly without changing the saved techniques.
        s=s.replace('(GameOwnNow ? 8u : 0u)','0u')
        s=s.replace('if (savedConfig == null) config.FirstLook = 1;', 'if (savedConfig == null) { config.FirstLook = 1; config.ShowAllSettings = true; }')
        s=s.replace('config = savedConfig ?? new();', 'config = savedConfig ?? new();\n        if (ExternalReShade && config.FirstLook == 2) config.FirstLook = 0;')
        s=s.replace('private void Open() => window.IsOpen = true;', 'private void Open() => PanelRequest?.Invoke();')
        s=s.replace('loaded = false;\n        try { hexPicker.Dispose();', 'loaded = false;\n        UnloadStep("UI", RestoreUi);\n        try { hexPicker.Dispose();')
        s=s.replace('ImGui.BeginTabBar("LightwardenTabs")','ImGui.BeginTabBar("LightwardenTabs", ImGuiTabBarFlags.FittingPolicyScroll)')
    if p.name=='PresetCore.cs':
        # Optional metadata, ignored by unmodified LWPRESET1 readers.
        s=s.replace('public JObject? Zones;', 'public bool FromClipboard;\n    public JObject? SodiumPerformance;\n    public JObject? Zones;')
        s=s.replace('if (p.Zones != null) o["zoneEdits"]', 'if (p.SodiumPerformance != null) o["sodiumPerformance"] = p.SodiumPerformance;\n        if (p.Zones != null) o["zoneEdits"]')
        s=s.replace('p.Zones = Obj(o, "zoneEdits", false);','p.SodiumPerformance = Obj(o, "sodiumPerformance", false);\n        p.Zones = Obj(o, "zoneEdits", false);')
    if p.name=='PresetPlugin.cs':
        for anchor, replacement in [
            ('        if (p.presetMsg.Length > 0)', '        p.DrawClipboard();\n        if (p.presetMsg.Length > 0)'),
            ('        var fxAll = PresetFxCapture(false);\n        if (fxAll != null) o["reshade"]',
             '        if (presetPlan?.Preset is { FromClipboard:true, SodiumPerformance:not null }) o["sodiumPerformance"] = BudgetSnapshot();\n        var fxAll = PresetFxCapture(false);\n        if (fxAll != null) o["reshade"]'),
            ('                var q = plan.Preset;', '                var q = plan.Preset;\n                DrawClipboardBudget(q);'),
            ('            presetHash = "";\n            presetHasUndoTick', '            CommitClipboard(p);\n            presetHash = "";\n            presetHasUndoTick')
        ]:
            if s.count(anchor)!=1:raise RuntimeError('Lightwarden preset integration changed: '+anchor)
            s=s.replace(anchor,replacement)
        s=re.sub(r'^        (?:var desc = p\.PresetFind|if \(desc\.Length > 0\) \{ ImGui\.PushTextWrapPos).*\n','',s,flags=re.M)
        s=s.replace('PluginInterface.GetPluginConfigDirectory()', 'PanelDirectory')
        s=s.replace('"Loaded: none."','"未载入预设"').replace('"Loaded: "', '"当前预设 · "')
    if p.name=='Stack.cs':
        stack_edits={
            '    private Hook<SetMatricesDelegate>? hook;\n    private bool hookTried;':
                '    private RestoringHook<SetMatricesDelegate>? hook;\n    private bool hookTried, hookEnabled;',
            '    public bool HookReady => hook != null && hookError.Length == 0 && !disposed;':
                '    public bool HookReady => hook != null && hookEnabled && hookError.Length == 0 && !disposed;',
            '        this.selfTest = selfTest;\n    }':
                '        this.selfTest = selfTest;\n        PrepareHook();\n    }',
            '''    private void EnsureHook()
    {
        if (hookTried || disposed) return;
        hookTried = true;
        try
        {
            if (!selfTest.Ok(GameFeature.Stack)) throw new InvalidOperationException(selfTest.WhyOff(GameFeature.Stack));
            var address = selfTest.Live("camera.set_matrices");
            if (address == 0) throw new InvalidOperationException("the render camera's SetMatrices wasn't found");
            hook = interop.HookFromAddress<SetMatricesDelegate>(address, Detour);
            hook.Enable();
            HookStatus = $"ready (the render camera's SetMatrices at RVA 0x{selfTest.Rva("camera.set_matrices"):X})";
        }
        catch (Exception ex)
        {
            hook?.Dispose();
            hook = null;
            HookStatus = "not found: " + ex.Message;
        }
    }''':'''    private void PrepareHook()
    {
        if (disposed || !selfTest.Ok(GameFeature.Stack)) return;
        var address = selfTest.Live("camera.set_matrices");
        if (address == 0) return;
        try
        {
            hook = new RestoringHook<SetMatricesDelegate>(address, Detour);
        }
        catch (Exception ex)
        {
            hook?.Dispose();
            hook = null;
            hookTried = true;
            HookStatus = "not found: " + ex.Message;
        }
    }

    private void EnsureHook()
    {
        if (hookEnabled || hookTried || disposed) return;
        hookTried = true;
        try
        {
            if (hook == null)
            {
                if (!selfTest.Ok(GameFeature.Stack)) throw new InvalidOperationException(selfTest.WhyOff(GameFeature.Stack));
                var address = selfTest.Live("camera.set_matrices");
                if (address == 0) throw new InvalidOperationException("the render camera's SetMatrices wasn't found");
                hook = new RestoringHook<SetMatricesDelegate>(address, Detour);
            }
            hook.Enable();
            hookEnabled = true;
            HookStatus = $"ready via SafetyHook (the render camera's SetMatrices at RVA 0x{selfTest.Rva("camera.set_matrices"):X})";
        }
        catch (Exception ex)
        {
            hook?.Dispose();
            hook = null;
            HookStatus = "not found: " + ex.Message;
        }
    }''',
            '        var h = hook;':
                '        using var call = hook!.Enter();',
            '        h!.OriginalDisposeSafe(cam, view);':
                '        call.Original(cam, view);',
            '        try { hook?.Disable(); } catch { }\n        try { hook?.Dispose(); } catch { }':
                '        try { hook?.Dispose(); }\n        catch (Exception ex) { Plugin.Log.Error(ex, "Lightwarden: stack: unhook failed."); }',
        }
        for old,new in stack_edits.items():
            if s.count(old)!=1:raise RuntimeError(f'Stack.cs: expected one {old!r}')
            s=s.replace(old,new)
    if p.name=='Showcase.cs':
        s=s.replace('internal bool LwOn => config.Enabled', 'internal bool LwOn => !userOnly && config.Enabled')
        s=s.replace('ImGui.TextWrapped(GameOwnStatusText(p, c));','if (showing) ImGui.TextUnformatted(ExternalReShade ? "LW 已暂停" : "游戏原画");')
        s=s.replace('"The game\'s own picture##gameown"', 'ExternalReShade ? "暂停 LW##gameown" : "The game\'s own picture##gameown"')
        s=s.replace('Lightwarden is off: this is the game\'s own picture already.','光照和后期均已关闭，预设已保留。')
        s=s.replace('Showing Lightwarden\'s picture (whole picture).','光照与后期已启用。').replace(' Just switched back: the GI, the AO and the exposure settle over about a second.', '间接光、遮蔽和曝光约需一秒稳定。')
    if p.name=='Ui.cs':
        s=s.replace('return (i >= 0 ? label[..i] : label).Trim();','return Zh.Text((i >= 0 ? label[..i] : label).Trim());')
    if p.name=='SearchPlugin.cs':
        s=s.replace('var where = h.Top + (h.Sub.Length > 0 ? " > " + h.Sub', 'var where = Zh.Text(h.Top) + (h.Sub.Length > 0 ? " > " + Zh.Text(h.Sub)')
        s=s.replace('var name = h.Shown.ToLowerInvariant();','var name = (h.Shown + " " + h.Label + " " + Zh.Text(h.Top) + " " + Zh.Text(h.Sub)).ToLowerInvariant();')
    if p.name=='SimplePage.cs':
        for old, new in [
            ('Ui.Tip(l == Quality.Ultra ? "The full look, with nothing left out." : "Puts every row below at " + Quality.LevelNames[l]\n                            + ". A row that has no such level takes the next one up.");',
             'Ui.Tip(l == Quality.Ultra ? "完整画质，不省略任何细节。" : $"将下方所有选项设为“{Zh.Text(Quality.LevelNames[l])}”；若某项没有该档位，则自动选用高一档。");'),
            ('Ui.Tip(r.Tip + (shown == Quality.Custom\n                        ? "\\nCustom: its settings no longer match the level (changed by hand in the other tabs, or the level itself changed "\n                          + "in an update). Pick a level to apply it again."\n                        : shown == Quality.Ultra ? "" : "\\nNow: " + r.What[shown]));',
             'Ui.Tip(Zh.Text(r.Tip) + (shown == Quality.Custom\n                        ? "\\n自定义：当前参数已与该档位不一致（可能在其他标签页手动修改过，或更新调整了档位定义）。重新选择档位即可再次应用。"\n                        : shown == Quality.Ultra ? "" : "\\n当前：" + Zh.Text(r.What[shown])));'),
            ('Ui.Tip(tip + (have ? "" : "\\nNot available now: ReShade isn\'t answering, or this effect isn\'t loaded in ReShade."));',
             'Ui.Tip(Zh.Text(tip) + (have ? "" : "\\n当前不可用：ReShade 未响应，或此效果未在 ReShade 中加载。"));'),
        ]:
            if s.count(old)!=1: raise RuntimeError(f'SimplePage.cs: expected one {old[:60]!r}')
            s=s.replace(old,new)
    for old,new in wording.get(p.name,()):
        if s.count(old)!=1:raise RuntimeError(f'{p.name}: expected one {old[:70]!r}')
        s=s.replace(old,new)
    if 'ImGui.' in s:s=translate(s)
    p.write_text(s,encoding='utf8')
if rules.keys()-matched:raise RuntimeError(f'Missing render controls: {rules.keys()-matched}')
for name in integration+['zh.tsv','manual.tsv','tips.tsv']:
    shutil.copyfile(here/name,src/name)
project=src/'Lightwarden.csproj'
s=project.read_text().replace('<AssemblyName>Lightwarden','<AssemblyName>SodiumLightPanel')
s=s.replace('</Project>','<ItemGroup><EmbeddedResource Include="zh.tsv;manual.tsv;tips.tsv" /></ItemGroup></Project>')
project.write_text(s)
lib=os.environ.get('DALAMUD_LIB_PATH') or os.environ.get('DALAMUD_HOME') or os.path.join(os.environ['APPDATA'],'XIVLauncherCN/addon/Hooks/dev')
run('dotnet','build',project,'-c','Release','-p:DalamudLibPath='+str(P(lib)),'-o',dest/'panel')
with zipfile.ZipFile(dest/'SodiumLightPanel-source.zip','w',zipfile.ZIP_DEFLATED) as z:
    for p in src.iterdir():
        if p.is_file():z.write(p,p.name)
    z.write(here/'build.py','build.py')
    z.write(here/'NOTICE.txt','NOTICE.txt')
