"""Keep the embedded Lightwarden client off the host's output and installer paths."""


def adapt(name, source):
    def replace(old, new=''):
        nonlocal source
        if source.count(old) != 1:
            raise RuntimeError(f'{name}: expected one {old!r}')
        source = source.replace(old, new)

    def cut(start, end, new=''):
        a = source.index(start)
        replace(source[a:source.index(end, a + len(start))], new)

    if name == 'Plugin.cs':
        for draw in ['HomeDraw', 'MadeOverlay.Draw']:
            for op in ['+=', '-=']:
                indent = 8 if op == '+=' else 12
                replace(' ' * indent + f'PluginInterface.UiBuilder.Draw {op} {draw};\n')
        cut('        UnloadStep("the call at the end of Dalamud', '        UnloadStep("your own lights"')
        cut('            p.homeSpoke = p.HomeTop(', '            else if (addon != 0 && minor < RequiredAddonMinor)')
        replace('            else if (addon != 0 && minor < RequiredAddonMinor)', '            if (addon != 0 && minor < RequiredAddonMinor)')
        replace('            PartTimes.At("MadeFrame");\n            if (loaded) MadeFrame();\n')
        cut('            case "fg": StopSweep(', '\n')
        replace('        RetireOptions(config);', '        RetireOptions(config);\n        HostOutput(config);')
        # Zero the control words even if a legacy preset or a path-tracing
        # quality level would request a live change to the game's resolution.
        cut('            if ((rtMaster && rtRr || rtMade', '            atmos.FxCeil =',
            '            atmos.DlssCtl = 0u;\n            atmos.FsrCtl = 0u;\n')
        cut('            try { DlssSizeLiveTick();', '            if (cameraBroken)')
        replace('    private bool dlssLiveErrSaid;\n')
    elif name == 'PublicBuild.cs':
        replace('var changed = DrawHomeSection(p, c);', 'var changed = false;')
    elif name == 'Problems.cs':
        replace('    private bool homeSpoke;\n')
        replace(' && !homeSpoke)', ')')
        replace('var home = homeSpoke || c.HomeOn;', 'var home = c.HomeOn;')
    elif name == 'HomePlugin.cs':
        cut('    internal static string NewFilesHow =>', '\n',
            '    internal static string NewFilesHow => "请在 SodiumXIV 运行库页更新光照组件";')
        cut('    internal string NeedsAddon\n', '    private bool HomeAgain(',
            '    internal string NeedsAddon => $"渲染组件 {AddonVer(AddonMinorNow)} 版本过旧 · 请在运行库页升级";\n\n')
    elif name == 'Indoors.cs':
        replace('"Halls and covered rooms: " + NeedsAddon', '"大厅与室内 · " + NeedsAddon')
    elif name == 'FirstLook.cs':
        cut('    /// <summary>(Package 234) The add-on takes its place', '    /// <summary>Each frame update.')
        replace(' || Card.Rtx && m.Name.StartsWith("Dlss", StringComparison.Ordinal)')
        replace('                if (c.DlssControls) DlssAskNow(c);\n')
    elif name == 'PresetFields.cs':
        # State fields are excluded from both export and the import checklist.
        replace('        return m;', '''        Add(Kind.State, "DlssControls", "DlssJitterMatch", "DlssPreset", "DlssSize", "DlssSizeCustom",
            "DlssSizeLive", "DlssOnLight", "LightAfter", "FsrOn", "FsrSharpness", "GposeKeepSize");
        return m;''')
    elif name == 'PresetPlugin.cs':
        replace('        RetireOptions(c);', '        RetireOptions(c);\n        HostOutput(c);')
    elif name == 'Photo.cs':
        replace('        GposeSizeTick();\n')
    elif name == 'MadeFrames.cs':
        cut('    private void MadeFrame()\n', '    private string MadeText(')
    elif name == 'UpscalingPlugin.cs':
        cut('    internal bool SizeHeld =>', '\n', '    internal bool SizeHeld => false;')
        cut('        BridgeWindow.DrawGetAll(p, false);', '        ImGui.BeginDisabled(p.AddonMinorNow < SceneSizeAddonMinor);',
            '        ImGui.TextDisabled("超分和补帧由 SodiumXIV 控制");\n')
    elif name == 'SimplePage.cs':
        replace('            changed |= DrawSimpleRenderSize(p, c);\n')
        replace('            DrawRtNetwork(p, "##simplert");\n            DrawMadeRow(p, "##simplert", SimpleWidth);\n')
    elif name == 'RtPage.cs':
        replace('return (st & 15u) == 2u ? "Running." + RtCostText()', 'return (st & 15u) == 2u ? "运行中" + RtCostText()')
        replace(' ms of your card\'s time a frame.', ' 毫秒/帧')
        cut('            Ui.Heading("The picture##rt2");', '            Ui.Heading("To your taste##rt2");')
        cut('            ImGui.PushTextWrapPos(0f);\n            ImGui.TextDisabled("In the chat, also from a macro:', '            return false;')
    elif name == 'RtLight.cs':
        replace('internal bool rtRr = true;', 'internal bool rtRr = false;')
        # The renderer also accepts these requests through the legacy RT link.
        cut('                  | (rtRr ? RtLightBlock.Rr', '\n')
        cut('                | (rtMade && (!SweepRunning || rtMadeTried)', '\n')
    elif name == 'RtSave.cs':
        source = source.replace('PluginInterface.GetPluginConfigDirectory()', 'PanelDirectory')
        replace('                MadeGuardStart();\n')
        replace('            MadeGuardTick(now);\n')
        replace('                rtSaveLast = RtSaveText();', '                rtSaveLast = correctRtFile ? "" : RtSaveText();')
        replace('            if (!doc.RootElement.TryGetProperty(n, out var e)) continue;',
                '''            if (!doc.RootElement.TryGetProperty(n, out var e)) continue;
            if (n is "rtMade" or "rtRr")
            {
                if (e.ValueKind == JsonValueKind.True)
                {
                    correctRtFile = true;
                    if (n == "rtMade") PanelFrameWarning?.Invoke();
                }
                continue;
            }''')
    return source
