param([string]$Csv,[int]$GamePid,[UInt64]$Address,[string]$PackagePath="$PSScriptRoot/../bin/Release/SodiumXIV")
$ErrorActionPreference='Stop'
$lib=if($env:DALAMUD_LIB_PATH){$env:DALAMUD_LIB_PATH}else{Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'}
foreach($name in 'TerraFX.Interop.Windows','Dalamud.Bindings.ImGui','InteropGenerator.Runtime','FFXIVClientStructs','Dalamud','0Harmony'){
    [void][Reflection.Assembly]::LoadFrom("$lib\$name.dll")
}
$package=(Resolve-Path -LiteralPath $PackagePath).Path
$asm=[Reflection.Assembly]::LoadFrom("$package/SodiumXIV.dll")
$type=$asm.GetType("FramePerfect.FrameGeneration",$true)
$static=[Reflection.BindingFlags]'NonPublic,Static'
$route=$type.GetMethod('CompatibleGpu',$static)
foreach($model in 'GeForce RTX 3070 Laptop GPU','NVIDIA GeForce RTX 2080 Ti'){
    if(!$route.Invoke($null,@($model))){throw "Missing compatible adapter $model"}
}
foreach($model in 'NVIDIA GeForce RTX 4090','NVIDIA GeForce RTX 5090','NVIDIA RTX 3000 Ada','AMD Radeon'){
    if($route.Invoke($null,@($model))){throw "Wrong SM86 route $model"}
}
'PASS: native and compatibility runtime isolation'
$profileType=$asm.GetType('FramePerfect.NvidiaFrameProfile',$true)
$decode=$profileType.GetMethod('Decode',$static)
$warn=$profileType.GetMethod('Warning',[Reflection.BindingFlags]'NonPublic,Instance')
foreach($raw in 0,1,2,3,15,16,[uint32]::MaxValue){
    $profile=$decode.Invoke($null,@([uint32]$raw,[uint32]0,$false))
    $expected=if($raw -ge 1 -and $raw -le 15){1+$raw}else{0}
    if($profile.Multiplier -ne $expected -or $profile.Detail -notmatch '游戏'){throw "Wrong NVIDIA count $raw"}
    foreach($target in 0,2,3,4){
        $message=$warn.Invoke($profile,@($target))
        if($expected -and $expected -ne $target){
            if($message -notmatch "×$expected"){throw "Missing NVIDIA warning $raw -> $target"}
        }elseif($message){throw "Unexpected NVIDIA warning $raw -> $target"}
    }
}
foreach($globalOnly in $true,$false){
    $location=if($globalOnly){0}else{1}
    if($decode.Invoke($null,@([uint32]1,[uint32]$location,$globalOnly)).Detail -notmatch '全局'){throw 'Lost global NVIDIA profile'}
}
if($profileType.GetMethod('Read',$static).Invoke($null,@('')).Multiplier){throw 'Missing executable inferred a driver override'}
'PASS: read-only NVIDIA app/global frame count, adaptive and fixed conflicts, unknown settings'
$support=$type.GetMethod('SupportMessage',$static)
foreach($cuda in $true,$false){
    $label=if($cuda){'CUDA XeFG'}else{'DLSS FG'}
    if($support.Invoke($null,@(-3123,[uint32]0,$cuda)) -notmatch 'NGX.*帧生成覆盖'){throw 'Missing NGX conflict diagnosis'}
    if($support.Invoke($null,@(-3118,[uint32]0,$cuda)) -notmatch '重启游戏'){throw 'Missing Streamline restart guidance'}
    $hint=$support.Invoke($null,@(-3104,[uint32]4,$cuda))
    if(!$hint.StartsWith($label) -or $hint -notmatch '硬件加速 GPU 计划.*HAGS.*重启电脑'){throw "Missing HAGS instructions: $hint"}
    $unknown=$support.Invoke($null,@(-3104,[uint32]153,$cuda))
    if($unknown -match '0x' -or $unknown -notmatch '诊断包'){throw "Unknown SDK error leaked into the UI: $unknown"}
    $hint=$support.Invoke($null,@(-3104,[uint32]7,$cuda))
    if($hint -match 'HAGS' -or $hint -notmatch '显卡不受支持'){throw "Wrong GPU error: $hint"}
}
if($support.Invoke($null,@(-3105,[uint32]4,$true)) -notmatch 'Reflex.*HAGS'){throw 'Wrong Reflex error'}
'PASS: Streamline HAGS instructions and CUDA XeFG, DLSS FG and Reflex labels'
& (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File "$PSScriptRoot/../DlssG/TestReload.ps1" -PackagePath $package
if($LASTEXITCODE){throw 'Streamline reload test failed'}
$expand=$type.GetMethod('ExpandCameraView',$static)
$raw=[Numerics.Matrix4x4]::new(0,-0.70710665,0.7071067,4.5904e-41,0,0.70710665,0.7071067,7.64e-43,-0.9999999,0,0,0,111.22406,-155.8779,125.50266,0)
$view=$expand.Invoke($null,@($raw))
$raw.M14=[float]::NaN
$raw.M44=[float]::PositiveInfinity
if($expand.Invoke($null,@($raw)) -ne $view -or $view.M44 -ne 1 -or $view.M14 -or $view.M24 -or $view.M34 -or $view.Translation -ne $raw.Translation){throw 'Invalid affine camera expansion'}
$proj=[Numerics.Matrix4x4]::new(1.2784687,0,0,0,0,2.432765,0,0,0,0,0,-1,0,0,0.1,0)
$inv=[Numerics.Matrix4x4]::Identity
if(![Numerics.Matrix4x4]::Invert(($view*$proj),[ref]$inv) -or ![float]::IsFinite($inv.M43)){throw 'Invalid reversed-Z view projection'}
'PASS: game camera padding, non-finite padding and infinite reversed-Z projection'
$upgrade=$asm.GetType('FramePerfect.DllUpdater',$true).GetMethod('NeedsUpgrade',$static)
foreach($v in '310.6.0','310.9.16','311.0.0','','unknown'){
    if($upgrade.Invoke($null,@($v,'310.9.16')) -ne ($v -eq '310.6.0')){throw "Unexpected DLSS upgrade decision for $v"}
}
'PASS: DLSS upgrade only for known older versions'
$versionInfo=$asm.GetType('FramePerfect.DllUpdater',$true).GetMethod('VersionInfo',$static)
foreach($case in @(
    @('310.9.16','310.9.16',$false,'已是最新',$null),
    @('310.6.0','310.9.16',$false,'有更新','310.9.16'),
    @('310.9.16','310.10.0',$false,'有更新','310.10.0'),
    @('311.0.0','310.9.16',$false,'本地版本较新',$null),
    @('310.9.16','310.9.16',$true,'离线清单',$null),
    @('310.6.0','310.9.16',$true,'离线清单','310.9.16'),
    @('310.6.0','',$false,'待检查','310.9.16'),
    @('','310.9.16',$false,'未检测到',$null)
)){
    $info=$versionInfo.Invoke($null,$case[0..2])
    if($info.Item1 -ne $case[3] -or $info.Item2 -ne $case[4]){throw "Wrong DLSS status or update target for $case"}
}
'PASS: DLSS installed version, update target, offline and missing files'
$blob=$asm.GetType('FramePerfect.RuntimeManager+Bundle',$true).GetMethod('Blob',$static)
$fixture=Join-Path $PSScriptRoot '../obj/RuntimeFixture'
New-Item -ItemType Directory -Force "$fixture/FSR","$fixture/XeSS"|Out-Null
Copy-Item "$PSScriptRoot/../obj/FsrCheck/amd_fidelityfx_framegeneration_dx12.dll" "$fixture/FSR" -Force
Copy-Item "$PSScriptRoot/../obj/FSR/signedbin/amd_fidelityfx_upscaler_dx12.dll" "$fixture/FSR" -Force
foreach($name in 'libxess.dll','libxess_fg.dll','libxell.dll'){Copy-Item "$PSScriptRoot/../obj/XeSS/bin/$name" "$fixture/XeSS" -Force}
if(Get-ChildItem $package -Recurse -File|Where-Object Name -Match '^(amd_|libxe|nvngx_)'){throw 'Vendor binaries in plugin package'}
$actualHash=$blob.Invoke($null,@("$fixture/FSR/amd_fidelityfx_framegeneration_dx12.dll",[Threading.CancellationToken]::None))
if($actualHash -ne '445674331676665f18b5acd1b3c8621629cb0e75'){throw 'Streaming Git blob mismatch'}
'PASS: streaming hash against AMD SDK v2.4.0'
$anti=$type.GetMethod("WantsAntiLag",$static)
foreach($mask in 0..63){
    [object[]]$bits=foreach($b in 0..5){[bool]($mask -band (1 -shl $b))}
    if($anti.Invoke($null,$bits) -ne ($mask -eq 23)){throw "Anti-Lag routing $mask"}
}
'PASS: 64 Anti-Lag routing combinations'
$modeType=$asm.GetType('FramePerfect.ReflexMode',$true)
$effective=$asm.GetType('FramePerfect.FramePacing',$true).GetMethod('EffectiveMode',$static)
foreach($mode in [Enum]::GetValues($modeType)){
    foreach($background in $true,$false){
        if([int]$effective.Invoke($null,@($mode,$true,$background)) -ne 0){throw 'Reflex must yield to XeLL'}
    }
    if($effective.Invoke($null,@($mode,$false,$false)) -ne $mode){throw 'Reflex preference was lost'}
    $expected=if($mode.ToString() -eq 'Boost'){'On'}else{$mode.ToString()}
    if($effective.Invoke($null,@($mode,$false,$true)).ToString() -ne $expected){throw 'Background Reflex mode'}
}
'PASS: XeLL exclusivity, Reflex preference and no Boost in the background'
$recover=$type.GetMethod('XeLLRecovery',$static)
if($recover.Invoke($null,@($false,$false)).ToString() -ne 'IntelFlip' -or
   $recover.Invoke($null,@($true,$true)).ToString() -ne 'FsrFlip' -or
   $recover.Invoke($null,@($true,$false)).ToString() -ne 'Native'){throw 'XeLL recovery loop'}
'PASS: one XeLL retry then available backend or native'
$identify=$type.GetMethod('IsRtx',$static)
$choose=$type.GetMethod('ChooseXe',$static)
if($identify.Invoke($null,@([uint32]0x10de,'NVIDIA GeForce GTX 1660 SUPER'))){throw 'GTX 1660 classified as RTX'}
foreach($case in @(@(0x10de,'NVIDIA GeForce RTX 3070 Laptop GPU',$true),@(0x10de,'NVIDIA GeForce GTX 1080',$false),@(0x1002,'AMD Radeon RX 7800 XT',$false),@(0x8086,'Intel Arc A770',$false))){
    $rtx=$identify.Invoke($null,@([uint32]$case[0],$case[1]))
    if($rtx -ne $case[2]){throw 'Adapter classification failed'}
    if($choose.Invoke($null,@($false,$rtx)) -eq $rtx){throw 'Default engine selection failed'}
    if(!$choose.Invoke($null,@($true,$rtx))){throw 'Manual XeSS selection failed'}
}
$canRoute=$type.GetMethod('CanRoute',$static)
$rebuild=$type.GetMethod('RequestRebuild',$static)
if(!$identify.Invoke($null,@([uint32]0x10de,'NVIDIA GeForce RTX 2060 SUPER'))){throw '2060 Super'}
foreach($channel in 1,2,1,2,1,2,1,1,1,0){
    if($choose.Invoke($null,@($false,$true))){throw 'RTX reverted to XeSS'}
    if($canRoute.Invoke($null,@($true,$true,$true,[byte]$channel)) -ne ($channel -eq 1)){throw 'DLSS override'}
}
foreach($case in @(@($false,$true,$true),@($true,$false,$true),@($true,$true,$false))){
    if($canRoute.Invoke($null,@($case[0],$case[1],$case[2],[byte]1))){throw 'Unsafe override'}
}
if($rebuild.Invoke($null,@([long]500,[long]3000)) -or !$rebuild.Invoke($null,@([long]3000,[long]3000))){throw 'Rebuild coalescing'}
$modern=$type.GetMethod('ModernGpu',$static)
$ada=$type.GetMethod('IsAdaGaming',$static)
foreach($model in 'NVIDIA GeForce RTX 4070 Ti','NVIDIA GeForce RTX 5070 Ti Laptop GPU'){
    if(!$modern.Invoke($null,@($model)) -or $ada.Invoke($null,@($model)) -ne $model.Contains('4070')){throw 'Modern runtime selection'}
}
'PASS: explicit DLSS and XeSS, game overrides and rebuild throttling'
$flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$ctor=$type.GetConstructors($flags)[0]
$instance=$ctor.Invoke(@($PSScriptRoot,[Action[string]]{param($line) [Console]::WriteLine($line)}))
$emptyRoot=[IO.Directory]::CreateTempSubdirectory('SodiumInstall-')
$assets=$asm.GetType('FramePerfect.NativeAssets',$true).GetMethod('Ensure',$static)
$assets.Invoke($null,@($emptyRoot.FullName,$package,[Action[string]]{param($line)}))
foreach($folder in 'FSR','XeSS','Streamline'){
    $hash=(Get-Content "$($emptyRoot.FullName)/$folder/bridge.sha256" -Raw).Trim()
    if((Get-FileHash "$($emptyRoot.FullName)/$folder/$hash.dll").Hash -ne $hash){throw 'Missing bridge'}
}
$passType=$type.GetNestedType('SpatialPass',[Reflection.BindingFlags]::NonPublic)
if([Runtime.InteropServices.Marshal]::SizeOf([type]$passType) -ne 48){throw 'XeSS V5 pass layout mismatch'}
$trailType=$type.GetNestedType('SpatialTrail',[Reflection.BindingFlags]::NonPublic)
if([Runtime.InteropServices.Marshal]::SizeOf([type]$trailType) -ne 144){throw 'XeSS V6 trail layout mismatch'}
$stepType=$type.GetNestedType('SpatialStep',[Reflection.BindingFlags]::NonPublic)
if([Runtime.InteropServices.Marshal]::SizeOf([type]$stepType) -ne 24){throw 'XeSS step layout mismatch'}
$xeHash=(Get-Content "$($emptyRoot.FullName)/XeSS/bridge.sha256" -Raw).Trim()
$xeBridge=[Runtime.InteropServices.NativeLibrary]::Load("$($emptyRoot.FullName)/XeSS/$xeHash.dll")
try{
    foreach($symbol in 'observeSpatial','observeSpatialV2','replaceSpatialV2','replaceSpatialV3','replaceSpatialV4','replaceSpatialV5','observeSpatialV3','observeSpatialV4','observeSpatialV5','replaceSpatialV6','captureEasuV1','captureSpatialChainV1','captureSpatialChainV2','readFsrRouteV1','inspectFsrV1','captureFsrV1','applyEasuV1','applyOffscreenV1','resetEasuV1'){
        [void][Runtime.InteropServices.NativeLibrary]::GetExport($xeBridge,$symbol)
    }
    'PASS: XeSS EASU, V6 trail ABI and legacy bridge exports'
}finally{[Runtime.InteropServices.NativeLibrary]::Free($xeBridge)}
$traceLines=[Collections.Generic.List[string]]::new()
$uiTest=$ctor.Invoke(@($emptyRoot.FullName,[Action[string]]{param($line) $traceLines.Add($line)}))
try{
    # Include a lost scene older than the ring and verify that the next frame forgets it.
    $trace=$type.GetMethod('TraceSpatial',$flags)
    $dump=$type.GetMethod('LogSpatialEvents',$flags)
    $step=[Activator]::CreateInstance($stepType)
    $view=[Activator]::CreateInstance($trace.GetParameters()[5].ParameterType)
    $reason=[Runtime.InteropServices.Marshal]::StringToHGlobalAnsi('empty OM')
    try{
        $step.Reason=$reason
        $trace.Invoke($uiTest,@('aux',[uint32]960,[uint32]540,[uint32]3,$step,$view,[uint32]0))
        $step.Reason=[IntPtr]::Zero
        for($i=0;$i -lt 14;$i++){
            $trace.Invoke($uiTest,@('aux',[uint32]960,[uint32]540,[uint32]0,$step,$view,[uint32]0))
        }
        $dump.Invoke($uiTest,@())
        if($traceLines.Count -lt 2 -or $traceLines[-2] -notmatch '#1 empty OM' -or
           $traceLines[-1] -notmatch '#15 ' -or $traceLines[-1] -match '#3 '){throw 'XeSS trace lost or unordered'}
        $type.GetMethod('ResetScene',$flags).Invoke($uiTest,@())
        $traceLines.Clear()
        $dump.Invoke($uiTest,@())
        if($traceLines.Count){throw 'XeSS stale trace after frame boundary'}
        'PASS: XeSS spatial break, bounded history and frame reset'
    }finally{[Runtime.InteropServices.Marshal]::FreeHGlobal($reason)}
    $wantEasu=$type.GetMethod('WantsEasu',$static)
    foreach($manual in $true,$false){foreach($rtx in $true,$false){foreach($channel in 1,2){
        $want=$choose.Invoke($null,@($manual,$rtx))
        if($wantEasu.Invoke($null,@($want,[byte]$channel)) -ne (($manual -or !$rtx) -and $channel -eq 1)){throw 'Wrong EASU channel'}
    }}}
    $grid=$type.GetMethod('EasuGrid',$static)
    foreach($n in 239,240,241){
        if($grid.Invoke($null,@([uint32]$n,[uint32]135,[uint32]1,[uint32]3839,[uint32]2160)) -ne ($n -eq 240)){throw 'EASU dispatch grid mismatch'}
    }
    $chainGrid=$type.GetMethod('ChainGrid',$static)
    foreach($v in @(@(960,505,120,64),@(1130,594,142,75),@(1920,1080,240,135),@(2259,1271,283,159))){
        foreach($delta in -1,0,1){
            if($chainGrid.Invoke($null,@([uint32]($v[2]+$delta),[uint32]$v[3],[uint32]1,[uint32]$v[0],[uint32]$v[1])) -ne ($delta -eq 0)){throw 'Wrong pre-upscale grid'}
        }
    }
    'PASS: XeSS scaled input dispatch grids, odd sizes and 4K'
    $bindStep=$type.GetMethod('ChainAfterBind',$static)
    function Test-SceneChainBind([string]$from,[bool]$back,[bool]$depth,[uint32]$w,[uint32]$h,[string]$to,[uint32]$sw=1920,[uint32]$sh=1080){
        $step=[Enum]::Parse($bindStep.ReturnType,$from)
        $actual=$bindStep.Invoke($null,@($step,$back,$depth,$w,$h,$sw,$sh))
        if($actual.ToString() -ne $to){throw "Scene chain $from -> $actual, expected $to"}
    }
    Test-SceneChainBind Sharpened $true $false 3840 2160 Output
    Test-SceneChainBind Output $true $true 3840 2160 Ready
    Test-SceneChainBind Output $false $false 480 270 Auxiliary
    Test-SceneChainBind Output $false $false 564 317 Auxiliary 2259 1271
    Test-SceneChainBind Auxiliary $true $false 3840 2160 Rebound
    Test-SceneChainBind Rebound $true $true 3840 2160 Ready
    Test-SceneChainBind Output $false $true 480 270 Idle
    Test-SceneChainBind Output $false $false 960 540 Idle
    Test-SceneChainBind Auxiliary $true $true 3840 2160 Idle
    Test-SceneChainBind Rebound $false $false 480 270 Idle
    Test-SceneChainBind Prepared $true $false 3840 2160 Idle
    'PASS: #4/#8 post-output quarter-size effect, second backbuffer and interruptions'
    $routeType=$type.GetNestedType('FsrRoute',[Reflection.BindingFlags]::NonPublic)
    $dispatchType=$type.GetNestedType('FsrDispatch',[Reflection.BindingFlags]::NonPublic)
    if([Runtime.InteropServices.Marshal]::SizeOf([type]$routeType) -ne 48 -or
       [Runtime.InteropServices.Marshal]::SizeOf([type]$dispatchType) -ne 24){throw 'FSR entry ABI mismatch'}
    $record=[Activator]::CreateInstance($routeType)
    $dispatch=[Activator]::CreateInstance($dispatchType)
    $id=90001
    foreach($key in 'Prepare','Easu','Rcas','Source','Temp','Result'){
        $routeType.GetField($key,$flags).SetValue($record,[IntPtr]$id)
        $id++
    }
    function Set-FsrDispatch([int]$shader,[int]$src,[int]$dst){
        $dispatchType.GetField('Shader',$flags).SetValue($dispatch,[IntPtr]$shader)
        $dispatchType.GetField('Src',$flags).SetValue($dispatch,[IntPtr]$src)
        $dispatchType.GetField('Dst',$flags).SetValue($dispatch,[IntPtr]$dst)
    }
    $match=$type.GetMethod('MatchesFsr',$static)
    $pending=$type.GetField('fsrPending',$flags)
    $confirmed=$type.GetField('fsrConfirmed',$flags)
    $continueFsr=$type.GetMethod('ContinueFsr',$flags)
    $traceFsr=$type.GetMethod('TraceFsr',$flags)
    $resetFsr=$type.GetMethod('ResetEasu',$flags)
    $type.GetField('fsrTrace',$flags).SetValue($uiTest,$true)
    Set-FsrDispatch 90001 90004 90005
    if(!$match.Invoke($null,@($record,$dispatch,$true))){throw 'Prepare rejected'}
    $traceFsr.Invoke($uiTest,@($dispatch,[uint32]240,[uint32]135,[uint32]1,'Prepare'))
    $pending.SetValue($uiTest,$record)
    Set-FsrDispatch 90009 90007 90008
    if(!$continueFsr.Invoke($uiTest,@($dispatch,$true,$false)) -or $confirmed.GetValue($uiTest)){throw 'Unrelated dispatch stole pending Prepare'}
    Set-FsrDispatch 90002 90005 90004
    $traceFsr.Invoke($uiTest,@($dispatch,[uint32]240,[uint32]135,[uint32]1,'EASU'))
    if($continueFsr.Invoke($uiTest,@($dispatch,$true,$false)) -or $confirmed.GetValue($uiTest)){throw 'Wrong EASU write target accepted'}
    $pending.SetValue($uiTest,$record)
    Set-FsrDispatch 90002 90005 90006
    if($continueFsr.Invoke($uiTest,@($dispatch,$false,$false))){throw 'Wrong EASU grid accepted'}
    $type.GetMethod('LogFsrTrace',$flags).Invoke($uiTest,@([int]5))
    if($traceLines[-1] -notmatch '首次拒绝 #2 EASU 读写' -or $traceLines[-1] -notmatch 't0=T2→u0=T3.*t0=T3→u0=T2' -or
       $traceLines[-1] -match '9000[0-9]'){throw "FSR first rejection or anonymous trace invalid $($traceLines[-1])"}
    $traceLines.Clear()
    $pending.SetValue($uiTest,$record)
    if(!$continueFsr.Invoke($uiTest,@($dispatch,$true,$false)) -or !$confirmed.GetValue($uiTest)){throw 'Two-pass FSR needs RCAS'}
    $resetFsr.Invoke($uiTest,@($false))
    if($confirmed.GetValue($uiTest) -or $continueFsr.Invoke($uiTest,@($dispatch,$true,$false))){throw 'FSR snapshot crossed Present'}
    $pending.SetValue($uiTest,$record)
    Set-FsrDispatch 90009 90007 90005
    if($continueFsr.Invoke($uiTest,@($dispatch,$true,$false))){throw 'FSR scratch overwrites must reject'}
    'PASS: #4 FSR entry, two-pass confirmation, overwrite, grid, first rejection, anonymous texture IDs and Present reset'
    $queueFsr=$type.GetMethod('QueueFsr',$flags)
    $findFsr=$type.GetMethod('FindFsr',$flags)
    $consumeFsr=$type.GetMethod('ConsumeFsr',$flags)
    $countFsr=$type.GetField('fsrCount',$flags)
    $legacyShader=$type.GetField('easuShader',$flags)
    $pending.SetValue($uiTest,$record)
    $legacyShader.SetValue($uiTest,[IntPtr]90123)
    Set-FsrDispatch 90123 90005 90006
    if($continueFsr.Invoke($uiTest,@($dispatch,$true,$false))){throw 'Legacy shader fallback swallowed'}
    $legacyShader.SetValue($uiTest,[IntPtr]::Zero)
    Set-FsrDispatch 90001 90004 90005
    foreach($tick in 1..6){$queueFsr.Invoke($uiTest,@($record,[uint32]1920,[uint32]1080,[long]$tick))}
    if($countFsr.GetValue($uiTest) -ne 4 -or $findFsr.Invoke($uiTest,@($dispatch,[long]7)) -ne 0){throw 'Recorded FSR bounded FIFO'}
    $consumeFsr.Invoke($uiTest,@([int]1))
    if($countFsr.GetValue($uiTest) -ne 2){throw 'Earlier entries not retired'}
    $queueFsr.Invoke($uiTest,@($record,[uint32]1919,[uint32]1080,[long]8))
    if($countFsr.GetValue($uiTest) -ne 1){throw 'Same dispatch grid retained a different resolution'}
    if($findFsr.Invoke($uiTest,@($dispatch,[long]509)) -ne -1){throw 'Old FSR route reused after expiry'}
    $queueFsr.Invoke($uiTest,@($record,[uint32]1920,[uint32]1080,[long]9))
    foreach($round in 1..4){$resetFsr.Invoke($uiTest,@($false))}
    if($findFsr.Invoke($uiTest,@($dispatch,[long]10)) -ne -1){throw 'Old FSR route reused after four frames'}
    $queueFsr.Invoke($uiTest,@($record,[uint32]1920,[uint32]1080,[long]11))
    $pending.SetValue($uiTest,$record)
    $type.GetMethod('InvalidateFsr',$flags).Invoke($uiTest,@())
    Set-FsrDispatch 90002 90005 90006
    if($countFsr.GetValue($uiTest) -ne 0 -or $continueFsr.Invoke($uiTest,@($dispatch,$true,$false))){throw 'FSR resize retained a snapshot'}
    $finishTrace=$type.GetMethod('FinishFsrTrace',$flags)
    $traceEnabled=$type.GetField('fsrTrace',$flags)
    $deadlineFsr=$type.GetField('nextFsrTrace',$flags)
    $deadlineFsr.SetValue($uiTest,[long]0)
    foreach($rc in 1,2){
        $traceEnabled.SetValue($uiTest,$true)
        $finishTrace.Invoke($uiTest,@([int]$rc,$true))
        if($traceLines.Count -or $deadlineFsr.GetValue($uiTest)){throw 'Transient XeSS status consumed trace'}
    }
    $traceEnabled.SetValue($uiTest,$true)
    $finishTrace.Invoke($uiTest,@([int]0,$false))
    if($traceLines.Count){throw 'Full scale trace spam'}
    $finishTrace.Invoke($uiTest,@([int]5,$true))
    $traceEnabled.SetValue($uiTest,$true)
    $confirmed.SetValue($uiTest,$true)
    $finishTrace.Invoke($uiTest,@([int]0,$true))
    $finishTrace.Invoke($uiTest,@([int]0,$true))
    if($traceLines.Count -ne 1 -or !$type.GetField('healthyFsrPath',$flags).GetValue($uiTest)){throw 'Healthy FSR trace repeated'}
    $finishTrace.Invoke($uiTest,@([int]5,$true))
    if($type.GetField('healthyFsrPath',$flags).GetValue($uiTest) -or $deadlineFsr.GetValue($uiTest)){throw 'Miss did not re-arm trace'}
    $resetFsr.Invoke($uiTest,@($true))
    $traceLines.Clear()
    'PASS: #4 legacy fallback, route consumption, resize, expiry, busy and healthy trace gating'
    $delay=$type.GetMethod('EasuRetryDelay',$static)
    if(((1..6|ForEach-Object {$delay.Invoke($null,@([int]$_))}) -join ',') -ne '500,1000,2000,4000,0,0'){throw 'EASU retry not bounded'}
    $misses=$type.GetField('easuMisses',$flags)
    $misses.SetValue($uiTest,2)
    $type.GetField('xeUnavailable',$flags).SetValue($uiTest,$true)
    $xeTick=$type.GetMethod('UpdateXe',$flags)
    $xeTick.Invoke($uiTest,@($false,$false,$false,$type.GetField('spatialOptions',$flags).GetValue($uiTest)))
    if($misses.GetValue($uiTest) -ne 0){throw 'XeSS early return retained EASU state'}
    $type.GetField('xeUnavailable',$flags).SetValue($uiTest,$false)
    'PASS: EASU RTX route, dispatch filter, bounded retries and early exit'
    $prefUi=$type.GetProperty('UiDetect',$flags)
    $acrylic=$type.GetField('AcrylicLoaded',$flags)
    $layers=$type.GetField('hasReShade',$flags)
    $beginUi=$type.GetMethod('BeginUiDetection',$flags)
    $sentUi=$type.GetField('appliedUiDetect',$flags)
    $acrylic.SetValue($uiTest,$true)
    $layers.SetValue($uiTest,$true)
    if($beginUi.Invoke($uiTest,@()) -ne 0){throw 'Auto forced compatibility without a bridge'}
    $type.GetMethod('EnsureFlipBridge',$flags).Invoke($uiTest,@())
    if(!$type.GetField('module',$flags).GetValue($uiTest)){throw 'No bridge after first Flip eligibility check'}
    'PASS: #10 cold eligibility path loads and binds the packaged bridge'
    # saved choice, AcrylicXIV loaded, ReShade attached, expected frame mode
    foreach($case in @(@(0,$true,$true,1),@(0,$false,$true,0),@(0,$true,$false,0),
                       @(0,$true,$true,1),@(2,$true,$true,2),@(2,$false,$true,2),
                       @(1,$false,$true,1),@(0,$true,$true,1),@(0,$false,$false,0))){
        $prefUi.SetValue($uiTest,$case[0])
        $acrylic.SetValue($uiTest,$case[1])
        $layers.SetValue($uiTest,$case[2])
        if($beginUi.Invoke($uiTest,@()) -ne $case[3] -or $sentUi.GetValue($uiTest) -ne $case[3] -or
           $prefUi.GetValue($uiTest) -ne $case[0]){throw "Wrong AcrylicXIV detection $case"}
    }
    'PASS: AcrylicXIV auto detection, reload, missing layers and manual overrides'
}finally{$uiTest.Dispose()}
# #4. When the spatial pass is missing, both generation and a pending
# Anti-Lag 2 activation depend on that input. Do not blame XeSS on menus,
# on the DLSS channel, during initialization or after successful handoff.
$spatialProbe=$ctor.Invoke(@($emptyRoot.FullName,[Action[string]]{param($line)}))
try{
    $waitingScene=$type.GetProperty('WaitingForXeScene',$flags)
    $latencyLabel=$type.GetProperty('LatencyLabel',$flags)
    $reportXe=$type.GetMethod('ReportXe',$flags)
    $type.GetProperty('Radeon',$flags).SetValue($spatialProbe,$true)
    foreach($key in 'InWorld','Combined','UseXe'){$type.GetField($key,$flags).SetValue($spatialProbe,$true)}
    $type.GetField('currentChannel',$flags).SetValue($spatialProbe,[byte]1)
    foreach($code in 1,2,4,3,0){
        [void]$reportXe.Invoke($spatialProbe,@($code,[uint32]972,[uint32]1728,$true))
        if($waitingScene.GetValue($spatialProbe) -ne ($code -eq 3) -or
            ($latencyLabel.GetValue($spatialProbe) -match 'Anti-Lag 2.*等待场景输入') -ne ($code -eq 3)){
            throw "Wrong spatial wait status for result $code"
        }
    }
    [void]$reportXe.Invoke($spatialProbe,@(3,[uint32]972,[uint32]1728,$true))
    $lastGame=$type.GetField('lastGameInput',$flags)
    $gameInput=$type.GetProperty('SpatialGameInput',$flags)
    $lastGame.SetValue($spatialProbe,[Environment]::TickCount64)
    if(!$gameInput.GetValue($spatialProbe) -or $waitingScene.GetValue($spatialProbe) -or
        $type.GetProperty('XeActive',$flags).GetValue($spatialProbe) -or $type.GetProperty('XeFrames',$flags).GetValue($spatialProbe) -ne 1){
        throw 'Verified game FSR input counted as XeSS or still waiting for generation'
    }
    $lastGame.SetValue($spatialProbe,[long]([Environment]::TickCount64-1000))
    if($gameInput.GetValue($spatialProbe) -or !$waitingScene.GetValue($spatialProbe)){throw 'Stale game input survived'}
    $type.GetField('IntelActive',$flags).SetValue($spatialProbe,$true)
    if($latencyLabel.GetValue($spatialProbe) -notmatch 'XeLL.*等待场景输入'){throw 'Intel generation reported AMD latency'}
    $type.GetField('IntelActive',$flags).SetValue($spatialProbe,$false)
    foreach($key in 'InWorld','Combined','UseXe','showing','Paused'){
        $field=$type.GetField($key,$flags)
        $previous=$field.GetValue($spatialProbe)
        $field.SetValue($spatialProbe,!$previous)
        if($waitingScene.GetValue($spatialProbe)){throw "Stale spatial wait with $key changed"}
        $field.SetValue($spatialProbe,$previous)
    }
    $type.GetField('Flip',$flags).SetValue($spatialProbe,$true)
    if($waitingScene.GetValue($spatialProbe)){throw 'Plain Flip should not wait for XeSS'}
    $type.GetField('Flip',$flags).SetValue($spatialProbe,$false)
    $type.GetProperty('LatencyResult',$flags).SetValue($spatialProbe,-2)
    if($latencyLabel.GetValue($spatialProbe) -notmatch '不可用'){throw 'Masked Anti-Lag failure'}
    $type.GetField('currentChannel',$flags).SetValue($spatialProbe,[byte]2)
    if($waitingScene.GetValue($spatialProbe)){throw 'Stale spatial wait after switching to DLSS'}
    'PASS: XeSS spatial input wait, Anti-Lag 2 status, focus and recovery'
}finally{$spatialProbe.Dispose()}
$plates=$ctor.Invoke(@($emptyRoot.FullName,[Action[string]]{param($line)}))
try{
    $supports=$type.GetProperty('CanSmoothPlates',$flags)
    $type.GetField('DlssActive',$flags).SetValue($plates,$true)
    $type.GetField('DlssXefg',$flags).SetValue($plates,$true)
    if($supports.GetValue($plates)){throw 'Nameplates enabled without a bridge'}
    $type.GetMethod('Load',$flags).Invoke($plates,@())
    foreach($case in @(@('',$false,$true),@('10 位 SDR',$true,$true),@('HDR10',$true,$true),@('scRGB',$false,$false))){
        $type.GetField('ColorLabel',$flags).SetValue($plates,$case[0])
        $type.GetField('SawRgb10',$flags).SetValue($plates,$case[1])
        if($supports.GetValue($plates) -ne $case[2]){throw "Wrong nameplate format gate $case"}
    }
    $type.GetField('DlssXefg',$flags).SetValue($plates,$false)
    $type.GetField('ColorLabel',$flags).SetValue($plates,'')
    if($supports.GetValue($plates)){throw 'Nameplates enabled on DLSSG'}
    $type.GetField('plateCount',$flags).SetValue($plates,7)
    $type.GetField('plateAt',$flags).SetValue($plates,[long]123)
    $type.GetMethod('ResetUiSession',$flags).Invoke($plates,@())
    if($type.GetField('plateCount',$flags).GetValue($plates) -or $type.GetField('plateAt',$flags).GetValue($plates)){
        throw 'Stale nameplates survived an output reset'
    }
}finally{$plates.Dispose()}
'PASS: plate bridge, CUDA SDR / HDR10 gating and snapshot reset'
$managerType=$asm.GetType('FramePerfect.RuntimeManager',$true)
$empty=$managerType.GetConstructors($flags)[0].Invoke(@($emptyRoot.FullName))
$complete=$managerType.GetConstructors($flags)[0].Invoke(@([string]$fixture))
$missing=$managerType.GetMethod('Missing',$flags)
foreach($state in [Enum]::GetValues($asm.GetType('FramePerfect.OutputMode',$true))){
    if(($null -ne $missing.Invoke($empty,@($state))) -ne ($state.ToString() -notin 'Native','DlssFlip','CudaFlip')){throw "Missing dependency not reported $state"}
    if($missing.Invoke($complete,@($state))){throw "Existing runtime ignored $state"}
}
# Only recommend the engine selected for the actual adapter. Flip requires
# the base FSR runtime even after the selected generation engine is disabled.
$recommend=$managerType.GetMethod('Recommend',$static)
foreach($case in @(
    @($true,$false,$false,$true,'Flip','Fsr'),
    @($true,$false,$false,$true,'DlssFlip','Fsr,Streamline'),
    @($true,$false,$false,$true,'CudaFlip','Fsr,Streamline,Cuda'),
    @($true,$true,$false,$true,'FsrFlip','Fsr,XeSr'),
    @($false,$false,$false,$true,'FsrFlip','Fsr,XeSr'),
    @($false,$false,$false,$true,'IntelFlip','Fsr,XeSr,XeFg'),
    @($false,$false,$false,$false,'Native','XeSr'),
    @($true,$false,$false,$false,'Native',''),
    @($true,$false,$false,$false,'Fsr','Fsr'),
    @($true,$false,$true,$true,'CudaFlip','Fsr,FsrSr,Streamline,Cuda'),
    @($false,$false,$true,$true,'IntelFlip','Fsr,FsrSr,XeFg')
)){
    $mode=[Enum]::Parse($asm.GetType('FramePerfect.OutputMode'),$case[4])
    $plan=$recommend.Invoke($null,@($case[0],$case[1],$case[2],$case[3],$mode))
    $picked=(@('Fsr','FsrSr','XeSr','XeFg','Streamline','Cuda')|Where-Object {$plan.$_}) -join ','
    if($picked -cne $case[5]){throw "Runtime recommendations for $case gave $picked"}
}
'PASS: GPU and engine recommendations, including explicit Flip opt-out'
# Super-resolution and native frame generation may be installed independently.
$xeFolder=Join-Path $emptyRoot.FullName 'XeSS'
New-Item -ItemType Directory -Force $xeFolder|Out-Null
$intelMode=[Enum]::Parse($asm.GetType('FramePerfect.OutputMode',$true),'IntelFlip')
foreach($srOnly in $true,$false){
    if($srOnly){
        Copy-Item "$fixture/XeSS/libxess.dll" $xeFolder
    }else{
        Remove-Item -LiteralPath "$xeFolder/libxess.dll"
        Copy-Item "$fixture/XeSS/libxess_fg.dll","$fixture/XeSS/libxell.dll" $xeFolder
    }
    $split=$managerType.GetConstructors($flags)[0].Invoke(@($emptyRoot.FullName))
    $sr=$managerType.GetField('XeSr',$flags).GetValue($split)
    if($sr.GetType().GetField('Installed',$flags).GetValue($sr) -ne $srOnly -or
        ($null -ne $missing.Invoke($split,@($intelMode))) -ne $srOnly){throw 'XeSS and XeFG installation coupled'}
}
'PASS: independent XeSS and XeFG+XeLL installations'
# Both AMD libraries share a folder and a repository, but nothing else.
$amdRoot=[IO.Directory]::CreateTempSubdirectory('SodiumAmd-')
$amdFolder=(New-Item -ItemType Directory -Force "$($amdRoot.FullName)/FSR").FullName
function Get-AmdState{
    $set=$managerType.GetConstructors($flags)[0].Invoke(@($amdRoot.FullName))
    foreach($name in 'Fsr','FsrSr'){
        $item=$managerType.GetField($name,$flags).GetValue($set)
        $kind=$item.GetType()
        [pscustomobject]@{Item=$item;Kind=$kind;Installed=$kind.GetField('Installed',$flags).GetValue($item)
            Current=$kind.GetField('Current',$flags).GetValue($item);Previous=$kind.GetProperty('HasPrevious',$flags).GetValue($item)}
    }
}
Copy-Item "$fixture/FSR/amd_fidelityfx_upscaler_dx12.dll" $amdFolder
New-Item -ItemType Directory -Force "$amdFolder/versions/4.0.1.2740"|Out-Null
$gen,$sr=Get-AmdState
$sr.Kind.GetMethod('AuditDefault',$flags).Invoke($sr.Item,@())
if($gen.Installed -or !$sr.Installed -or !$sr.Kind.GetField('Installed',$flags).GetValue($sr.Item) -or
   !$gen.Previous -or $sr.Previous){throw 'AMD libraries coupled'}
# Versioned layout: its own pointer, never the frame generation one.
$srNew="$amdFolder/versions/sr/9.9.9"
New-Item -ItemType Directory -Force $srNew|Out-Null
Copy-Item "$fixture/FSR/amd_fidelityfx_upscaler_dx12.dll" $srNew
Set-Content "$srNew/amd_fidelityfx_upscaler_dx12.dll.sha256" (Get-FileHash "$srNew/amd_fidelityfx_upscaler_dx12.dll").Hash
$sr.Kind.GetMethod('Activate',$flags).Invoke($sr.Item,@([string](Get-Item $srNew).FullName))
Copy-Item "$fixture/FSR/amd_fidelityfx_framegeneration_dx12.dll" $amdFolder
$gen,$sr=Get-AmdState
if((Test-Path "$amdFolder/runtime.txt") -or !(Test-Path "$amdFolder/runtime-sr.txt") -or !$gen.Installed -or !$sr.Installed -or
   $gen.Current -ne $gen.Kind.GetProperty('Default',$flags).GetValue($gen.Item) -or (Split-Path $sr.Current -Leaf) -ne '9.9.9'){throw 'AMD version pointers mixed'}
Set-Content "$srNew/amd_fidelityfx_upscaler_dx12.dll" 'damaged'
$gen,$sr=Get-AmdState
if(!$gen.Installed -or !$sr.Installed -or (Split-Path $sr.Current -Leaf) -eq '9.9.9'){throw 'Damaged FSR version not rolled back'}
Remove-Item -LiteralPath $amdRoot.FullName -Recurse -Force
'PASS: FSR upscaler installs, versions and rolls back apart from FSR FG'
# An upgrade from the old combined Intel layout should work offline.
$legacyXe=Join-Path $xeFolder 'versions/1.2.3'
New-Item -ItemType Directory -Force $legacyXe | Out-Null
Copy-Item "$fixture/XeSS/libxell.dll" $legacyXe
Set-Content -LiteralPath "$xeFolder/libxell.dll" -Value 'damaged'
$pair=$managerType.GetField('Intel',$flags).GetValue($split)
$pair.GetType().GetMethod('AuditDefault',$flags).Invoke($pair,@())
if(!$missing.Invoke($split,@($intelMode))){throw 'Damaged XeLL passed audit'}
$reuse=$pair.GetType().GetMethod('Reuse',$flags)
$expected=(Get-FileHash "$fixture/XeSS/libxell.dll").Hash
$restored=Join-Path $xeFolder 'restored.dll'
if(!$reuse.Invoke($pair,@('libxell.dll',[string]$restored,[string]$expected,$false)) -or
    (Get-FileHash $restored).Hash -ne $expected){throw 'Missed valid legacy XeLL'}
$gitHash=$blob.Invoke($null,@("$fixture/XeSS/libxess_fg.dll",[Threading.CancellationToken]::None))
if(!$reuse.Invoke($pair,@('libxess_fg.dll',"$xeFolder/staged.dll",$gitHash,$true))){throw 'Redownloaded unchanged XeFG'}
Copy-Item $restored "$xeFolder/libxell.dll" -Force
'PASS: damaged XeLL, legacy cache reuse, unchanged partner reuse'
# DLSS-G uses a private pinned SDK directory. The FSR/Xe runtime manager must not install it.
$dlssProbe=$type.GetConstructors($flags)[0].Invoke(@($emptyRoot.FullName,[Action[string]]{param($line)}))
$pluginType=$asm.GetType('FramePerfect.Plugin',$true)
$panel=[Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($pluginType)
foreach($case in @(
    @{State=2;Expected=2},@{State=1;Expected=2},@{State=2;Handoff=$true;Expected=0},
    @{State=2;Changed=$true;Expected=1},@{State=3;Shared=$true;Expected=0},
    @{State=1;Mute=$true;Expected=2},@{State=3;Shared=$true;Mute=$true;Expected=0}
)){
    $map=[IO.MemoryMappedFiles.MemoryMappedFile]::CreateNew("SodiumTest-$([guid]::NewGuid())",360)
    $checkView=$map.CreateViewAccessor()
    try{
        $checkView.Write(56,[int]$(if($case.Shared){0}elseif($case.Changed){1}else{$case.State}))
        if($case.Shared){$checkView.Write(320,[int]3)}
        $pluginType.GetField('master',$flags).SetValue($panel,$map.CreateViewAccessor())
        $pluginType.GetField('lastMaster',$flags).SetValue($panel,[int]$case.State)
        $pluginType.GetField('lwLoaded',$flags).SetValue($panel,[bool]$case.Handoff)
        $pluginType.GetField('externalPanel',$flags).SetValue($panel,[bool]$case.Shared)
        $releasePanel=$pluginType.GetMethod('ReleaseLightingPanel',$flags)
        if($case.Mute){
            $releasePanel.Invoke($panel,@($true))
            if($null -eq $pluginType.GetField('master',$flags).GetValue($panel) -or
                $checkView.ReadInt32(56) -ne $case.Expected -or
                $checkView.ReadInt32(320) -ne $(if($case.Shared){2}else{0})){
                throw "Unexpected Lightwarden master-off state: $($case.State)"
            }
        }
        $releasePanel.Invoke($panel,@($false))
        if($checkView.ReadInt32(56) -ne $case.Expected -or $checkView.ReadInt32(320) -ne 0){
            throw "Unexpected Lightwarden unload state: $($case.State)"
        }
    }finally{$checkView.Dispose();$map.Dispose()}
}
'PASS: SodiumLight master off, unload, original controller handoff and shared ReShade release'
$showError=$pluginType.GetMethod('ShowOutputError',$flags)
$dlssError=$type.GetProperty('DlssError',$flags)
$dlssError.SetValue($dlssProbe,$support.Invoke($null,@(-3104,[uint32]4,$true)))
if(!$showError.Invoke($panel,@($dlssProbe))){throw 'Missing HAGS notice after native fallback'}
$draftField=$pluginType.GetField('outputDraft',$flags)
$draftField.SetValue($panel,[Activator]::CreateInstance($asm.GetType('FramePerfect.OutputSettings',$true)))
if($showError.Invoke($panel,@($dlssProbe))){throw 'Old failure obscures draft'}
$draftField.SetValue($panel,$null)
$type.GetMethod('SetCombined',$flags).Invoke($dlssProbe,@($true,$false))
if($showError.Invoke($panel,@($dlssProbe))){throw 'Old failure obscures active output'}
$dlssMode=[Enum]::Parse($asm.GetType('FramePerfect.OutputMode',$true),'DlssFlip')
$type.GetMethod('RequestMode',$flags).Invoke($dlssProbe,@($dlssMode,$true))
if($dlssError.GetValue($dlssProbe)){throw 'Stale failure on retry'}
'PASS: HAGS footer after fallback, editing, active output and retry'
$check=$type.GetField('dlssCheck',$flags).GetValue($dlssProbe)
try { $check.GetAwaiter().GetResult() | Out-Null } catch { if($_.Exception.GetBaseException() -isnot [IO.IOException]){ throw } }
$type.GetMethod('ApplyPending',$flags).Invoke($dlssProbe,@())
if(!$check.IsFaulted -or $type.GetProperty('SelectedMode',$flags).GetValue($dlssProbe).ToString() -ne 'FsrFlip'){throw 'DLSS trial disturbed active output'}
if($type.GetProperty('ReserveLatency',$flags).GetValue($dlssProbe)){throw 'DLSS trial retained Reflex'}
'PASS: DLSS trial rejects missing SDK and preserves active FSR and Reflex'
& "$PSScriptRoot/TestPresets.ps1" -Assembly $asm -Generation $dlssProbe
& "$PSScriptRoot/TestLightPaths.ps1" -Assembly $asm
'PASS: bridge-only install, dependency detection, existing runtime reuse'
if(!('SodiumTestHandler' -as [type])){
    Add-Type -TypeDefinition @"
using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
public class SodiumTestHandler:HttpMessageHandler{
    public int Calls;
    public string Index;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage q,CancellationToken ct){
        Calls++;
        var r=new HttpResponseMessage(Calls==1?HttpStatusCode.OK:HttpStatusCode.TooManyRequests);
        r.Content=new StringContent(Index);
        r.Headers.RetryAfter=new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
        return Task.FromResult(r);
    }
}
"@
}
$handler=[SodiumTestHandler]::new()
$client=[Net.Http.HttpClient]::new($handler)
try{
    $get=$asm.GetType('FramePerfect.GitHubMetadata',$true).GetMethod('Get',$static)
    $handler.Index=Get-Content "$PSScriptRoot/../../runtimes.json" -Raw
    $dir="$($emptyRoot.FullName)/update-cache"
    New-Item -ItemType Directory -Force $dir|Out-Null
    Set-Content "$dir/retry.txt" ([DateTimeOffset]::UtcNow.AddHours(1).ToUnixTimeSeconds())
    foreach($phase in 0,1,2){
        if($phase -eq 1){[IO.File]::SetLastWriteTimeUtc("$dir/runtimes.json",[DateTime]::UtcNow.AddHours(-8))}
        if($phase -eq 2){Remove-Item -LiteralPath "$dir/runtimes.json"}
        foreach($repo in 'NVIDIA/DLSS','intel/xess','GPUOpen-LibrariesAndSDKs/FidelityFX-SDK'){
            $task=$get.Invoke($null,@($client,[string]"$($emptyRoot.FullName)/FSR",$repo,[Threading.CancellationToken]::None))
            $result=$task.GetAwaiter().GetResult()
            if(!$result.Item1.Tag -or $result.Item2 -ne ($phase -gt 0)){throw "Unexpected index result $repo"}
        }
        if($handler.Calls -ne [Math]::Min(2,1+$phase)){throw 'Index requests or cooldown broken'}
    }
    'PASS: shared vendor index, old API limit, HTTP 429, stale and embedded fallback'
}finally{
    $client.Dispose()
    if($emptyRoot.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or !$emptyRoot.Name.StartsWith('SodiumInstall-')){throw 'Unexpected test path'}
    $emptyRoot.Delete($true)
}
$flip=$type.GetMethod("ToggleOutput",$flags)
$fg=$type.GetMethod("Set",$flags)
$combo=$type.GetMethod("SetCombined",$flags)
$active=$type.GetField("Combined",$flags)
$flip.Invoke($instance,@($true,$false))
$fg.Invoke($instance,@($true,$false))
if(!$type.GetField("Flip",$flags).GetValue($instance) -or $type.GetField("Enabled",$flags).GetValue($instance)){throw "Flip guard failed"}
$combo.Invoke($instance,@($true,$true))
if($active.GetValue($instance)){throw "Flip allowed combo"}
$flip.Invoke($instance,@($false,$false))
$fg.Invoke($instance,@($true,$false))
$flip.Invoke($instance,@($true,$false))
if($type.GetField("Flip",$flags).GetValue($instance) -or !$type.GetField("Enabled",$flags).GetValue($instance)){throw "FG guard failed"}
$combo.Invoke($instance,@($true,$true))
if($active.GetValue($instance)){throw "FG allowed combo"}
$fg.Invoke($instance,@($false,$false))
$combo.Invoke($instance,@($true,$true))
$fg.Invoke($instance,@($true,$false))
$flip.Invoke($instance,@($true,$false))
if(!$active.GetValue($instance) -or $type.GetField("Flip",$flags).GetValue($instance) -or $type.GetField("Enabled",$flags).GetValue($instance)){throw "Combo guard failed"}
$combo.Invoke($instance,@($false,$false))
if($active.GetValue($instance)){throw "Combo still active"}
$intel=$type.GetMethod("StartIntel",$flags)
$intelActive=$type.GetField("IntelActive",$flags)
$live=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
$intel.Invoke($live,@($false))
if(!$intelActive.GetValue($live) -or !$active.GetValue($live) -or $type.GetField("trialRequested",$flags).GetValue($live)){throw "XeFG continuous mode failed"}
$type.GetField("intelCheck",$flags).GetValue($live).GetAwaiter().GetResult() | Out-Null
$combo.Invoke($live,@($false,$false))
if($intelActive.GetValue($live) -or $active.GetValue($live)){throw "XeFG stop failed"}
"PASS: XeFG continuous mode, runtime hashes and stop"
"PASS: switches are mutually exclusive"
$limiterType=$asm.GetType("FramePerfect.OriginalFrameLimiter",$true)
$limiter=[Activator]::CreateInstance($limiterType,$true)
$settings=[Activator]::CreateInstance($asm.GetType("FramePerfect.Configuration",$true))
if(!$settings.EarlyFrameWait -or !$settings.AntiLag2 -or $settings.Reflex.ToString() -ne 'On'){throw 'Latency defaults'}
$loaded=[System.Text.Json.JsonSerializer]::Deserialize('{"EarlyFrameWait":false,"AntiLag2":false,"Reflex":0}',$settings.GetType(),[System.Text.Json.JsonSerializerOptions]::Default)
if($loaded.EarlyFrameWait -or $loaded.AntiLag2 -or [int]$loaded.Reflex -ne 0){throw 'Explicit latency opt-out lost'}
'PASS: latency defaults and saved opt-out'
$modes=$asm.GetType("FramePerfect.OutputMode",$true)
$options=$asm.GetType("FramePerfect.OutputSettings",$true)
$readOptions=$options.GetMethod("Read",$static)
$writeOptions=$options.GetMethod("Write",$flags)
$modeProperty=$options.GetProperty("Mode",$flags)
$request=$type.GetMethod("RequestMode",$flags)
$apply=$type.GetMethod("ApplyPending",$flags)
$actualMode=$type.GetProperty("ActiveMode",$flags)
$pause=$type.GetMethod("SetComboPaused",$flags)
$sampleConfig=[Activator]::CreateInstance($settings.GetType())
$cadences=$asm.GetType("FramePerfect.FrameCadence",$true)
$policy=$options.GetField("Cadence",$flags)
if($sampleConfig.Cadence.ToString() -ne 'Balanced'){throw 'Missing default cadence'}
foreach($choice in [Enum]::GetValues($cadences)){
    $before=$sampleConfig.Cadence
    $draft=$readOptions.Invoke($null,@($sampleConfig,[Enum]::Parse($modes,'FsrFlip')))
    $policy.SetValue($draft,$choice)
    if($sampleConfig.Cadence -ne $before){throw 'Cadence changed before Apply'}
    $writeOptions.Invoke($draft,@($sampleConfig))
    $restored=$readOptions.Invoke($null,@($sampleConfig,[Enum]::Parse($modes,'IntelFlip')))
    if($sampleConfig.Cadence -ne $choice -or $policy.GetValue($restored) -ne $choice){throw 'Cadence setting lost'}
}
'PASS: balanced default, three cadence settings, draft and apply'
$draft=$readOptions.Invoke($null,@($sampleConfig,[Enum]::Parse($modes,'Native')))
if($modeProperty.GetValue($draft).ToString() -ne 'Native'){throw 'UI confused old preferences with running state'}
$options.GetField('Limit',$flags).SetValue($draft,$true)
if($sampleConfig.LimitOriginal){throw 'Draft changed live cap'}
$writeOptions.Invoke($draft,@($sampleConfig))
if(!$sampleConfig.LimitOriginal -or $sampleConfig.PreferFlip -or $sampleConfig.PreferGeneration){throw 'Applying disabled switches failed'}
foreach($name in 'Flip','Fsr','FsrFlip','IntelFlip','FsrFlip','Flip','Native'){
    $next=[Enum]::Parse($modes,$name)
    $draft=$readOptions.Invoke($null,@($sampleConfig,$next))
    if($modeProperty.GetValue($draft) -ne $next){throw "Mode roundtrip failed: $name"}
    $old=$actualMode.GetValue($live)
    $request.Invoke($live,@($next,$false))
    if($actualMode.GetValue($live) -ne $old){throw 'UI changed mode before framework update'}
    $apply.Invoke($live,@())
    if($actualMode.GetValue($live) -ne $next){throw "Failed to switch to $name"}
    if($name -eq 'IntelFlip'){$type.GetField("intelCheck",$flags).GetValue($live).GetAwaiter().GetResult() | Out-Null}
    if($name -in 'FsrFlip','IntelFlip'){
        $type.GetField('showing',$flags).SetValue($live,$true)
        $request.Invoke($live,@($next,$false))
        $apply.Invoke($live,@())
        if(!$type.GetField('showing',$flags).GetValue($live)){throw 'Parameter change restarted output'}
        foreach($background in $true,$false){
            $pause.Invoke($live,@($background,[long]12345))
            if($type.GetField("Paused",$flags).GetValue($live) -ne $background -or $actualMode.GetValue($live) -ne $next){throw 'Focus switch lost output'}
        }
    }
}
$request.Invoke($live,@([Enum]::Parse($modes,'FsrFlip'),$true))
$apply.Invoke($live,@())
$request.Invoke($live,@([Enum]::Parse($modes,'FsrFlip'),$false))
$apply.Invoke($live,@())
if($type.GetField('trialRequested',$flags).GetValue($live)){throw 'Apply did not convert trial to persistent mode'}
$request.Invoke($live,@([Enum]::Parse($modes,'Native'),$false))
$apply.Invoke($live,@())
'PASS: draft, apply, mode switching, trial promotion and focus retention'
# Simulate a running native session at the framework boundary. Never call
# the native poller with the sentinel handles.
foreach($name in 'CudaFlip','DlssFlip'){
    $nv=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    $type.GetMethod('StartDlss',$flags).Invoke($nv,@([Enum]::Parse($modes,$name)))
    if($type.GetField('trialRequested',$flags).GetValue($nv) -or $type.GetField('combinedDeadline',$flags).GetValue($nv) -or $actualMode.GetValue($nv).ToString() -ne $name){throw "Unexpected timer on $name"}
    $nv.Dispose()
}
'PASS: no expiration on Streamline modes'
# Replay the RTX 5070 Laptop's 57 originals / 57 SDK attempts / 0 generated.
# Use only the managed state machine with sentinel native handles.
$emptyCheck=$type.GetMethod('CheckEmptyGeneration',$flags)
$empty=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
try{
    $type.GetField('AdapterName',$flags).SetValue($empty,'NVIDIA GeForce RTX 5070 Laptop GPU')
    $type.GetField('hasAdapter',$flags).SetValue($empty,$true)
    $type.GetProperty('Rtx',$flags).SetValue($empty,$true)
    $type.GetField('DlssActive',$flags).SetValue($empty,$true)
    $type.GetField('DlssXefg',$flags).SetValue($empty,$true)
    $active.SetValue($empty,$true)
    $type.GetField('session',$flags).SetValue($empty,[IntPtr]101)
    $type.GetField('engine',$flags).SetValue($empty,[IntPtr]102)
    $emptySaved=[Activator]::CreateInstance($settings.GetType())
    $emptySaved.PreferGeneration=$false
    $emptySaved.PreferStreamline=$true
    $emptySaved.DlssEngine='XeSS'
    $emptySample=@($true,$false,1000L,57L,57UL,0L)
    $type.GetField('stopSlow',$flags).SetValue($empty,$false)
    foreach($i in 1..6){
        if($emptyCheck.Invoke($empty,$emptySample)){throw 'Ignored protection opt-out'}
    }
    $pendingOutput=$type.GetProperty('PendingSettings',$flags)
    $pendingOutput.SetValue($empty,$readOptions.Invoke($null,@($emptySaved,[Enum]::Parse($modes,'CudaFlip'))))
    foreach($interrupt in @(
        @($false,$false,1000L,57L,57UL,0L), @($true,$true,1000L,57L,57UL,0L),
        @($true,$false,1000L,57L,0UL,0L), @($true,$false,1000L,57L,57UL,1L),
        @($true,$false,3100L,57L,57UL,0L), @($true,$false,1000L,4L,4UL,0L)
    )){
        foreach($i in 1..4){
            if($emptyCheck.Invoke($empty,$emptySample)){throw 'Premature zero-generation fallback'}
        }
        if($emptyCheck.Invoke($empty,$interrupt)){throw 'Counted protected or recovering input'}
    }
    foreach($i in 1..5){
        if($emptyCheck.Invoke($empty,$emptySample) -ne ($i -eq 5)){throw 'Wrong zero-generation timeout'}
    }
    if($type.GetMethod('FinishOutput',$flags).Invoke($empty,@($emptySaved)) -ne $false -or
       $pendingOutput.GetValue($empty) -or $emptySaved.PreferGeneration -or $emptySaved.DlssEngine.ToString() -ne 'XeSS' -or
       $actualMode.GetValue($empty).ToString() -ne 'Flip' -or $type.GetProperty('DlssError',$flags).GetValue($empty) -notmatch '请检查 NVIDIA App 帧生成覆盖'){
        throw 'Failed to retain Flip, settings or override advice on zero generation'
    }
}finally{
    $type.GetField('engine',$flags).SetValue($empty,[IntPtr]::Zero)
    $type.GetField('session',$flags).SetValue($empty,[IntPtr]::Zero)
    $empty.Dispose()
}
'PASS: RTX 5070 Laptop zero-generation timeout, interruptions, draft rejection and retained Flip'
foreach($backend in 'FsrFlip','IntelFlip','DlssFlip','CudaFlip'){
    $probe=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    $type.GetField('session',$flags).SetValue($probe,[IntPtr]101)
    $type.GetField('engine',$flags).SetValue($probe,[IntPtr]102)
    $active.SetValue($probe,$true)
    $intelActive.SetValue($probe,($backend -eq 'IntelFlip'))
    $type.GetField('DlssActive',$flags).SetValue($probe,($backend -in 'DlssFlip','CudaFlip'))
    $type.GetField('DlssXefg',$flags).SetValue($probe,($backend -eq 'CudaFlip'))
    $canBypass=$type.GetProperty('CanBypass',$flags)
    if($canBypass.GetValue($probe) -ne ($backend -ne 'DlssFlip')){throw "Unsafe plain-frame policy for $backend"}
    if($backend -eq 'DlssFlip'){
        $type.GetField('AdapterName',$flags).SetValue($probe,'GeForce RTX 5080')
        $request.Invoke($probe,@([Enum]::Parse($modes,'Flip'),$false))
        $apply.Invoke($probe,@())
        if(!$type.GetProperty('SessionFlip',$flags).GetValue($probe)){throw 'Lost plain Flip'}
        if($type.GetMethod('CanReuseNv',$flags).Invoke($probe,@($dlssMode))){throw 'Reused paused official DLSSG queue'}
        $type.GetMethod('ToggleOutput',$flags).Invoke($probe,@($false,$false))
        $type.GetField('session',$flags).SetValue($probe,[IntPtr]::Zero)
        $type.GetField('engine',$flags).SetValue($probe,[IntPtr]::Zero)
        $probe.Dispose()
        continue
    }
    foreach($name in 'Flip',$backend,'Flip',$backend){
        $request.Invoke($probe,@([Enum]::Parse($modes,$name),$false))
        $apply.Invoke($probe,@())
        if($actualMode.GetValue($probe).ToString() -ne $name -or
           $type.GetProperty('SessionFlip',$flags).GetValue($probe) -ne ($name -eq 'Flip') -or
           $type.GetField('session',$flags).GetValue($probe) -ne [IntPtr]101 -or
           $type.GetField('engine',$flags).GetValue($probe) -ne [IntPtr]102){throw "Lost session during $backend -> $name"}
    }
    $fallback=$type.GetMethod('FallBackToFlip',$flags)
    $type.GetField('trialRequested',$flags).SetValue($probe,$true)
    if($fallback.Invoke($probe,@([Type]::Missing))){throw 'Trial unexpectedly became persistent'}
    $type.GetField('trialRequested',$flags).SetValue($probe,$false)
    if(!$fallback.Invoke($probe,@([Type]::Missing)) -or !$type.GetProperty('SessionFlip',$flags).GetValue($probe)){
        throw 'Slow generation disabled Flip'
    }
    $type.GetField('engine',$flags).SetValue($probe,[IntPtr]::Zero)
    $type.GetField('session',$flags).SetValue($probe,[IntPtr]::Zero)
    $probe.Dispose()
}
'PASS: Flip remains active, official DLSSG requires a fresh proxy on resume'
$world=$type.GetMethod("UpdateGameplay",$flags)
$configure=$type.GetMethod('ConfigureGeneration',$flags)
$step=$type.GetMethod('BudgetTransition',$flags)
foreach($producerBound in $false,$true){
foreach($backend in 'FsrFlip','IntelFlip','CudaFlip','DlssFlip'){
    $probe=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    $active.SetValue($probe,$true)
    $intelActive.SetValue($probe,($backend -eq 'IntelFlip'))
    $type.GetField('DlssActive',$flags).SetValue($probe,($backend -in 'DlssFlip','CudaFlip'))
    $type.GetField('DlssXefg',$flags).SetValue($probe,($backend -eq 'CudaFlip'))
    $type.GetField('sessionCompat',$flags).SetValue($probe,$true)
    $world.Invoke($probe,@($true,$true,$false,$false))
    $cfg=[Activator]::CreateInstance($settings.GetType())
    if($cfg.AllowNrRelief -or $cfg.AllowDynamicRelief){throw 'Unexpected automatic resolution changes'}
    $configure.Invoke($probe,@($cfg))
    $control=$type.GetField('frameBudget',$flags).GetValue($probe)
    $observe=$control.GetType().GetMethod('Observe',$flags)
    for($i=1;$i -le 7;$i++){
        if($producerBound){
            $wait=if($backend -in 'CudaFlip','DlssFlip'){[double]840}else{$null}
            $observe.Invoke($control,@([long]($i*1000),[long]1000,$true,[long]8,[long]8,[long]16,0,0,98,[double]118,$canBypass.GetValue($probe),$false,$wait))
        }else{
            $observe.Invoke($control,@([long]($i*1000),[long]1000,$true,[long]20,[long]13,[long]26,7,7,99,[double]96,$canBypass.GetValue($probe),$false,$null))
        }
    }
    $plainMode=$type.GetProperty('PlainFrames',$flags)
    $type.GetField('afterEval',$flags).SetValue($probe,$true)
    $type.GetField('cameraReady',$flags).SetValue($probe,$true)
    $step.Invoke($probe,@([long]7000))
    if(!$plainMode.GetValue($probe) -or $actualMode.GetValue($probe).ToString() -ne $backend -or
       $type.GetField('afterEval',$flags).GetValue($probe) -or $type.GetField('cameraReady',$flags).GetValue($probe) -or
       $type.GetProperty('WantsStreamline',$flags).GetValue($probe) -or $type.GetProperty('WantsXeLL',$flags).GetValue($probe)){
        throw "Stale HUD, latency or engine in bypass: $backend"
    }
    $pause.Invoke($probe,@($true,[long]8000))
    $pause.Invoke($probe,@($false,[long]9000))
    if(!$plainMode.GetValue($probe)){throw "Focus resumed without fresh input: $backend"}
    $cfg.BalanceFsrQueue=$false
    $configure.Invoke($probe,@($cfg))
    if($plainMode.GetValue($probe) -or !$type.GetField('resetInput',$flags).GetValue($probe) -or
       $actualMode.GetValue($probe).ToString() -ne $backend){throw "Protection opt-out: $backend"}
    $probe.Dispose()
}
}
'PASS: queue and producer bypass, fresh inputs, focus, manual opt-out and proxy restrictions'
$track=$type.GetMethod('TrackDeficit',$flags)
$behind=$type.GetProperty('GenerationBehind',$flags)
$clock=[Environment]::TickCount64
foreach($case in @(@(-3000,120,$false),@(-2000,89,$false),@(-1000,90,$true),@(0,91,$false))){
    $track.Invoke($instance,@([long]($clock+$case[0]),[long]60,[long]$case[1]))
    if($behind.GetValue($instance) -ne $case[2]){throw 'GPU warning gate mismatch'}
}
'PASS: GPU warning requires two windows at or below 1.5x and clears on recovery'
$slow=$type.GetMethod("SlowGeneration",$flags)
$plain=$type.GetProperty("PlainFrames",$flags)
$waiting=$type.GetProperty("WaitingForWorld",$flags)
if($settings.StopSlowGeneration){throw 'Slow shutdown must default to off'}
foreach($name in 'Fsr','FsrFlip','IntelFlip'){
    $request.Invoke($live,@([Enum]::Parse($modes,$name),$false))
    $apply.Invoke($live,@())
    foreach($state in @(@($false,$false),@($false,$true),@($true,$false),@($true,$true),@($false,$false),@($true,$true))){
        $world.Invoke($live,@($state[0],$state[1],$false,$false))
        $menu=!($state[0] -and $state[1])
        if($plain.GetValue($live) -ne $menu -or $waiting.GetValue($live) -ne $menu -or $actualMode.GetValue($live).ToString() -ne $name){throw "Menu gate failed $name"}
        for($n=0;$n -lt 5;$n++){if($slow.Invoke($live,@($true))){throw 'Unexpected automatic shutdown'}}
    }
    $world.Invoke($live,@($true,$false,$false,$true))
    if($plain.GetValue($live)){throw "GPose interrupted $name"}
    $world.Invoke($live,@($false,$false,$false,$true))
    if(!$plain.GetValue($live)){throw "GPose retained generation after logout"}
    $world.Invoke($live,@($true,$false,$false,$true))
    if(!$plain.GetValue($live)){throw "GPose enabled generation in menu"}
    $world.Invoke($live,@($true,$true,$true,$false))
    if($slow.Invoke($live,@($true)) -or $slow.Invoke($live,@($false)) -or $slow.Invoke($live,@($true)) -or !$slow.Invoke($live,@($true))){throw 'Optional slow shutdown threshold'}
    $world.Invoke($live,@($false,$false,$true,$false))
    if($slow.Invoke($live,@($true))){throw 'Menu contributed a slow window'}
}
$request.Invoke($live,@([Enum]::Parse($modes,'Native'),$false))
$apply.Invoke($live,@())
'PASS: title/character select, world entry, logout, slow shutdown opt-in'
$savedMode=$options.GetMethod("SavedMode",$static)
$pref=[Activator]::CreateInstance($settings.GetType())
$pref.UseAutomaticOutput=$true
$pref.ShowPerformance=$false
$pref.CompactPerformance=$true
$pref.ForceXeSS=$true
$pref.FsrUpscaling=$true
$pref.LockResolution=$false
$pref.LimitOriginal=$true
$pref.AdaptiveOutput=$true
$pref.ProtectHud=$false
$pref.FsrUi=-1
$fsrFlip=[Enum]::Parse($modes,'FsrFlip')
$legacy=$readOptions.Invoke($null,@($pref,$fsrFlip))
if($options.GetField('FsrUi',$flags).GetValue($legacy) -ne 3){throw 'Lost old UI opt-out'}
foreach($choice in 0,1,2,3){
    $pref.FsrUi=$choice
    $draft=$readOptions.Invoke($null,@($pref,$fsrFlip))
    $pref.FsrUi=-1
    $writeOptions.Invoke($draft,@($pref))
    if($pref.FsrUi -ne $choice -or $pref.ProtectHud){throw 'FSR UI mode changed XeFG preference'}
}
'PASS: FSR auto, dual input, separate and full interpolation preserve XeFG preference'
$pref.FsrUi=1
$pref.StopSlowGeneration=$true
$pref.Cadence=[Enum]::Parse($cadences,'Smooth')
if($pref.XeFgMultiplier -ne 2){throw 'XeFG must default to stock'}
$xeProbe=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
$xeRoute=$type.GetProperty('WantsXeMfg',$flags)
$pref.XeFgMultiplier=9
$type.GetMethod('ConfigureGeneration',$flags).Invoke($xeProbe,@($pref))
if($xeRoute.GetValue($xeProbe)){throw 'XeMFG selected on unknown GPU'}
$type.GetProperty('Radeon',$flags).SetValue($xeProbe,$true)
if(!$xeRoute.GetValue($xeProbe) -or $type.GetField('requestedXe',$flags).GetValue($xeProbe) -ne 4){throw 'AMD XeMFG route or clamp'}
$pref.XeFgMultiplier=0
$type.GetMethod('ConfigureGeneration',$flags).Invoke($xeProbe,@($pref))
if($type.GetField('requestedXe',$flags).GetValue($xeProbe) -ne 0 -or !$xeRoute.GetValue($xeProbe)){throw 'AMD XeMFG adaptive route'}
$type.GetField('XeFallback',$flags).SetValue($xeProbe,'failed')
if($xeRoute.GetValue($xeProbe)){throw 'XeMFG retry loop'}
$type.GetField('XeFallback',$flags).SetValue($xeProbe,'')
$pref.XeFgMultiplier=2
$type.GetMethod('ConfigureGeneration',$flags).Invoke($xeProbe,@($pref))
if($xeRoute.GetValue($xeProbe)){throw 'Stock XeFG route lost'}
'PASS: Radeon XeMFG opt-in, multiplier bounds, stock route and retry guard'
$resolveTarget=$options.GetMethod('ResolveTarget',$static)
$pref.AdaptiveOutput=$true
$pref.OutputTarget=100
if($resolveTarget.Invoke($null,@($pref,60)) -ne 100){throw 'Adaptive target lost'}
$pref.AdaptiveOutput=$false
if($resolveTarget.Invoke($null,@($pref,60)) -ne 60){throw 'Vertical target 60 Hz'}
if($resolveTarget.Invoke($null,@($pref,144)) -ne 144){throw 'Vertical target refresh rate'}
$pref.AdaptiveOutput=$true
'PASS: adaptive and vertical refresh targets'
$pref.XeFgMultiplier=3
$pref.FgMultiplier=4
$pref.FgMultiplier=0
$type.GetMethod('ConfigureGeneration',$flags).Invoke($xeProbe,@($pref))
if($type.GetField('requestedMultiplier',$flags).GetValue($xeProbe) -ne 0){throw 'Streamline adaptive multiplier'}
$pref.FgMultiplier=4
$pref.CudaFlow=3
$gpuProbe=$ctor.Invoke(@($emptyRoot.FullName,[Action[string]]{param($line)}))
$type.GetField('hasAdapter',$flags).SetValue($gpuProbe,$true)
$type.GetProperty('Rtx',$flags).SetValue($gpuProbe,$true)
$routeEngine=$type.GetMethod('RouteEngine',$flags)
foreach($rtx in $false,$true){
    $type.GetProperty('Rtx',$flags).SetValue($gpuProbe,$rtx)
    $expected=if($rtx){'FsrFlip','CudaFlip','DlssFlip'}else{'FsrFlip','IntelFlip'}
    for($index=0;$index -lt $expected.Count;$index++){
        $draft=$readOptions.Invoke($null,@($pref,[Enum]::Parse($modes,'FsrFlip')))
        $options.GetMethod('SelectEngine',$flags).Invoke($draft,@($index,$rtx))
        if($modeProperty.GetValue($draft).ToString() -ne $expected[$index] -or $options.GetProperty('EngineIndex',$flags).GetValue($draft) -ne $index){throw 'Engine selection mismatch'}
    }
    foreach($old in 'IntelFlip','CudaFlip','DlssFlip'){
        $mapped=$routeEngine.Invoke($gpuProbe,@([Enum]::Parse($modes,$old))).ToString()
        $wanted=if($old -eq 'DlssFlip'){if($rtx){'DlssFlip'}else{'FsrFlip'}}else{$expected[1]}
        if($mapped -ne $wanted){throw "Old engine selection $old -> $mapped"}
    }
}
'PASS: RTX and Radeon engine menus, commands and saved engine routing'
foreach($card in 'GeForce RTX 4070 Ti','GeForce RTX 5070 Ti Laptop GPU'){
    $type.GetField('AdapterName',$flags).SetValue($gpuProbe,$card)
    $is40=$card.Contains('4070')
    $base=$type.GetProperty('PrimaryFg',$flags).GetValue($gpuProbe)
    $cuda=$type.GetMethod('Installer',$flags).Invoke($gpuProbe,@($true))
    if([object]::ReferenceEquals($base,$cuda) -ne $is40){throw "Unexpected runtime split $card"}
    foreach($factor in 2,4,3,2){
        $pref.FgMultiplier=$factor
        $type.GetMethod('ConfigureGeneration',$flags).Invoke($gpuProbe,@($pref))
        foreach($m in 'DlssFlip','CudaFlip'){
            $want=$type.GetMethod('WantsCompat',$flags).Invoke($gpuProbe,@([Enum]::Parse($modes,$m)))
            if($want -ne ($is40 -or $m -eq 'CudaFlip')){throw "GPU backend mismatch $card $m"}
        }
        if($type.GetField('requestedMultiplier',$flags).GetValue($gpuProbe) -ne $factor){throw 'Unexpected multiplier clamp'}
        if(!$is40){continue}
        $type.GetField('sessionCompat',$flags).SetValue($gpuProbe,$true)
        $type.GetField('DlssActive',$flags).SetValue($gpuProbe,$true)
        if(!$type.GetMethod('CanReuseNv',$flags).Invoke($gpuProbe,@($dlssMode))){throw "Multiplier $factor would restart the host"}
    }
}
'PASS: RTX 40 fixed backend across 2/4/3/2 and RTX 50 official/CUDA separation'
foreach($name in 'Native','Flip','Fsr','FsrFlip','IntelFlip','DlssFlip','CudaFlip'){
    $wanted=[Enum]::Parse($modes,$name)
    $draft=$readOptions.Invoke($null,@($pref,$wanted))
    $writeOptions.Invoke($draft,@($pref))
    $json=[Text.Json.JsonSerializer]::Serialize($pref,$pref.GetType(),[Text.Json.JsonSerializerOptions]::Default)
    $copy=[Text.Json.JsonSerializer]::Deserialize($json,$pref.GetType(),[Text.Json.JsonSerializerOptions]::Default)
    if($copy.UseAutomaticOutput -or $savedMode.Invoke($null,@($copy)) -ne $wanted){throw "Restart lost $name"}
    foreach($key in 'ShowPerformance','CompactPerformance','ForceXeSS','FsrUpscaling','LockResolution','AdaptiveOutput','LimitOriginal','ProtectHud','FsrUi','StopSlowGeneration','Cadence','PreferIntel','PreferFlip','PreferGeneration','PreferStreamline','DlssEngine','FgMultiplier','XeFgMultiplier','CudaFlow'){
        if($copy.$key -ne $pref.$key){throw "Restart lost $key"}
    }
    $probe=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    if($type.GetMethod('SettingsMode',$flags).Invoke($probe,@($copy)) -ne $wanted){throw "Restart UI lost $name"}
    if(!$copy.PreferFlip){
        $type.GetMethod('AutoFlip',$flags).Invoke($probe,@($copy,$false))
        $apply.Invoke($probe,@())
        if($actualMode.GetValue($probe) -ne $wanted){throw "Standalone restart lost $name"}
    }
    $probe.Dispose()
}
'PASS: restart restores seven output modes, engine, schedule, limits, HUD and quality switches'
$pin=[Activator]::CreateInstance($settings.GetType())
$restoreFlip=$options.GetMethod('RestoreFlipPreference',$static)
$panel=$options.GetMethod('Panel',$static)
$resolveCommand=$options.GetMethod('Command',$static)
$pin.PreferFlip=$false
$restoreFlip.Invoke($null,@($pin))
if(!$pin.PreferFlip){throw 'Old Native snapshot suppressed persistent Flip'}
foreach($name in 'Native','Flip','Fsr','FsrFlip','IntelFlip','CudaFlip','DlssFlip'){
    $mode=[Enum]::Parse($modes,$name)
    $draft=$panel.Invoke($null,@($pin,$mode))
    if(!$options.GetField('Flip',$flags).GetValue($draft)){throw "Transient $name cleared Flip in panel"}
    if($resolveCommand.Invoke($null,@('off',$pin,$mode)).ToString() -ne 'Flip'){throw "off lost Flip from $name"}
}
foreach($case in @(@('fg','Flip','FsrFlip'),@('fg','FsrFlip','Flip'),@('flip','Flip','Flip'),@('combo','CudaFlip','Flip'),@('xefg','IntelFlip','Flip'))){
    $result=$resolveCommand.Invoke($null,@($case[0],$pin,[Enum]::Parse($modes,$case[1])))
    if($result.ToString() -ne $case[2]){throw "Wrong command route $case"}
}
$compatMode=$options.GetMethod('WithFsrCompatibility',$flags)
$standalone=[Enum]::Parse($modes,'Fsr')
foreach($name in 'FsrFlip','IntelFlip','CudaFlip','DlssFlip'){
    $choice=[Enum]::Parse($modes,$name)
    $saved=[Activator]::CreateInstance($settings.GetType())
    $saved.FgMultiplier=4
    $saved.XeFgMultiplier=3
    $saved.ForceXeSS=$true
    $initial=$readOptions.Invoke($null,@($saved,$choice))
    $writeOptions.Invoke($initial,@($saved))
    $compatDraft=$compatMode.Invoke($initial,@($true))
    if($modeProperty.GetValue($compatDraft) -ne $standalone -or
       $resolveCommand.Invoke($null,@('compat',$saved,$choice)) -ne $standalone -or
       $savedMode.Invoke($null,@($saved)) -ne $choice){throw "FSR compatibility draft changed saved $name"}
    $writeOptions.Invoke($compatDraft,@($saved))
    $json=[Text.Json.JsonSerializer]::Serialize($saved,$saved.GetType(),[Text.Json.JsonSerializerOptions]::Default)
    $saved=[Text.Json.JsonSerializer]::Deserialize($json,$saved.GetType(),[Text.Json.JsonSerializerOptions]::Default)
    $restoreFlip.Invoke($null,@($saved))
    if($saved.PreferFlip -or $saved.UseAutomaticOutput -or $savedMode.Invoke($null,@($saved)) -ne $standalone){
        throw "FSR compatibility lost on reload from $name"
    }
    $restored=$compatMode.Invoke($panel.Invoke($null,@($saved,$standalone)),@($false))
    if($modeProperty.GetValue($restored) -ne $choice -or
       $resolveCommand.Invoke($null,@('compat off',$saved,$standalone)) -ne $choice){
        throw "FSR compatibility lost previous $name"
    }
    foreach($case in @(@('off','Fsr','Native'),@('combo','Fsr','Native'),@('on','Native','Fsr'),
                       @('compat off','Native','Flip'),@('filters','Fsr','Native'),@('filters off','Native','Flip'))){
        $route=$resolveCommand.Invoke($null,@($case[0],$saved,[Enum]::Parse($modes,$case[1])))
        if($route.ToString() -ne $case[2]){throw "FSR compatibility route $case"}
    }
    $writeOptions.Invoke($restored,@($saved))
    $restoreFlip.Invoke($null,@($saved))
    if(!$saved.PreferFlip -or !$saved.ForceXeSS -or $saved.FgMultiplier -ne 4 -or $saved.XeFgMultiplier -ne 3 -or
       $savedMode.Invoke($null,@($saved)) -ne $choice){throw "FSR compatibility lost $name preferences"}
}
$fromFlip=$compatMode.Invoke($readOptions.Invoke($null,@($pin,[Enum]::Parse($modes,'Flip'))),@($true))
if($modeProperty.GetValue($fromFlip) -ne $standalone){throw 'FSR compatibility needs a second click to start'}
'PASS: FSR compatibility one-step activation, restart, pause, legacy macros and four engine round trips'
$compatProbe=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
try{
    $compatConfig=[Activator]::CreateInstance($settings.GetType())
    $compatConfig.PreferStreamline=$true
    $compatConfig.PreferFlip=$true
    $compatConfig.FgMultiplier=4
    $finishCompat=$type.GetMethod('FinishOutput',$flags)
    $compatDraft=$readOptions.Invoke($null,@($compatConfig,$standalone))
    $type.GetMethod('StageOutput',$flags).Invoke($compatProbe,@($compatDraft,$compatConfig))
    $apply.Invoke($compatProbe,@())
    if($actualMode.GetValue($compatProbe) -ne $standalone -or
       $null -ne $finishCompat.Invoke($compatProbe,@($compatConfig)) -or !$compatConfig.PreferFlip){
        throw 'FSR compatibility did not wait for its first generated frame'
    }
    # Simulate the first extra Present reported by the standalone FSR bridge.
    $type.GetField('total',$flags).SetValue($compatProbe,1)
    if(!$finishCompat.Invoke($compatProbe,@($compatConfig)) -or !$compatConfig.DisableFlipForDiagnostics -or
       $compatConfig.PreferFlip -or !$compatConfig.PreferGeneration -or !$compatConfig.PreferStreamline -or
       $compatConfig.FgMultiplier -ne 4){throw 'FSR compatibility commit lost the saved engine or Flip opt-out'}
    'PASS: FSR compatibility applies only after a standalone generated frame'
}finally{$compatProbe.Dispose()}
$pin.DisableFlipForDiagnostics=$true
$pin.UseAutomaticOutput=$true
$restoreFlip.Invoke($null,@($pin))
if($pin.PreferFlip -or $pin.UseAutomaticOutput){throw 'Ignored diagnostic opt-out'}
$native=[Enum]::Parse($modes,'Native')
if($resolveCommand.Invoke($null,@('fg',$pin,$native)).ToString() -ne 'Fsr'){throw 'Opt-out did not preserve standalone FSR'}
$recovery=$type.GetMethod('CanRecoverFlip',$flags)
$retryProbe=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
try{
    $type.GetField('autoFlipDone',$flags).SetValue($retryProbe,$true)
    if($recovery.Invoke($retryProbe,@($pin,[long]70000))){throw 'Retried after opt-out'}
    $pin.DisableFlipForDiagnostics=$false
    $restoreFlip.Invoke($null,@($pin))
    if(!$recovery.Invoke($retryProbe,@($pin,[long]70000))){throw 'Did not rearm after output loss'}
    $type.GetField('recoveryAttempts',$flags).SetValue($retryProbe,3)
    if($recovery.Invoke($retryProbe,@($pin,[long]71000))){throw 'Recovery retry storm'}
    if(!$recovery.Invoke($retryProbe,@($pin,[long]130000))){throw 'Recovery did not resume after cooldown'}
    $colorName=$type.GetMethod('ColorName',$static)
    foreach($case in @(@(28,0,'8 位 SDR'),@(24,0,'10 位 SDR'),@(24,12,'HDR10'),@(10,1,'scRGB'))){
        if(!$colorName.Invoke($null,@([uint32]$case[0],[uint32]$case[1])).StartsWith($case[2])){throw "Invalid color label $case"}
    }
    # #5. Lightwarden reports the original RGBA8 descriptor to the game
    # while presenting a 10-bit SDR buffer. Preserve both in the report.
    $colorType=$type.GetNestedType('ColorInfo',[Reflection.BindingFlags]::NonPublic)
    $info=[Activator]::CreateInstance($colorType)
    $info.Reported=28;$info.Actual=24;$info.Width=1920;$info.Height=1080;$info.Samples=1
    $recordColor=$type.GetMethod('RecordColor',$flags)
    $recordColor.Invoke($retryProbe,@($info,0,0))
    if($type.GetField('ColorReport',$flags).GetValue($retryProbe) -notmatch 'RGBA8.*RGB10A2.*1920×1080.*10 位 SDR' -or
        !$type.GetField('SawRgb10',$flags).GetValue($retryProbe)){throw 'Lost actual RGB10 SDR format'}
    $info.Actual=28
    $recordColor.Invoke($retryProbe,@($info,0,0))
    if($type.GetProperty('WideColor',$flags).GetValue($retryProbe) -or
        $type.GetField('SawRgb10',$flags).GetValue($retryProbe)){throw 'Stale RGB10 state after returning to SDR8'}
    $hdr=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    try{
        $fallback=$type.GetMethod('TryScRgbFallback',$flags)
        $hdrInfo=[Activator]::CreateInstance($colorType)
        $hdrInfo.Actual=10
        $hdrInfo.Space=1
        $hdrInfo.Samples=1
        $type.GetField('Combined',$flags).SetValue($hdr,$true)
        $type.GetField('IntelActive',$flags).SetValue($hdr,$true)
        $type.GetField('trialRequested',$flags).SetValue($hdr,$true)
        if($fallback.Invoke($hdr,@(-4104,$hdrInfo))){throw 'scRGB overrode trial'}
        $type.GetField('trialRequested',$flags).SetValue($hdr,$false)
        if($fallback.Invoke($hdr,@(-4103,$hdrInfo)) -or $fallback.Invoke($hdr,@(-4104,$info)) -or
           !$fallback.Invoke($hdr,@(-4104,$hdrInfo)) -or $fallback.Invoke($hdr,@(-4104,$hdrInfo)) -or
           $type.GetProperty('SelectedMode',$flags).GetValue($hdr).ToString() -ne 'FsrFlip'){
            throw 'Expected one scRGB fallback for an incompatible backend only'
        }
        'PASS: scRGB fallback to FSR Flip, trial and duplicate suppression'
    }finally{$hdr.Dispose()}
    $resize=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    try{
        $stopColor=$type.GetMethod('StopColorOutput',$flags)
        $blocked=$type.GetField('flipBlocked',$flags)
        $pending=$type.GetField('pendingMode',$flags)
        foreach($attempt in 1..4){
            $type.GetField('Combined',$flags).SetValue($resize,$true)
            $type.GetField('IntelActive',$flags).SetValue($resize,$true)
            $stopColor.Invoke($resize,@(-4109))
            if($blocked.GetValue($resize)){throw 'Resize mismatch latched Flip'}
            if($attempt -le 3){
                if($pending.GetValue($resize).ToString() -ne 'IntelFlip' -or $type.GetField('resizeAfter',$flags).GetValue($resize) -eq 0){throw 'Resize lost output mode'}
            }elseif($null -ne $pending.GetValue($resize)){throw 'Unbounded resize retry'}
            $pending.SetValue($resize,$null)
        }
        $stopColor.Invoke($resize,@(-4110))
        if(!$blocked.GetValue($resize)){throw 'Unsupported device kept retrying'}
        'PASS: transient window mismatch, retained mode, retry limit and hard failure'
    }finally{$resize.Dispose()}
    $memory=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    try{
        $flipField=$type.GetField('Flip',$flags)
        $flipField.SetValue($memory,$true)
        $stopColor.Invoke($memory,@(-4109))
        if($flipField.GetValue($memory) -or $blocked.GetValue($memory) -or
           $pending.GetValue($memory).ToString() -ne 'Flip' -or $type.GetField('resizeAfter',$flags).GetValue($memory) -eq 0){
            throw 'Plain Flip mismatch did not clear Flip and queue a retry'
        }
        'PASS: plain Flip resize before session creation'
        $pending.SetValue($memory,$null)
        $type.GetField('resizeAfter',$flags).SetValue($memory,[long]0)
        $type.GetField('autoFlipDone',$flags).SetValue($memory,$true)
        $fault=$type.GetField('budgetFault',$flags)
        $checkBudget=$type.GetMethod('CheckBudget',$flags)
        $type.GetField('Combined',$flags).SetValue($memory,$true)
        $fault.SetValue($memory,1)
        $checkBudget.Invoke($memory,@($null,[uint32]0,$false,[uint32]0,$false))
        if($blocked.GetValue($memory) -or !$recovery.Invoke($memory,@($pin,[long]70000))){throw 'FG VRAM fault blocked fallback'}
        $flipField.SetValue($memory,$true)
        $fault.SetValue($memory,1)
        $checkBudget.Invoke($memory,@($null,[uint32]0,$false,[uint32]0,$false))
        if($flipField.GetValue($memory) -or !$blocked.GetValue($memory) -or $recovery.Invoke($memory,@($pin,[long]140000)) -or
           $type.GetField('FlipStatus',$flags).GetValue($memory) -notmatch '显存.*Flip'){throw 'Plain Flip VRAM fault retried or lost reason'}
        $type.GetMethod('RequestMode',$flags).Invoke($memory,@([Enum]::Parse($modes,'Flip'),$false))
        if($blocked.GetValue($memory) -or $pending.GetValue($memory).ToString() -ne 'Flip'){throw 'Manual Flip retry blocked after VRAM fault'}
        'PASS: VRAM fault allows FG fallback, blocks repeated plain Flip and allows manual retry'
    }finally{$memory.Dispose()}
    foreach($scenario in 'working','draft','startup','retry','trial','switch'){
        $memory=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
        try{
            foreach($field in 'Combined','DlssActive','DlssXefg'){$type.GetField($field,$flags).SetValue($memory,$true)}
            $type.GetField('confirmedGeneration',$flags).SetValue($memory,($scenario -ne 'startup'))
            $type.GetField('memoryRetried',$flags).SetValue($memory,($scenario -eq 'retry'))
            $type.GetField('trialRequested',$flags).SetValue($memory,($scenario -eq 'trial'))
            if($scenario -eq 'switch'){$pending.SetValue($memory,[Enum]::Parse($modes,'Native'))}
            if($scenario -eq 'draft'){
                $property=$type.GetProperty('PendingSettings',$flags)
                $property.SetValue($memory,[Activator]::CreateInstance([Nullable]::GetUnderlyingType($property.PropertyType)))
            }
            $type.GetMethod('StopForMemory',$flags).Invoke($memory,@())
            $intent=$type.GetField('memoryResume',$flags)
            if($scenario -eq 'working'){
                if($intent.GetValue($memory).ToString() -ne 'CudaFlip'){throw 'Lost confirmed CUDA session on budget stop'}
                $type.GetMethod('RequestMode',$flags).Invoke($memory,@([Enum]::Parse($modes,'Flip'),$false))
            }
            if($null -ne $intent.GetValue($memory)){throw "Automatic memory recovery overrode $scenario"}
        }finally{$memory.Dispose()}
    }
    'PASS: #13 VRAM preserves working CUDA only, respects cancel, draft, trial, switch and one retry'
    $outputError=$type.GetMethod('ColorError',$static)
    foreach($code in -4108,-4109,-4110){
        $reason=$outputError.Invoke($null,@($code))
        if(!$reason -or $reason -match '3840'){throw "Bad output limit message $code"}
    }
    'PASS: output size, window mismatch and unsupported device messages'
    $legacy=$type.GetMethod('LegacyColorError',$static)
    foreach($case in @(@(28,1,0),@(24,1,-4107),@(10,1,-4107),@(28,4,-4101))){
        if($legacy.Invoke($null,@([uint32]$case[0],[uint32]$case[1])) -ne $case[2]){throw "Legacy color gate $case"}
    }
    $type.GetField('Flip',$flags).SetValue($retryProbe,$true)
    $type.GetMethod('StopColorOutput',$flags).Invoke($retryProbe,@(-4107))
    if($recovery.Invoke($retryProbe,@($pin,[long]200000)) -or
        $type.GetField('FlipStatus',$flags).GetValue($retryProbe) -notmatch '更新'){throw 'Legacy bridge retry or missing update instructions'}
    $type.GetMethod('RequestMode',$flags).Invoke($retryProbe,@([Enum]::Parse($modes,'Flip'),$false))
    if($type.GetField('flipBlocked',$flags).GetValue($retryProbe)){throw 'Manual retry blocked with legacy bridge'}
    $type.GetField('pendingMode',$flags).SetValue($retryProbe,$null)
    'PASS: Lightwarden RGB10 SDR, legacy bridge rejection and manual retry'
    $type.GetField('Flip',$flags).SetValue($retryProbe,$true)
    $type.GetMethod('StopColorOutput',$flags).Invoke($retryProbe,@(-4101))
    if($recovery.Invoke($retryProbe,@($pin,[long]200000)) -or $type.GetField('Flip',$flags).GetValue($retryProbe) -or
        $type.GetField('FlipStatus',$flags).GetValue($retryProbe) -notmatch '单采样'){
        throw 'Unsupported color retried after cooldown or lost the reason'
    }
    $type.GetMethod('RequestMode',$flags).Invoke($retryProbe,@([Enum]::Parse($modes,'Flip'),$false))
    if($type.GetField('flipBlocked',$flags).GetValue($retryProbe)){throw 'Explicit retry did not clear color failure'}
    $type.GetField('pendingMode',$flags).SetValue($retryProbe,$null)
    $pin.Rgb10=1
    $draft=$panel.Invoke($null,@($pin,[Enum]::Parse($modes,'Flip')))
    if($draft.Rgb10 -ne 1){throw 'SDR override not restored'}
    $draft.Rgb10=2
    $options.GetMethod('Write',$flags).Invoke($draft,@($pin))
    if($pin.Rgb10 -ne 2){throw 'HDR10 override not saved'}
    $pin.Rgb10=0
    'PASS: HDR / SDR labels, persistent rejection and explicit output retry'
    $type.GetField('flipBlocked',$flags).SetValue($retryProbe,$true)
    if($recovery.Invoke($retryProbe,@($pin,[long]140000))){throw 'Crash guard ignored'}
}finally{$retryProbe.Dispose()}
'PASS: persistent Flip, transient modes, commands, diagnostics, bounded recovery and crash guard'
# A transient output loss retries the running FG engine once, then plain Flip.
$comboFail=$type.GetMethod('ComboFail',$flags)
$recoveryMode=$type.GetMethod('RecoveryMode',$flags)
$recoveryStarted=$type.GetMethod('RecoveryStarted',$flags)
$g=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
try{
    function LoseOutput([bool]$transient,[bool]$trial=$false){
        $type.GetField('Combined',$flags).SetValue($g,$true)
        $type.GetField('trialRequested',$flags).SetValue($g,$trial)
        [void]$comboFail.Invoke($g,@('lost',$transient))
        $type.GetField('trialRequested',$flags).SetValue($g,$false)
    }
    function NextMode([long]$now){$recoveryMode.Invoke($g,@($now)).ToString()}
    if((NextMode 1000) -ne 'Flip'){throw 'Recovery invented a generation mode'}
    LoseOutput $false
    if((NextMode 1000) -ne 'Flip'){throw 'Retried FG after a permanent failure'}
    LoseOutput $true $true
    if((NextMode 1000) -ne 'Flip'){throw 'Retried an expired trial'}
    LoseOutput $true
    if((NextMode 1000) -ne 'FsrFlip'){throw 'Lost FG after a transient failure'}
    $recoveryStarted.Invoke($g,@([Enum]::Parse($modes,'FsrFlip'),1000L))
    LoseOutput $true
    if((NextMode 2000) -ne 'Flip' -or (NextMode 600999) -ne 'Flip'){throw 'Unbounded FG recovery'}
    if((NextMode 601000) -ne 'FsrFlip'){throw 'FG recovery did not rearm'}
    $request.Invoke($g,@([Enum]::Parse($modes,'Flip'),$false))
    if((NextMode 700000) -ne 'Flip'){throw 'Recovery overrode a manual choice'}
    if($type.GetField('recoveryAttempts',$flags).GetValue($g) -ne 1){throw 'FG recovery bypassed the attempt limit'}
}finally{$g.Dispose()}
'PASS: transient output loss retries FG once, permanent failures, trials and manual choices do not'
# #19. Without a pre-UI image Streamline can only wait. Fall back at runtime.
$missingBase=$type.GetMethod('CheckMissingBase',$flags)
$fallbackNote=$type.GetProperty('FallbackNote',$flags)
$fsrUiValue=$type.GetProperty('FsrUi',$flags)
$separate=$type.GetProperty('SeparateHud',$flags)
foreach($case in 'new','working','noFsr','intel'){
    $root=if($case -eq 'noFsr'){$emptyRoot.FullName}else{[string]$fixture}
    $g=$ctor.Invoke(@([string]$root,[Action[string]]{param($line)}))
    try{
        $type.GetField('session',$flags).SetValue($g,[IntPtr]101)
        $type.GetField('engine',$flags).SetValue($g,[IntPtr]102)
        $active.SetValue($g,$true)
        $type.GetField('IntelActive',$flags).SetValue($g,($case -eq 'intel'))
        foreach($name in 'DlssActive','DlssXefg'){$type.GetField($name,$flags).SetValue($g,($case -ne 'intel'))}
        $type.GetField('confirmedGeneration',$flags).SetValue($g,($case -eq 'working'))
        $limit=if($case -eq 'working'){30}else{10}
        foreach($interrupt in @(
            @($false,1000L,60,0,0L),@($true,3000L,60,0,0L),@($true,1000L,4,0,0L),@($true,1000L,60,1,0L),@($true,1000L,60,0,30L)
        )){
            for($i=1;$i -lt $limit;$i++){
                if($missingBase.Invoke($g,@($true,1000L,60,0,0L)) -or $fallbackNote.GetValue($g)){throw "Premature base fallback $case"}
            }
            if($missingBase.Invoke($g,$interrupt)){throw 'Counted a paused, slow or healthy window'}
        }
        $stopped=$false
        for($i=1;$i -le $limit;$i++){$stopped=$missingBase.Invoke($g,@($true,1000L,60,0,0L))}
        if($stopped -ne ($case -ne 'intel')){throw "Wrong base fallback result $case"}
        switch($case){
            'noFsr'{
                if($actualMode.GetValue($g).ToString() -ne 'Flip' -or $fallbackNote.GetValue($g) -or
                   $type.GetProperty('DlssError',$flags).GetValue($g) -notmatch '底图.*Flip'){throw 'Did not retain Flip without the FSR runtime'}
            }
            'intel'{
                if($actualMode.GetValue($g).ToString() -ne 'IntelFlip' -or $separate.GetValue($g) -or !$fallbackNote.GetValue($g)){throw 'XeFG did not use the whole frame'}
            }
            default{
                if($pending.GetValue($g).ToString() -ne 'FsrFlip' -or $fsrUiValue.GetValue($g) -ne 3 -or $fallbackNote.GetValue($g) -notmatch 'FSR FG'){throw 'Did not switch to whole-frame FSR FG'}
            }
        }
        $request.Invoke($g,@([Enum]::Parse($modes,'Flip'),$false))
        if($fallbackNote.GetValue($g) -or $fsrUiValue.GetValue($g) -ne 0 -or
           !$type.GetField('protectHud',$flags).GetValue($g)){throw "Fallback leaked into the saved UI choice $case"}
    }finally{
        $type.GetField('engine',$flags).SetValue($g,[IntPtr]::Zero)
        $type.GetField('session',$flags).SetValue($g,[IntPtr]::Zero)
        $g.Dispose()
    }
}
'PASS: #19 missing UI base falls back to whole-frame FSR FG, XeFG or Flip and restores the saved choice'
$forced=$asm.GetType('FramePerfect.DlssController',$true).GetMethod('ForcedFullSize',$static)
$full=[ValueTuple[uint32,uint32]]::new(2560,1600)
$scaled=[ValueTuple[uint32,uint32]]::new(1707,1067)
foreach($case in @(@(3,2,$full,$true),@(5,0,$full,$true),@(3,5,$full,$false),@(1,5,$full,$false),@(3,2,$scaled,$false),@(3,2,[ValueTuple[uint32,uint32]]::new(0,0),$false))){
    if($forced.Invoke($null,@([byte]$case[0],[int]$case[1],$case[2],$full)) -ne $case[3]){throw "Wrong driver ratio override $case"}
}
'PASS: #5 #16 forced DLSS ratio, game-selected DLAA and scaled modes'
$scaleConfig=[Activator]::CreateInstance($asm.GetType('FramePerfect.Configuration',$true))
$controllerType=$asm.GetType('FramePerfect.DlssController',$true)
$scaleProbe=[Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($controllerType)
$controllerType.GetField('config',$flags).SetValue($scaleProbe,$scaleConfig)
$lockedMode=$controllerType.GetProperty('LockedMode',$flags)
$ratioFor=$asm.GetType('FramePerfect.PresetScale',$true).GetMethod('RatioFor',$static)
$scaleConfig.Enabled=$scaleConfig.LockResolution=$true
$scaleConfig.ForceXeSS=$scaleConfig.FsrUpscaling=$false
foreach($case in @(@(3,(2/3)),@(4,0.58),@(5,0.5),@(6,(1/3)))){
    $scaleConfig.Mode=$case[0]
    if($lockedMode.GetValue($scaleProbe) -ne $case[0] -or
        [Math]::Abs($ratioFor.Invoke($null,@($scaleConfig.Mode))-$case[1]) -gt 0.00001){throw "Wrong locked ratio $case"}
}
foreach($value in 0,1,100){
    $scaleConfig.Mode=$value
    if($lockedMode.GetValue($scaleProbe) -ne 0){throw "Unexpected ratio correction for mode $value"}
}
$scaleConfig.Mode=3
foreach($prop in 'Enabled','LockResolution','ForceXeSS','FsrUpscaling'){
    $before=$scaleConfig.$prop
    $scaleConfig.$prop=!$before
    if($lockedMode.GetValue($scaleProbe) -ne 0){throw "Unexpected ratio correction with $prop changed"}
    $scaleConfig.$prop=$before
}
'PASS: #16 locked preset percentages, DLAA, dynamic resolution and other upscalers'
$pluginType=$asm.GetType('FramePerfect.Plugin',$true)
$addVersion=$pluginType.GetMethod('AddVersion',$static)
if($addVersion.Invoke($null,@($null,'0.17.24')) -ne '0.17.24' -or $addVersion.Invoke($null,@('0.17.24','0.17.24')) -ne '0.17.24' -or
   $addVersion.Invoke($null,@('0.17.24','0.17.26')) -ne '0.17.24 → 0.17.26' -or
   $addVersion.Invoke($null,@('0.17.24 → 0.17.26','0.17.26')) -ne '0.17.24 → 0.17.26'){throw 'Wrong loaded version history'}
'PASS: loaded version history'
# A game update can break the hooks. The saved DLSS choice must survive it.
$broken=[Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($pluginType)
$pluginType.GetField('quality',$flags).SetValue($broken,$settings)
$wants=$pluginType.GetProperty('WantsDlss',$flags)
$pluginType.GetField('mode',$flags).SetValue($broken,2)
if($null -ne $pluginType.GetField('dlss',$flags).GetValue($broken) -or !$wants.GetValue($broken)){throw 'DLSS choice depends on the hooks'}
'PASS: saved DLSS choice does not depend on hook availability'
$worker=$type.GetField('retiringWorker',$flags)
$started=$type.GetField('retirementStarted',$flags)
# #16. Replay the two controller paths with canaries around every field.
# Changing Quality/DLAA must not edit the requested/applied height or queue a resize.
$refresh=$asm.GetType('FramePerfect.DlssController',$true).GetMethod('RefreshTargets',$static)
$graphics=[Runtime.InteropServices.Marshal]::AllocHGlobal(0x80)
$targets=[Runtime.InteropServices.Marshal]::AllocHGlobal(0x740)
try{
    foreach($dynamic in 0,1){
        $configBytes=[byte[]]::new(0x80)
        $targetBytes=[byte[]]::new(0x740)
        $configBytes[0x54]=2
        $configBytes[0x45]=$dynamic
        [BitConverter]::GetBytes([int]0x05A005A0).CopyTo($targetBytes,0x700)
        [Runtime.InteropServices.Marshal]::Copy($configBytes,0,$graphics,$configBytes.Length)
        [Runtime.InteropServices.Marshal]::Copy($targetBytes,0,$targets,$targetBytes.Length)
        if($refresh.Invoke($null,@($graphics,$targets,$false))){throw 'Unverified RTM layout accepted'}
        foreach($attempt in 1,2){
            if(!$refresh.Invoke($null,@($graphics,$targets,$true))){throw 'Missing RTM request'}
        }
        if($dynamic){$configBytes[0x48]=1}else{$targetBytes[0x708]=1}
        foreach($buf in @(@($graphics,$configBytes),@($targets,$targetBytes))){
            $actual=[byte[]]::new($buf[1].Length)
            [Runtime.InteropServices.Marshal]::Copy($buf[0],$actual,0,$actual.Length)
            if([Convert]::ToHexString($actual) -ne [Convert]::ToHexString($buf[1])){throw 'Unrelated RTM field modified'}
        }
    }
    [Runtime.InteropServices.Marshal]::WriteByte($graphics,0x54,1)
    if($refresh.Invoke($null,@($graphics,$targets,$true))){throw 'DLSS refresh on spatial route'}
    [Runtime.InteropServices.Marshal]::WriteByte($graphics,0x54,2)
    [Runtime.InteropServices.Marshal]::WriteByte($graphics,0x45,2)
    if($refresh.Invoke($null,@($graphics,$targets,$true))){throw 'Unexpected game state accepted'}
}finally{
    [Runtime.InteropServices.Marshal]::FreeHGlobal($graphics)
    [Runtime.InteropServices.Marshal]::FreeHGlobal($targets)
}
'PASS: #16 DLSS target-only requests preserve both 1440p heights and reject unknown layouts'
# #10. Drive the real framework barrier with a controllable kernel wait handle.
$prepareRebuild=$type.GetMethod('PrepareDlssRebuild',$flags)
$issueRebuild=$type.GetMethod('DlssRebuildIssued',$flags)
$endRebuild=$type.GetMethod('FinishDlssRebuild',$flags)
$rebuildField=$type.GetField('Rebuild',$flags)
$barrier=$type.GetField('isolatingDlss',$flags)
$scope=$type.GetField('layerScopes',$flags)
$valid12=@($true,[IntPtr]9,1477u,831u,1920u,1080u,2)
$failed12=$valid12.Clone()
$failed12[0]=$false
foreach($case in 'Flip','DlssFlip','CudaFlip','IntelFlip','FsrFlip','Fsr'){
    $g=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    $done=[Threading.ManualResetEvent]::new($false)
    try{
        $type.GetField('Flip',$flags).SetValue($g,$case -eq 'Flip')
        $type.GetField('Enabled',$flags).SetValue($g,$case -eq 'Fsr')
        $type.GetField('Combined',$flags).SetValue($g,($case -notin 'Flip','Fsr'))
        $type.GetField('DlssActive',$flags).SetValue($g,($case -in 'DlssFlip','CudaFlip'))
        $type.GetField('DlssXefg',$flags).SetValue($g,$case -eq 'CudaFlip')
        $type.GetField('IntelActive',$flags).SetValue($g,$case -eq 'IntelFlip')
        $scope.SetValue($g,1)
        if($prepareRebuild.Invoke($g,@()) -or $actualMode.GetValue($g).ToString() -ne $case){throw "Rebuilt inside Present for $case"}
        $scope.SetValue($g,0)
        if($prepareRebuild.Invoke($g,@()) -or $actualMode.GetValue($g).ToString() -ne 'Native' -or
           $pending.GetValue($g).ToString() -ne $case){throw "Did not suspend $case"}
        foreach($name in 'FlipStatus','Status','ComboStatus'){
            if($type.GetField($name,$flags).GetValue($g) -notmatch '重建前暂停'){throw "Missing suspension status in $name"}
        }
        $worker.SetValue($g,$done.SafeWaitHandle)
        $started.SetValue($g,([Environment]::TickCount64-4000L))
        $type.GetField('retiringStreamline',$flags).SetValue($g,($case -in 'Flip','DlssFlip','CudaFlip'))
        $type.GetField('cancelledBeforeChain',$flags).SetValue($g,$true)
        if($prepareRebuild.Invoke($g,@()) -or !$worker.GetValue($g) -or $pending.GetValue($g).ToString() -ne $case){
            throw 'Skipped unsignaled worker or dropped target after 4s'
        }
        if($case -in 'Flip','FsrFlip'){
            $started.SetValue($g,([Environment]::TickCount64-16000L))
            $dlssError=$type.GetProperty('DlssError',$flags)
            $dlssError.SetValue($g,'stale')
            $cancelRebuild=$type.GetMethod('CancelStalledRebuild',$flags)
            if($cancelRebuild.Invoke($g,@([Environment]::TickCount64)) -or
               !$cancelRebuild.Invoke($g,@(([Environment]::TickCount64+16000L))) -or
               !$worker.GetValue($g) -or $barrier.GetValue($g) -or $pending.GetValue($g)){
                throw 'Stalled worker released early or rebuild not cancelled'
            }
            $apply.Invoke($g,@())
            foreach($name in 'FlipStatus','Status','ComboStatus'){
                if($type.GetField($name,$flags).GetValue($g) -notmatch '已取消 DLSS 重建'){
                    throw "Cancellation overwritten in $name for $case"
                }
            }
            if($dlssError.GetValue($g)){throw 'Stale DLSS error masked worker timeout'}
            $request.Invoke($g,@([Enum]::Parse($modes,$case),$false))
            if($prepareRebuild.Invoke($g,@())){throw 'Manual retry bypassed stalled worker'}
            "PASS: #10 $case stuck worker cancellation survives ApplyPending and guards manual retry"
        }
        [void]$done.Set()
        if($prepareRebuild.Invoke($g,@()) -or $worker.GetValue($g)){throw 'No pump turn after worker exit'}
        if(!$prepareRebuild.Invoke($g,@())){throw 'Rebuild not released'}
        $issueRebuild.Invoke($g,@(1000L,$true))
        $ticket=$rebuildField.GetValue($g)
        $selected=$ticket.GetType().GetMethod('Selected',$flags)
        $frames=$ticket.GetType().GetField('Frames',$flags)
        $selected.Invoke($ticket, $failed12)
        if($frames.GetValue($ticket)){throw 'Failed selection started confirmation'}
        $selected.Invoke($ticket, $valid12)
        $oldFrames=$frames.GetValue($ticket)
        $presented=$oldFrames.GetType().GetMethod('Presented',$flags)
        if($case -eq 'DlssFlip'){
            $range=$ticket.GetType().GetMethod('RangeResolved',$flags)
            $waiting=$ticket.GetType().GetField('AwaitingRange',$flags)
            $waiting.SetValue($ticket,$true)
            foreach($t in 1410L,1430L,1450L){$presented.Invoke($oldFrames,@([IntPtr]1,$true,$t))}
            $range.Invoke($ticket,@(1920u,1080u,1920u,1080u))
            $endRebuild.Invoke($g,@(1500L,$false))
            if(!$waiting.GetValue($ticket) -or !$barrier.GetValue($g)){throw 'Wrong RTM range released the barrier'}
            $range.Invoke($ticket,@(1920u,1080u,1477u,831u))
            $endRebuild.Invoke($g,@(1510L,$false))
            if($waiting.GetValue($ticket) -or !$barrier.GetValue($g) -or $frames.GetValue($ticket) -eq $oldFrames){
                throw 'Accepted pre-refresh Presents'
            }
            'PASS: #16 RTM confirmation requires matching display, optimal size and new frames'
        }
        $issueRebuild.Invoke($g,@(4000L,$true))
        $selected.Invoke($ticket, $valid12)
        foreach($t in 4410L,4430L,4450L){$presented.Invoke($oldFrames,@([IntPtr]1,$true,$t))}
        $endRebuild.Invoke($g,@(4500L,$false))
        if(!$barrier.GetValue($g)){throw 'Stale selection or old presents resumed output'}
        $ticket=$rebuildField.GetValue($g)
        $selected.Invoke($ticket, $valid12)
        $fresh=$frames.GetValue($ticket)
        foreach($t in 4510L,4530L){$presented.Invoke($fresh,@([IntPtr]1,$true,$t))}
        $presented.Invoke($fresh,@([IntPtr]2,$true,4550L))
        $endRebuild.Invoke($g,@(4560L,$false))
        if(!$barrier.GetValue($g)){throw 'Mixed swap chains confirmed the rebuild'}
        $presented.Invoke($fresh,@([IntPtr]2,$false,4570L))
        $presented.Invoke($fresh,@([IntPtr]2,$true,4580L))
        $presented.Invoke($fresh,@([IntPtr]2,$true,4590L))
        $endRebuild.Invoke($g,@(4600L,$false))
        if(!$barrier.GetValue($g)){throw 'Frame during a pending device request counted as fresh'}
        $presented.Invoke($fresh,@([IntPtr]2,$false,4601L))
        foreach($t in 5200L,5220L){$presented.Invoke($fresh,@([IntPtr]2,$true,$t))}
        $endRebuild.Invoke($g,@(5230L,$false))
        if(!$barrier.GetValue($g)){throw 'Resumed after only two fresh frames'}
        $presented.Invoke($fresh,@([IntPtr]2,$true,5240L))
        $endRebuild.Invoke($g,@(5250L,$true))
        if(!$barrier.GetValue($g)){throw 'Resumed during another pending edit'}
        $apply.Invoke($g,@())
        if($actualMode.GetValue($g).ToString() -ne 'Native'){throw 'Pending start bypassed the rebuild barrier'}
        if($case -eq 'CudaFlip'){$request.Invoke($g,@([Enum]::Parse($modes,'Native'),$false))}
        $endRebuild.Invoke($g,@(5260L,$false))
        $expectedMode=if($case -eq 'CudaFlip'){'Native'}else{$case}
        if($barrier.GetValue($g) -or $pending.GetValue($g).ToString() -ne $expectedMode){throw "Lost mode after rebuild: $case"}
        if(!$prepareRebuild.Invoke($g,@())){throw 'Unexpected worker after test'}
        $issueRebuild.Invoke($g,@(6000L,$true))
        $endRebuild.Invoke($g,@(16000L,$false))
        if($barrier.GetValue($g) -or $pending.GetValue($g) -or $blocked.GetValue($g)){throw 'Unconfirmed rebuild retried or blocked Flip'}
        foreach($name in 'FlipStatus','Status','ComboStatus'){
            if($type.GetField($name,$flags).GetValue($g) -notmatch '等待画面恢复'){throw "Stale status in $name"}
        }
        $late=$rebuildField.GetValue($g)
        $selected.Invoke($late, $valid12)
        $lateFrames=$frames.GetValue($late)
        foreach($t in 16500L,17500L,18500L){$presented.Invoke($lateFrames,@([IntPtr]3,$true,$t))}
        $endRebuild.Invoke($g,@(18501L,$false))
        if($pending.GetValue($g).ToString() -ne $expectedMode){throw 'Late recovery lost the chosen backend'}
        "PASS: #10 $case retirement, fresh selection, consecutive frames, user override and timeout"
    }finally{
        $worker.SetValue($g,$null)
        $done.Dispose()
        $g.Dispose()
    }
}
# The worker often exits after the edit was cancelled. Restore both, bounded.
$cancelRebuild=$type.GetMethod('CancelStalledRebuild',$flags)
$resumeRebuild=$type.GetMethod('ResumeStalledRebuild',$flags)
foreach($manual in $false,$true){
    $g=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    try{
        $type.GetField('Combined',$flags).SetValue($g,$true)
        [void]$prepareRebuild.Invoke($g,@())
        foreach($round in 1..4){
            $done=[Threading.ManualResetEvent]::new($false)
            $worker.SetValue($g,$done.SafeWaitHandle)
            $started.SetValue($g,[Environment]::TickCount64)
            if($prepareRebuild.Invoke($g,@()) -or !$cancelRebuild.Invoke($g,@(([Environment]::TickCount64+16000L)))){throw 'Stalled rebuild not cancelled'}
            if($pending.GetValue($g) -or !$blocked.GetValue($g) -or $resumeRebuild.Invoke($g,@($true))){throw 'Resumed behind a live worker'}
            if($manual){$request.Invoke($g,@([Enum]::Parse($modes,'Flip'),$false))}
            [void]$done.Set()
            $apply.Invoke($g,@())
            if($worker.GetValue($g)){throw 'Worker exit not observed'}
            if($resumeRebuild.Invoke($g,@($false))){throw 'Resumed while the device was busy'}
            $resumed=$resumeRebuild.Invoke($g,@($true))
            if($resumed -ne ($manual -or $round -le 3)){throw "Wrong resume bound in round $round"}
            if($resumeRebuild.Invoke($g,@($true))){throw 'Resumed twice'}
            if(!$resumed){
                if(!$blocked.GetValue($g) -or $type.GetField('FlipStatus',$flags).GetValue($g) -notmatch '稍后重试'){throw 'Lost the final stall reason'}
                break
            }
            if($blocked.GetValue($g)){throw 'Resume left Flip blocked'}
            [void]$prepareRebuild.Invoke($g,@())
            if($pending.GetValue($g).ToString() -ne $(if($manual){'Flip'}else{'FsrFlip'})){throw 'Resume lost the output or a newer choice'}
            $done.Dispose()
        }
    }finally{
        $worker.SetValue($g,$null)
        $g.Dispose()
    }
}
'PASS: cancelled DLSS rebuild resumes after a late worker exit, bounded, manual choice wins'
$stageOutput=$type.GetMethod('StageOutput',$flags)
$cancelOutput=$type.GetMethod('CancelSettings',$flags)
foreach($lateCancel in $false,$true){
    $g=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    try{
        $type.GetField('Combined',$flags).SetValue($g,$true)
        if($prepareRebuild.Invoke($g,@()) -or !$prepareRebuild.Invoke($g,@())){throw 'Failed to suspend FSR Flip'}
        $issueRebuild.Invoke($g,@(1000L,$true))
        if($lateCancel){$endRebuild.Invoke($g,@(11000L,$false))}
        $cancelConfig=[Activator]::CreateInstance($settings.GetType())
        foreach($choice in 'Flip','Native'){
            $cancelDraft=$readOptions.Invoke($null,@($cancelConfig,[Enum]::Parse($modes,$choice)))
            $stageOutput.Invoke($g,@($cancelDraft,$cancelConfig))
        }
        $cancelOutput.Invoke($g,@($cancelConfig))
        if($pending.GetValue($g).ToString() -ne 'FsrFlip'){
            throw "Cancel lost suspended FsrFlip (late=$lateCancel), got $($pending.GetValue($g))"
        }
    }finally{$g.Dispose()}
}
'PASS: #10 cancelling replacement drafts restores the suspended or deferred output'
$observeRebuild=$type.GetMethod('ObserveRebuildState',$flags)
# #12. Replay the original-window FSR preference across logout, a late
# confirmation and a new login, with a fresh SelectMode call before each Present.
$gameplay12=$type.GetMethod('UpdateGameplay',$flags)
$selectedMode12=$type.GetProperty('SelectedMode',$flags)
foreach($late12 in $false,$true){
    $g=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    try{
        $request.Invoke($g,@([Enum]::Parse($modes,'Fsr'),$false))
        $apply.Invoke($g,@())
        $gameplay12.Invoke($g,@($true,$true,$false,$false))
        if($actualMode.GetValue($g).ToString() -ne 'Fsr'){throw '#12 fixture missing FSR'}
        $gameplay12.Invoke($g,@($false,$false,$false,$false))
        if($prepareRebuild.Invoke($g,@()) -or !$prepareRebuild.Invoke($g,@())){throw '#12 failed to suspend'}
        $issueRebuild.Invoke($g,@(1000L,$true))
        $ticket=$rebuildField.GetValue($g)
        $selected.Invoke($ticket,$valid12)
        $endRebuild.Invoke($g,@(11000L,$false))
        if($selectedMode12.GetValue($g).ToString() -ne 'Fsr' -or $actualMode.GetValue($g).ToString() -ne 'Native'){
            throw '#12 timeout lost suspended FSR or resumed prematurely'
        }
        $gameplay12.Invoke($g,@($true,$true,$false,$false))
        if(!$prepareRebuild.Invoke($g,@())){throw '#12 failed to retire previous request'}
        $issueRebuild.Invoke($g,@(47587L,$true))
        $ticket=$rebuildField.GetValue($g)
        $now=47587L
        if($late12){
            foreach($tick12 in 1..10){
                $now+=1000L
                $observeRebuild.Invoke($g,@($now,$false,$true,$true,[IntPtr]1,$true))
            }
            if($barrier.GetValue($g)){throw '#12 timeout failed to release the UI'}
        }
        foreach($i in 1..45){
            $now+=10L
            $selected.Invoke($ticket,$valid12)
            $presented.Invoke($frames.GetValue($ticket),@([IntPtr]1,$true,$now))
            $observeRebuild.Invoke($g,@($now,$false,$true,$true,[IntPtr]1,$true))
            $apply.Invoke($g,@())
            if(!$late12 -and $i -lt 45 -and $actualMode.GetValue($g).ToString() -ne 'Native'){throw '#12 skipped 450 ms barrier'}
            if(!$rebuildField.GetValue($g)){break}
        }
        if($rebuildField.GetValue($g) -or $actualMode.GetValue($g).ToString() -ne 'Fsr' -or ($late12 -and $i -ne 3)){
            throw "#12 repeated selection blocked FSR recovery (late=$late12)"
        }
        "PASS: #12 FSR logout and login with repeated SelectMode (late=$late12)"
    }finally{$g.Dispose()}
}
$g=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
try{
    [void]$prepareRebuild.Invoke($g,@())
    $issueRebuild.Invoke($g,@(1000L,$true))
    $ticket=$rebuildField.GetValue($g)
    foreach($field12 in 0..6){
        $selected.Invoke($ticket,$valid12)
        $old12=$frames.GetValue($ticket)
        $change12=$valid12.Clone()
        $change12[$field12]=@($false,[IntPtr]8,1280u,720u,2560u,1440u,3)[$field12]
        $selected.Invoke($ticket,$change12)
        if($frames.GetValue($ticket) -eq $old12){throw "#12 carried frames across change $field12"}
        foreach($t in 1500L,1510L,1520L){$presented.Invoke($old12,@([IntPtr]1,$true,$t))}
        $endRebuild.Invoke($g,@(1530L,$false))
        if(!$barrier.GetValue($g)){throw '#12 resumed with stale frames'}
    }
    $request.Invoke($g,@([Enum]::Parse($modes,'Fsr'),$false))
    $endRebuild.Invoke($g,@(11001L,$false))
    $request.Invoke($g,@([Enum]::Parse($modes,'Native'),$false))
    if($rebuildField.GetValue($g) -or $pending.GetValue($g).ToString() -ne 'Native'){throw '#12 manual stop lost'}
    'PASS: #12 rejection, manager, input/output size or mode change resets confirmation, manual stop wins'
}finally{$g.Dispose()}
$missingBridge=[IO.Directory]::CreateTempSubdirectory('SodiumNoBridge-')
$g=$ctor.Invoke(@($missingBridge.FullName,[Action[string]]{param($line)}))
try{
    if(!$prepareRebuild.Invoke($g,@())){throw 'Cold start blocked without worker'}
    $issueRebuild.Invoke($g,@(1000L,$true))
    $request.Invoke($g,@([Enum]::Parse($modes,'Flip'),$false))
    $observeRebuild.Invoke($g,@(21000L,$false,$false,$false,[IntPtr]1,$true))
    if(!$barrier.GetValue($g) -or $blocked.GetValue($g)){throw 'Minimizing let the rebuild expire'}
    # Change from DLSS to FSR. The old selection cannot authorize the new chain.
    $oldRequest=$rebuildField.GetValue($g)
    $observeRebuild.Invoke($g,@(21500L,$true,$true,$false,[IntPtr]1,$true))
    $selected.Invoke($oldRequest, $failed12)
    $observeRebuild.Invoke($g,@(22000L,$true,$true,$false,[IntPtr]1,$false))
    foreach($t in 23000L,24000L){$observeRebuild.Invoke($g,@($t,$true,$true,$false,[IntPtr]1,$true))}
    if(!$barrier.GetValue($g)){throw 'Missing Present hook bypassed device readiness'}
    $observeRebuild.Invoke($g,@(25000L,$true,$true,$false,[IntPtr]1,$true))
    if($barrier.GetValue($g) -or $pending.GetValue($g).ToString() -ne 'Flip'){throw 'FSR fallback never resumed'}
    $canCheck=$type.GetMethod('CanCheckResize',$flags)
    if($canCheck.Invoke($g,@(37000L,$false)) -or !$canCheck.Invoke($g,@(38000L,$true)) -or
       $type.GetField('resizeFirstCheck',$flags).GetValue($g) -ne 38000){throw 'Background consumed resize grace'}
    $dlssError.SetValue($g,'stale')
    $apply.Invoke($g,@())
    if($dlssError.GetValue($g) -or $pending.GetValue($g) -or !$blocked.GetValue($g) -or
       $type.GetField('FlipStatus',$flags).GetValue($g) -notmatch '窗口检查失败'){throw 'Cold bridge failure did not fail closed'}
    'PASS: #10 minimized, no Present hook, DLSS to FSR, foreground grace and cold ApplyPending without bridge'
    $routeRebuild=$type.GetMethod('RequestRouteRebuild',$flags)
    $routeFlag=$type.GetField('RouteRebuildRequested',$flags)
    $disposeFlag=$type.GetField('disposed',$flags)
    $change=[object[]]@([byte]0)
    $routeRebuild.Invoke($g,$change)
    if($change[0] -or !$routeFlag.GetValue($g)){throw 'Spatial request bypassed worker retirement'}
    $routeFlag.SetValue($g,$false)
    $disposeFlag.SetValue($g,$true)
    $scope.SetValue($g,1)
    $routeRebuild.Invoke($g,$change)
    if($change[0] -or $routeFlag.GetValue($g)){throw 'Spatial unload requested resize during a live scope'}
    $scope.SetValue($g,0)
    $routeRebuild.Invoke($g,$change)
    if($change[0] -ne 1){throw 'Safe spatial unload did not request settings restore'}
    $disposeFlag.SetValue($g,$false)
    'PASS: #10 XeSS runtime and unload respect pending output ownership'
}finally{
    $g.Dispose()
    $missingBridge.Delete($true)
}
foreach($cancelled in $false,$true){
    $old=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    $next=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    $done=[Threading.ManualResetEvent]::new($false)
    try{
        $worker.SetValue($old,$done.SafeWaitHandle)
        $started.SetValue($old,[Environment]::TickCount64)
        $type.GetField('retiringStreamline',$flags).SetValue($old,$true)
        $type.GetField('cancelledBeforeChain',$flags).SetValue($old,$cancelled)
        $old.Dispose()
        $type.GetMethod('AdoptWorker',$flags).Invoke($next,@())
        if($worker.GetValue($old) -or $worker.GetValue($next) -ne $done.SafeWaitHandle -or
            !$type.GetProperty('ReserveLatency',$flags).GetValue($next) -or
            $type.GetField('cancelledBeforeChain',$flags).GetValue($next) -ne $cancelled){throw 'Worker handoff lost ownership or cancellation'}
        $request.Invoke($next,@([Enum]::Parse($modes,'Flip'),$false))
        $apply.Invoke($next,@())
        if($actualMode.GetValue($next).ToString() -ne 'Native'){throw 'Started Flip during handoff'}
        if(!$cancelled){
            [void]$done.Set()
            $apply.Invoke($next,@())
        }
        $apply.Invoke($next,@())
        if($worker.GetValue($next) -or $actualMode.GetValue($next).ToString() -ne 'Flip'){throw 'Worker handoff did not resume Flip'}
    }finally{$next.Dispose();$done.Dispose()}
}
'PASS: Streamline worker ownership crosses plugin disposal without blocking the window pump'
$stalled=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
$done=[Threading.ManualResetEvent]::new($false)
try{
    $worker.SetValue($stalled,$done.SafeWaitHandle)
    $started.SetValue($stalled,[Environment]::TickCount64-16000L)
    $type.GetField('retiringStreamline',$flags).SetValue($stalled,$true)
    $type.GetField('pendingMode',$flags).SetValue($stalled,[Enum]::Parse($modes,'CudaFlip'))
    $apply.Invoke($stalled,@())
    if($type.GetProperty('Changing',$flags).GetValue($stalled) -or !$worker.GetValue($stalled) -or
       $actualMode.GetValue($stalled).ToString() -ne 'Native' -or !$type.GetProperty('DlssError',$flags).GetValue($stalled)){
        throw 'Stalled Streamline worker was dropped or a restart was attempted'
    }
}finally{
    [void]$done.Set()
    $apply.Invoke($stalled,@())
    $done.Dispose()
    $stalled.Dispose()
}
'PASS: bounded Streamline restart preserves the stalled worker and native output'
foreach($timeout in $false,$true){
    $done=[Threading.ManualResetEvent]::new($false)
    try{
        $worker.SetValue($live,$done.SafeWaitHandle)
        $started.SetValue($live,[Environment]::TickCount64-$(if($timeout){4000L}else{0L}))
        $request.Invoke($live,@([Enum]::Parse($modes,'Flip'),$false))
        $apply.Invoke($live,@())
        if($actualMode.GetValue($live).ToString() -ne 'Native'){throw 'Started Flip before worker exit'}
        [void]$done.Set()
        $apply.Invoke($live,@())
        if($worker.GetValue($live) -or $actualMode.GetValue($live).ToString() -ne 'Native'){throw 'Missing window pump boundary'}
        $apply.Invoke($live,@())
        $expected=if($timeout){'Native'}else{'Flip'}
        if($actualMode.GetValue($live).ToString() -ne $expected){throw "Wrong retirement result, expected $expected"}
        $request.Invoke($live,@([Enum]::Parse($modes,'Native'),$false))
        $apply.Invoke($live,@())
    }finally{$done.Dispose()}
}
'PASS: worker exit, deferred Flip activation and timeout cancellation'
foreach($cancelled in $false,$true){
    $probe=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
    $done=[Threading.ManualResetEvent]::new($false)
    try{
        $worker.SetValue($probe,$done.SafeWaitHandle)
        $started.SetValue($probe,[Environment]::TickCount64-30000L)
        $type.GetField('retiringStreamline',$flags).SetValue($probe,$true)
        $type.GetField('cancelledBeforeChain',$flags).SetValue($probe,$cancelled)
        $request.Invoke($probe,@([Enum]::Parse($modes,'IntelFlip'),$false))
        $apply.Invoke($probe,@())
        if($type.GetProperty('SelectedMode',$flags).GetValue($probe).ToString() -ne 'IntelFlip'){throw 'Lost pending XeFG switch'}
        if($cancelled){
            if($worker.GetValue($probe)){throw 'Cancelled SDK startup blocked XeFG'}
        }else{
            if(!$worker.GetValue($probe)){throw 'Released a live presentation chain'}
            [void]$done.Set()
            $apply.Invoke($probe,@())
        }
        $apply.Invoke($probe,@())
        if($actualMode.GetValue($probe).ToString() -ne 'IntelFlip'){throw 'Intel XeFG did not resume'}
    }finally{$done.Dispose();$probe.Dispose()}
}
'PASS: Intel XeFG switch during cancelled SDK startup and delayed Streamline retirement'
# Restrict Harmony to the two reviewed targets. CleanWindow must remain notice-only.
$members=[Reflection.BindingFlags]'NonPublic,Public,Instance,Static,DeclaredOnly'
$harmonyUsers=@($asm.GetTypes()|Where-Object{$_.GetFields($members).FieldType.Namespace -contains 'HarmonyLib'}|ForEach-Object FullName)
if((($harmonyUsers | Sort-Object) -join ',') -ne 'FramePerfect.AcrylicNameplates,FramePerfect.ViewportLookup'){
    throw "Unexpected Harmony dependency: $harmonyUsers"
}
if($type.GetMethod('SetCaptureConflict',$flags)){
    throw 'CleanWindow detour dependency or output guard still present'
}
$noticeType=$asm.GetType('FramePerfect.CleanWindowCompat',$true)
$notice=[Activator]::CreateInstance($noticeType,$true)
$refreshNotice=$noticeType.GetMethod('Refresh',$flags)
$request.Invoke($live,@([Enum]::Parse($modes,'FsrFlip'),$false))
$apply.Invoke($live,@())
if(!$refreshNotice.Invoke($notice,@([version]'1.0.0.2'))){throw 'Missing old CleanWindow warning'}
$apply.Invoke($live,@())
if(!$active.GetValue($live) -or $actualMode.GetValue($live).ToString() -ne 'FsrFlip'){throw 'CleanWindow warning interrupted output'}
if($refreshNotice.Invoke($notice,@([version]'1.0.0.3')) -or $noticeType.GetProperty('NeedsUpdate',$flags).GetValue($notice)){
    throw 'Fixed CleanWindow still flagged'
}
$request.Invoke($live,@([Enum]::Parse($modes,'Flip'),$false))
$apply.Invoke($live,@())
if($actualMode.GetValue($live).ToString() -ne 'Flip'){throw 'Failed to restore plain Flip'}
'PASS: CleanWindow update notice without detour or output guard'
$policy=$type.GetMethod('SetDisplayPolicy',$flags)
foreach($case in 'Flip','FsrFlip','IntelFlip','Fsr'){
    $desired=[Enum]::Parse($modes,$case)
    $policy.Invoke($live,@($true,$desired))
    $expected=if($case -eq 'Flip'){'Native'}else{'Fsr'}
    $selected=$type.GetProperty('SelectedMode',$flags)
    if($selected.GetValue($live).ToString() -ne $expected){throw "Exclusive routing $case"}
    $policy.Invoke($live,@($false,$desired))
    if($selected.GetValue($live) -ne $desired){throw "Restore $case"}
}
# Streamline engines also fall back inside the game's chain, then return.
$nvLive=$ctor.Invoke(@([string]$fixture,[Action[string]]{param($line)}))
$noFsr=$ctor.Invoke(@($emptyRoot.FullName,[Action[string]]{param($line)}))
try{
    foreach($g in $nvLive,$noFsr){
        $type.GetField('hasAdapter',$flags).SetValue($g,$true)
        $type.GetProperty('Rtx',$flags).SetValue($g,$true)
    }
    foreach($case in 'CudaFlip','DlssFlip'){
        $desired=[Enum]::Parse($modes,$case)
        $policy.Invoke($nvLive,@($true,$desired))
        if($selected.GetValue($nvLive).ToString() -ne 'Fsr' -or
           $type.GetField('deferredOutput',$flags).GetValue($nvLive).ToString() -ne $case){throw "Exclusive fallback $case"}
        $policy.Invoke($noFsr,@($true,$desired))
        if($selected.GetValue($noFsr).ToString() -ne 'Native'){throw "Exclusive fallback without the FSR runtime $case"}
    }
}finally{$nvLive.Dispose();$noFsr.Dispose()}
$note=$asm.GetType('FramePerfect.Plugin',$true).GetMethod('ExclusiveNote',$static)
foreach($case in @(@('Native',$false,''),@('Flip',$true,'独占全屏已暂停 Flip'),@('Fsr',$true,''),@('FsrFlip',$true,''),
    @('FsrFlip',$false,'独占全屏补帧需安装 FSR FG'),@('CudaFlip',$false,'独占全屏补帧需安装 FSR FG'),
    @('CudaFlip',$true,'独占全屏暂用 FSR FG ×2'),@('DlssFlip',$true,'独占全屏暂用 FSR FG ×2'),@('IntelFlip',$true,'独占全屏暂用 FSR FG ×2'))){
    if($note.Invoke($null,@([Enum]::Parse($modes,$case[0]),[bool]$case[1])) -cne $case[2]){throw "Wrong exclusive note $case"}
}
'PASS: exclusive and window routing'
$prefersFsr=$type.GetMethod('PrefersFsr',$static)
foreach($case in @(@(0x1002,'AMD Radeon RX 7800 XT',$true),@(0x10de,'NVIDIA GeForce GTX 1660 SUPER',$true),
    @(0x10de,'NVIDIA GeForce RTX 3070 Laptop GPU',$false),@(0x8086,'Intel(R) Arc(TM) A770 Graphics',$false))){
    if($prefersFsr.Invoke($null,@([uint32]$case[0],[string]$case[1])) -ne $case[2]){throw "Wrong FSR suggestion $case"}
}
$offerFsr=$asm.GetType('FramePerfect.Plugin',$true).GetMethod('OfferFsr',$static)
$fresh=[Activator]::CreateInstance($settings.GetType())
if(!$offerFsr.Invoke($null,@($fresh,$true,$false)) -or $offerFsr.Invoke($null,@($fresh,$false,$false)) -or
   $offerFsr.Invoke($null,@($fresh,$true,$true))){throw 'Wrong FSR prompt'}
$fresh.FsrUpscaling=$true
if($offerFsr.Invoke($null,@($fresh,$true,$false))){throw 'Offered a required FSR runtime as optional'}
$fresh.FsrUpscaling=$false;$fresh.FsrPromptSeen=$true
if($offerFsr.Invoke($null,@($fresh,$true,$false))){throw 'Repeated a dismissed FSR prompt'}
$offerLight=$asm.GetType('FramePerfect.Plugin',$true).GetMethod('OfferLight',$static)
$fresh=[Activator]::CreateInstance($settings.GetType())
if(!$offerLight.Invoke($null,@($fresh,$true)) -or $offerLight.Invoke($null,@($fresh,$false))){throw 'Wrong lighting offer'}
$fresh.LightPromptVersion='0.17.20.0'
if($offerLight.Invoke($null,@($fresh,$true))){throw 'Repeated a dismissed lighting offer after an update'}
$scaleName=$asm.GetType('FramePerfect.Plugin',$true).GetMethod('FullScaleName',$static)
$scaleNames=foreach($engineIndex in 0,1,2){$scaleName.Invoke($null,@([int]$engineIndex))}
if(($scaleNames -join ',') -ne 'DLAA,XeSS AA,FSR AA'){throw 'Wrong full-scale label'}
'PASS: FSR upscaler prompt for Radeon and GTX, once, and engine labels'
$flipDir=[IO.Directory]::CreateTempSubdirectory('SodiumFlip-')
$autoProbe=$ctor.Invoke(@($flipDir.FullName,[Action[string]]{param($line)}))
$begin=$type.GetMethod('BeginFlipCheck',$flags)
$finish=$type.GetMethod('FinishFlipCheck',$flags)
$can=$type.GetMethod('CanAutoFlip',$flags)
try{
    if(!$can.Invoke($autoProbe,@($settings))){throw 'Default Flip disabled'}
    $settings.PreferFlip=$false
    if($can.Invoke($autoProbe,@($settings))){throw 'Ignored saved opt-out'}
    $settings.PreferFlip=$true
    if(!$begin.Invoke($autoProbe,@($false))){throw 'Failed to arm startup marker'}
    $second=$ctor.Invoke(@($flipDir.FullName,[Action[string]]{param($line)}))
    if(!$begin.Invoke($second,@($false))){throw 'Second client mistaken for failed startup'}
    $second.Dispose()
    $finish.Invoke($autoProbe,@($false,$false))
    if($begin.Invoke($autoProbe,@($false))){throw 'Retried after failed startup'}
    if(!$begin.Invoke($autoProbe,@($true))){throw 'Manual recovery failed'}
    $finish.Invoke($autoProbe,@($true,$true))
    if(!$begin.Invoke($autoProbe,@($false))){throw 'Successful recovery still blocked'}
    $finish.Invoke($autoProbe,@($true,$true))
    $request.Invoke($autoProbe,@([Enum]::Parse($modes,'Native'),$false))
    $apply.Invoke($autoProbe,@())
    if($can.Invoke($autoProbe,@($settings))){throw 'Manual off rearmed auto Flip'}
    'PASS: default Flip, saved opt-out, failed startup guard, recovery and manual stop'
}finally{
    $autoProbe.Dispose()
    $flipDir.Delete()
}
$allows=$type.GetMethod('AllowsAutoFg',$static)
if(!$allows.Invoke($null,@($settings))){throw 'Default auto FG was disabled'}
foreach($key in 'PreferIntel','ForceXeSS','PreferFlip','PreferGeneration'){
    $saved=$settings.$key
    $settings.$key=!$saved
    if($allows.Invoke($null,@($settings))){throw "Auto FG ignored $key"}
    $settings.$key=$saved
}
$take=$type.GetMethod('TakeAutoRequest',$flags)
$type.GetProperty("Rtx",$flags).SetValue($instance,$true)
$type.GetField("hasAdapter",$flags).SetValue($instance,$true)
$pendingDlss=$type.GetProperty("DlssPending",$flags)
foreach($channel in 1,2){
    $type.GetField("currentChannel",$flags).SetValue($instance,[byte]$channel)
    if($pendingDlss.GetValue($instance) -ne ($channel -eq 1)){throw "Wrong DLSS status for channel $channel"}
}
if($take.Invoke($instance,@($true,$true,$true))){throw 'RTX should not trigger automatic FG'}
$type.GetProperty("Rtx",$flags).SetValue($instance,$false)
foreach($blocked in @(@($false,$true,$true),@($true,$false,$true),@($true,$true,$false))){
    if($take.Invoke($instance,$blocked)){throw 'Auto FG started without suitable input'}
}
if(!$take.Invoke($instance,@($true,$true,$true))){throw 'Auto FG never triggered'}
if($take.Invoke($instance,@($true,$true,$true))){throw 'Auto FG triggered twice'}
$type.GetMethod("CancelAutomaticFg",$flags).Invoke($live,@())
$type.GetMethod("RetryXe",$flags).Invoke($live,@())
if($take.Invoke($live,@($true,$true,$true))){throw 'Manual stop was ignored'}
'PASS: routing labels, auto FG preferences, foreground, one-shot and cancellation'
$retarget=$limiterType.GetMethod('Retarget',$static)
foreach($case in @(@(1100,100,150,1040,1150),@(1100,100,50,1040,1050),@(0,100,50,1040,1040),@(1000,0,50,1040,1050),@(1000,0,50,1070,1050))){
    if($retarget.Invoke($null,@([long]$case[0],[long]$case[1],[long]$case[2],[long]$case[3])) -ne $case[4]){throw 'Frame deadline retarget failed'}
}
'PASS: changing the target preserves frame cadence'
$window=$limiterType.GetMethod('ObserveWindow',$flags)
$resolve=$limiterType.GetMethod("Resolve",$flags)
$pace=$limiterType.GetMethod("Pace",$flags)
function Assert-FrameCap([bool]$generating,[double]$expected){
    $cap=$resolve.Invoke($limiter,@($settings,$generating,144))
    if([Math]::Abs($cap-$expected) -gt 0.01){throw "Expected $expected FPS, got $cap"}
}
try{
    $bg=[Activator]::CreateInstance($settings.GetType())
    if($loaded.LimitBackground -or $loaded.BackgroundLimit -ne 30 -or !$loaded.ShowDtr){throw 'Legacy configuration defaults changed'}
    $capForWindow=$limiterType.GetMethod('WindowCap',$static)
    if($capForWindow.Invoke($null,@($bg,$false,$false,[float]72)) -ne 0){throw 'Foreground cap leaked into background'}
    $bg.UseAutomaticOutput=$true
    $initial=$readOptions.Invoke($null,@($bg,[Enum]::Parse($modes,'Native')))
    $draft=$readOptions.Invoke($null,@($bg,[Enum]::Parse($modes,'Native')))
    $options.GetField('LimitBackground',$flags).SetValue($draft,$true)
    $options.GetField('BackgroundLimit',$flags).SetValue($draft,18)
    $onlyBg=$options.GetMethod('OnlyBackgroundChanged',$flags)
    if($bg.LimitBackground -or !$onlyBg.Invoke($draft,@($initial))){throw 'Background setting changed before Apply'}
    $options.GetMethod('WriteBackground',$flags).Invoke($draft,@($bg))
    if(!$bg.UseAutomaticOutput -or !$bg.LimitBackground -or $bg.BackgroundLimit -ne 18){throw 'Background edit changed output mode'}
    $options.GetField('Limit',$flags).SetValue($draft,$true)
    if($onlyBg.Invoke($draft,@($initial))){throw 'Mixed edits skipped Apply'}
    $writeOptions.Invoke($draft,@($bg))
    $bg.ShowDtr=$false
    $json=[Text.Json.JsonSerializer]::Serialize($bg,$bg.GetType(),[Text.Json.JsonSerializerOptions]::Default)
    $bg=[Text.Json.JsonSerializer]::Deserialize($json,$bg.GetType(),[Text.Json.JsonSerializerOptions]::Default)
    if(!$bg.LimitOriginal -or !$bg.LimitBackground -or $bg.BackgroundLimit -ne 18 -or $bg.ShowDtr){throw 'Lost background or DTR settings'}
    foreach($case in @(@($true,$false,72,72),@($false,$true,72,0),@($false,$false,72,18),@($false,$false,0,18),@($true,$false,0,0))){
        if($capForWindow.Invoke($null,@($bg,$case[0],$case[1],[float]$case[2])) -ne $case[3]){throw "Bad window cap $case"}
    }
    foreach($case in @(@(0,30),@(-1,5),@(4,5),@(120,120),@(360,120))){
        $bg.BackgroundLimit=$case[0]
        if($capForWindow.Invoke($null,@($bg,$false,$false,[float]0)) -ne $case[1]){throw "Bad background bounds $case"}
    }
    $pulse=$type.GetMethod('BackgroundPulseInterval',$static)
    foreach($case in @('',0),@('bad',0),@('-1',0),@('0',0),@('100',100),@('1000',250),@('3000',500),@('5000',0),@('10000',0)){
        if($pulse.Invoke($null,@($case[0])) -ne $case[1]){throw "Bad background message interval $case"}
    }
    'PASS: use bounded background WM_NULL only with a shortened Windows hang timeout'
    'PASS: independent background cap, immediate hide, native mode, bounds, drafts and DTR persistence'
    $paceUntil=$limiterType.GetMethod('PaceUntil',$flags)
    $stillAway=[Func[bool]]{return $false}
    $returned=[Func[bool]]{return $true}
    $pace.Invoke($limiter,@([float]0))
    $watch=[Diagnostics.Stopwatch]::StartNew()
    for($i=0;$i -lt 15;$i++){$paceUntil.Invoke($limiter,@([float]30,$stillAway))}
    $actual=15/$watch.Elapsed.TotalSeconds
    if($actual -lt 25.5 -or $actual -gt 31.5 -or !$limiterType.GetField('Background',$flags).GetValue($limiter)){throw "Background timer measured $actual"}
    "PASS: background timer 30 -> {0:N2} Hz" -f $actual
    $pace.Invoke($limiter,@([float]0))
    $watch.Restart()
    $paceUntil.Invoke($limiter,@([float]5,$returned))
    $watch.Stop()
    if($limiterType.GetField('Background',$flags).GetValue($limiter) -or $limiterType.GetField('Current',$flags).GetValue($limiter) -ne 0 -or $watch.ElapsedMilliseconds -ge 180){throw 'Did not abort a 5 FPS background wait on foreground return'}
    "PASS: interrupted 200 ms background wait in {0:N1} ms" -f $watch.Elapsed.TotalMilliseconds
    Assert-FrameCap $true 0
    $settings.AdaptiveOutput=$false
    $settings.LimitOriginal=$false
    $window.Invoke($limiter,@([long]80,[long]320,[int]0))
    Assert-FrameCap $true 0
    $settings.FollowRefresh=$true
    Assert-FrameCap $true 36
    $settings.FollowRefresh=$false
    $limiterType.GetMethod('ResetSample',$flags).Invoke($limiter,@($false))
    'PASS: 144 Hz x4 only caps at 36 when explicitly requested'
    $settings.FollowRefresh=$true
    $window.Invoke($limiter,@([long]80,[long]320,[int]0))
    $probeCapacity=$limiterType.GetMethod('ProbeCapacity',$flags)
    $limiterType.GetField('Current',$flags).SetValue($limiter,[float]36)
    foreach($t in 1..3){
        $limiterType.GetField('waited',$flags).SetValue($limiter,[long]([Diagnostics.Stopwatch]::Frequency/3))
        $probeCapacity.Invoke($limiter,@($true,4,144,0,[long]($t*1000)))
    }
    Assert-FrameCap $true 48
    $probeCapacity.Invoke($limiter,@($true,4,144,1,[long]4000))
    Assert-FrameCap $true 36
    $settings.FollowRefresh=$false
    $limiterType.GetMethod('ResetSample',$flags).Invoke($limiter,@($false))
    'PASS: adaptive headroom probe and pressure cancellation'
    $settings.AdaptiveOutput=$true
    $settings.OutputTarget=144
    Assert-FrameCap $true 0
    $window.Invoke($limiter,@([long]80,[long]160,[int]0))
    Assert-FrameCap $true 72
    $window.Invoke($limiter,@([long]80,[long]144,[int]20))
    Assert-FrameCap $true 72
    $window.Invoke($limiter,@([long]8,[long]8,[int]20))
    Assert-FrameCap $true 72
    'PASS: backpressure does not raise the cap'
    Assert-FrameCap $false 0
    $window.Invoke($limiter,@([long]80,[long]144,[int]0))
    Assert-FrameCap $true (144 / 1.93)
    $settings.LimitOriginal=$true
    $settings.OriginalLimit=60
    Assert-FrameCap $true 60
    Assert-FrameCap $false 60
    $settings.OriginalLimit=100
    Assert-FrameCap $true (144 / 1.93)
    $window.Invoke($limiter,@([long]80,[long]80,[int]0))
    Assert-FrameCap $true 100
    $window.Invoke($limiter,@([long]80,[long]160,[int]5))
    Assert-FrameCap $true 72
    $window.Invoke($limiter,@([long]80,[long]80,[int]5))
    Assert-FrameCap $true 100
    $settings.LimitOriginal=$false
    Assert-FrameCap $true 0
    'PASS: adaptive target, raw cap, overlap, stall and startup'
    foreach($fps in 15,20,24,60,120){
        $pace.Invoke($limiter,@([float]0))
        $pace.Invoke($limiter,@([float]$fps))
        $watch=[Diagnostics.Stopwatch]::StartNew()
        for($i=0;$i -lt $fps;$i++){$pace.Invoke($limiter,@([float]$fps))}
        $actual=$fps/$watch.Elapsed.TotalSeconds
        if($actual -lt $fps*.85 -or $actual -gt $fps*1.04){throw "Frame timer $fps measured $actual"}
        "PASS: standalone timer {0} -> {1:N2} Hz" -f $fps,$actual
    }
    # Simulate a 6ms driver wait inside a 16.67ms frame budget.
    $pace.Invoke($limiter,@([float]0))
    $pace.Invoke($limiter,@([float]60))
    $watch.Restart()
    for($i=0;$i -lt 60;$i++){
        [Threading.Thread]::Sleep(6)
        $pace.Invoke($limiter,@([float]60))
    }
    $actual=60/$watch.Elapsed.TotalSeconds
    if($actual -lt 51 -or $actual -gt 63){throw "Overlapping wait measured $actual"}
    "PASS: 60 Hz with simulated driver wait -> {0:N2} Hz" -f $actual
}finally{$limiter.Dispose()}
if($Csv){
    $analyze=$asm.GetType("FramePerfect.Presentation").GetMethod("Analyze",[Reflection.BindingFlags]'NonPublic,Static')
    $lines=[IO.File]::ReadAllLines($Csv)
    $all=[Func[double,bool]]{param($t) return $true}
    $report=$analyze.Invoke($null,@($lines,$GamePid,$all,[UIntPtr]$Address))
    if($report -notmatch 'Independent Flip'){throw $report}
    $report
    $wrong=$analyze.Invoke($null,@($lines,$GamePid,$all,[UIntPtr]1))
    if($wrong -match 'Independent Flip'){throw 'chain filter failed'}
}
