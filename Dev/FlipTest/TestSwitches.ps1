param([string]$Csv,[int]$GamePid,[UInt64]$Address)
$ErrorActionPreference='Stop'
$lib=Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'
foreach($name in 'Dalamud.Bindings.ImGui','FFXIVClientStructs','Dalamud'){
    [void][Reflection.Assembly]::LoadFrom("$lib\$name.dll")
}
$asm=[Reflection.Assembly]::LoadFrom("$PSScriptRoot\..\bin\Release\SodiumXIV.dll")
$type=$asm.GetType("FramePerfect.FrameGeneration",$true)
$static=[Reflection.BindingFlags]'NonPublic,Static'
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
$resolve=$limiterType.GetMethod("Resolve",$flags)
$observe=$limiterType.GetMethod("Observe",$flags)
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
    $observe.Invoke($limiter,@([long]80,[long]160))
    Assert-FrameCap $true 72
    Assert-FrameCap $false 0
    $observe.Invoke($limiter,@([long]80,[long]144))
    Assert-FrameCap $true (144 / 1.93)
    $settings.LimitOriginal=$true
    $settings.OriginalLimit=60
    Assert-FrameCap $true 60
    Assert-FrameCap $false 60
    $settings.OriginalLimit=100
    Assert-FrameCap $true (144 / 1.93)
    $observe.Invoke($limiter,@([long]80,[long]80))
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
