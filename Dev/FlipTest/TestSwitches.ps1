param([string]$Csv,[int]$GamePid,[UInt64]$Address)
$ErrorActionPreference='Stop'
$lib=if($env:DALAMUD_LIB_PATH){$env:DALAMUD_LIB_PATH}else{Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'}
foreach($name in 'Dalamud.Bindings.ImGui','FFXIVClientStructs','Dalamud'){
    [void][Reflection.Assembly]::LoadFrom("$lib\$name.dll")
}
$asm=[Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\bin\Release\SodiumXIV.dll")
$type=$asm.GetType("FramePerfect.FrameGeneration",$true)
$static=[Reflection.BindingFlags]'NonPublic,Static'
$blob=$asm.GetType('FramePerfect.RuntimeManager+Bundle',$true).GetMethod('Blob',$static)
$package="$PSScriptRoot\..\bin\Release\SodiumXIV"
$actualHash=$blob.Invoke($null,@("$package\FSR\amd_fidelityfx_framegeneration_dx12.dll",[Threading.CancellationToken]::None))
if($actualHash -ne '445674331676665f18b5acd1b3c8621629cb0e75'){throw 'Streaming Git blob mismatch'}
'PASS: streaming hash against AMD SDK v2.4.0'
$modeType=$asm.GetType('FramePerfect.ReflexMode',$true)
$effective=$asm.GetType('FramePerfect.FramePacing',$true).GetMethod('EffectiveMode',$static)
foreach($mode in [Enum]::GetValues($modeType)){
    if([int]$effective.Invoke($null,@($mode,$true)) -ne 0){throw 'Reflex must yield to XeLL'}
    if($effective.Invoke($null,@($mode,$false)) -ne $mode){throw 'Reflex preference was lost'}
}
'PASS: XeLL exclusivity and Reflex preference'
$identify=$type.GetMethod('IsRtx',$static)
$choose=$type.GetMethod('ChooseXe',$static)
foreach($case in @(@(0x10de,'NVIDIA GeForce RTX 3070 Laptop GPU',$true),@(0x10de,'NVIDIA GeForce GTX 1080',$false),@(0x1002,'AMD Radeon RX 7800 XT',$false),@(0x8086,'Intel Arc A770',$false))){
    $rtx=$identify.Invoke($null,@([uint32]$case[0],$case[1]))
    if($rtx -ne $case[2]){throw 'Adapter classification failed'}
    if($choose.Invoke($null,@($false,$rtx,[byte]2)) -eq $rtx){throw 'Auto selection failed'}
    if(!$choose.Invoke($null,@($true,$rtx,[byte]2))){throw 'Manual XeSS selection failed'}
    if(!$choose.Invoke($null,@($false,$rtx,[byte]1))){throw 'Spatial fallback failed'}
}
'PASS: adapter routing'
$flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$ctor=$type.GetConstructors($flags)[0]
$instance=$ctor.Invoke(@($PSScriptRoot,[Action[string]]{param($line) [Console]::WriteLine($line)}))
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
$live=$ctor.Invoke(@("$PSScriptRoot\..\bin\Release\SodiumXIV",[Action[string]]{param($line)}))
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
$guard=$type.GetMethod('SetCaptureConflict',$flags)
$guard.Invoke($live,@($true))
foreach($name in 'Fsr','FsrFlip','IntelFlip'){
    $request.Invoke($live,@([Enum]::Parse($modes,$name),$false))
    $apply.Invoke($live,@())
    if($actualMode.GetValue($live).ToString() -ne 'Native'){throw "CleanWindow allowed $name"}
}
$guard.Invoke($live,@($false))
$request.Invoke($live,@([Enum]::Parse($modes,'FsrFlip'),$false))
$apply.Invoke($live,@())
if(!$active.GetValue($live)){throw 'Manual recovery failed'}
$guard.Invoke($live,@($true))
$apply.Invoke($live,@())
if($active.GetValue($live)){throw 'Late CleanWindow load did not request shutdown'}
$guard.Invoke($live,@($false))
'PASS: CleanWindow conflict, late load and manual recovery'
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
$label=$type.GetProperty("AutoLabel",$flags)
foreach($channel in 1,2){
    $type.GetField("currentChannel",$flags).SetValue($instance,[byte]$channel)
    $expected=if($channel -eq 1){'XeSS'}else{'DLSS'}
    if($label.GetValue($instance) -notmatch $expected){throw "Wrong label for channel $channel"}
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
foreach($case in @(@(1100,100,150,1040,1150),@(1100,100,50,1040,1050),@(0,100,50,1040,1040))){
    if($retarget.Invoke($null,@([long]$case[0],[long]$case[1],[long]$case[2],[long]$case[3])) -ne $case[4]){throw 'Frame deadline retarget failed'}
}
'PASS: changing the target preserves frame cadence'
$window=$limiterType.GetMethod('ObserveWindow',$flags)
$resolve=$limiterType.GetMethod("Resolve",$flags)
$pace=$limiterType.GetMethod("Pace",$flags)
function Assert-FrameCap([bool]$generating,[double]$expected){
    $cap=$resolve.Invoke($limiter,@($settings,$generating))
    if([Math]::Abs($cap-$expected) -gt 0.01){throw "Expected $expected FPS, got $cap"}
}
try{
    Assert-FrameCap $true 0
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
    foreach($fps in 60,120){
        $pace.Invoke($limiter,@([float]0))
        $pace.Invoke($limiter,@([float]$fps))
        $watch=[Diagnostics.Stopwatch]::StartNew()
        for($i=0;$i -lt $fps;$i++){$pace.Invoke($limiter,@([float]$fps))}
        $actual=$fps/$watch.Elapsed.TotalSeconds
        if($actual -lt $fps*.85 -or $actual -gt $fps*1.04){throw "Frame timer $fps measured $actual"}
        "PASS: standalone timer {0} -> {1:N2} Hz" -f $fps,$actual
    }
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
