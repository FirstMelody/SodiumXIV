param([Reflection.Assembly]$Assembly,$Generation)
$ErrorActionPreference='Stop'
$flags=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$static=[Reflection.BindingFlags]'NonPublic,Static'
$type=$Generation.GetType()
$config=$Assembly.GetType('FramePerfect.Configuration',$true)
$settings=[Activator]::CreateInstance($config)
$modes=$Assembly.GetType('FramePerfect.OutputMode',$true)
$output=$Assembly.GetType('FramePerfect.OutputSettings',$true)
$profile=$Assembly.GetType('FramePerfect.GraphicsPreset',$true)
$device=$Assembly.GetType('FramePerfect.PresetDevice',$true)
$capture=$profile.GetMethod('Capture',$static)
$builtIn=$profile.GetMethod('BuiltIn',$flags)
$forDevice=$profile.GetMethod('ForDevice',$flags)
$readOutput=$output.GetMethod('Read',$static)
$cudaMode=[Enum]::Parse($modes,'CudaFlip')
foreach($json in '{}','{"SmoothNameplates":null}','{"SmoothNameplates":true}','{"SmoothNameplates":false}'){
    $stored=[Text.Json.JsonSerializer]::Deserialize($json,$config,[Text.Json.JsonSerializerOptions]::Default)
    if($readOutput.Invoke($null,@($stored,$cudaMode)).SmoothNameplates -ne ($json -notmatch 'false')){
        throw "Wrong nameplate default or lost opt-out $json"
    }
}
$settings.SmoothNameplates=$false
$settings.OriginalLimit=95
$settings.LimitOriginal=$true
$settings.LimitBackground=$true
$settings.BackgroundLimit=18
$settings.AntiLag2=$false
$settings.CustomScalePercent=73
$settings.ForceXeSS=$true
$original=$capture.Invoke($null,@('团本 A',$settings,[Enum]::Parse($modes,'FsrFlip')))
$renderRatio=$profile.GetMethod('RenderRatio',$flags)
function Get-BuiltInPreset([int]$Index,[int]$Hz,[uint32]$Width=2560,[uint32]$Height=1440,
    [string]$Card='NVIDIA GeForce RTX 3070 Laptop GPU',[int]$MiB=8192,[bool]$Flip=$true){
    $target=[Activator]::CreateInstance($device,@($Card,($Card -match 'RTX'),$Flip,$Hz,$Width,$Height,$MiB))
    $builtIn.Invoke($original,@($Index,$target))
}
foreach($hz in 60,75,89,90,99,100,120,144,159,160,240,360,480){
    $quality=Get-BuiltInPreset 0 $hz
    $balance=Get-BuiltInPreset 1 $hz
    $smooth=Get-BuiltInPreset 2 $hz
    $latency=Get-BuiltInPreset 3 $hz
    if($quality.Mode.ToString() -ne 'Custom' -or $quality.Output.Generation -or $quality.XeMode -ne 2){throw "quality $hz"}
    if($balance.Mode.ToString() -ne 'Quality' -or $balance.Output.Generation -ne ($hz -ge 100) -or
       $balance.Output.Multiplier -ne 2 -or $balance.Output.Cadence.ToString() -ne 'Balanced'){throw "balance $hz"}
    if($smooth.Output.Generation -ne ($hz -ge 90) -or $smooth.Output.FollowRefresh -ne ($hz -ge 90) -or
       ($smooth.Output.Multiplier -eq 0) -ne ($hz -ge 160) -or
       $smooth.Output.Cadence.ToString() -ne 'Smooth'){throw "smooth $hz"}
    if($latency.Output.Generation -or $latency.Output.Limit -or !$latency.EarlyWait -or
       $latency.Output.FollowRefresh -or $latency.Output.Cadence.ToString() -ne 'LowLatency'){throw "latency $hz"}
    foreach($p in $quality,$balance,$smooth,$latency){
        if($p.ForceXeSS -or $p.Model.ToString() -ne 'K' -or !$p.Output.Streamline -or !$p.Output.Cuda){
            throw "RTX 3070 must recommend DLSS K and CUDA XeFG even when generation is off ($hz)"
        }
        if($p.Output.Target -ne $hz -or $p.AntiLag -or !$p.Output.Protect -or !$p.Output.BalanceQueue -or
           $p.Output.SmoothNameplates -ne $false){throw "preset overwrote protections or opt-outs $hz"}
    }
}
$gpuCases=@(
    @('NVIDIA GeForce RTX 2060 SUPER','K','CudaFlip'),
    @('GeForce RTX 3070 Laptop GPU','K','CudaFlip'),
    @('NVIDIA GeForce RTX 4070 Ti SUPER','M','CudaFlip'),
    @('NVIDIA GeForce RTX 4090 Laptop GPU','M','CudaFlip'),
    @('GeForce RTX 5060 Ti','M','CudaFlip'),
    @('NVIDIA GeForce RTX 5090 D V2','M','CudaFlip'),
    @('AMD Radeon RX 7800 XT','Game','IntelFlip'),
    @('Intel Arc B580','Game','IntelFlip'),
    @('NVIDIA GeForce GTX 1660 SUPER','Game','IntelFlip')
)
$screenCases=@(
    @(1280,720,100,100,100,100),@(1600,900,100,100,100,100),
    @(1920,1080,100,76.9,66.7,66.7),@(1920,1200,100,76.9,66.7,66.7),
    @(2560,1440,76.9,66.7,58,58),@(5120,1440,76.9,66.7,58,58),
    @(3200,1800,66.7,58,50,50),@(3840,2160,66.7,50,33.3,50),
    @(5120,2880,50,33.3,33.3,33.3),@(7680,4320,50,33.3,33.3,33.3)
)
foreach($gpu in $gpuCases){
    foreach($screen in $screenCases){
        foreach($index in 0..3){
            $p=Get-BuiltInPreset $index 240 $screen[0] $screen[1] $gpu[0]
            $label="$($gpu[0]) $($screen[0])x$($screen[1]) preset $index"
            $rtx=$gpu[1] -ne 'Game'
            $expected=$screen[$index+2]
            $model=$gpu[1]
            if($expected -eq 33.3){
                if($model -eq 'M'){$model='L'}else{$expected=43.5}
            }
            if(!$rtx -and $expected -eq 58){$expected=58.8}
            $actual=$renderRatio.Invoke($p,@($rtx))*100
            if([Math]::Abs($actual-$expected) -gt 0.1 -or $p.Model.ToString() -ne $model -or $p.ForceXeSS){
                throw "$label expected $model $expected%, got $($p.Model) $actual%"
            }
            if(($index -in 1,2) -and $output.GetProperty("Mode",$flags).GetValue($p.Output).ToString() -ne $gpu[2]){throw "$label wrong generation engine"}
            if(!$rtx -and (!$p.Output.Intel -or $p.Output.XeMultiplier -ne 2 -or $p.Output.Streamline)){
                throw "$label must use stock XeFG"
            }
        }
    }
}
'PASS: GPU presets on 9 cards, 10 output sizes and 4 preferences (360 combinations)'
$startup=$device.GetMethod('ApplyStartupScale',$flags)
foreach($case in @(
    @('GeForce RTX 5050',1080,80,'M'),
    @('NVIDIA GeForce RTX 5060 Ti',1080,80,'M'),
    @('GeForce RTX 5070',1080,100,'M'),
    @('NVIDIA GeForce RTX 5070 Ti Laptop GPU',1080,100,'M'),
    @('GeForce RTX 5080',1440,85,'M'),
    @('GeForce RTX 5090 D V2',2160,66.7,'M'),
    @('GeForce RTX 5060',1440,76.9,'M'),
    @('NVIDIA RTX 5000 Ada Generation',1080,80,'NvidiaDefault'),
    @('GeForce RTX 4070 Ti SUPER',2160,58,'M'),
    @('GeForce RTX 3070 Laptop GPU',1009,80,'K'),
    @('GeForce RTX 2060',900,100,'K'),
    @('AMD Radeon RX 7800 XT',1080,80,'Game'),
    @('Intel Arc B580',1440,76.9,'Game'),
    @('NVIDIA GeForce GTX 1660 SUPER',2160,58.8,'Game')
)){
    $card,$height,$expected,$model=$case
    $rtx=$model -ne 'Game'
    $target=[Activator]::CreateInstance($device,@($card,$rtx,$true,144,[uint32]($height*16/9),[uint32]$height,8192))
    $c=[Text.Json.JsonSerializer]::Deserialize('{"Mode":0,"Enabled":false,"Preset":-1,"LockResolution":false,"XeSpatialLock":false,"Sharpness":0.25}',$config)
    if(!$startup.Invoke($target,@($c)) -or !$c.StartupScaleApplied -or $c.Sharpness -ne .25){throw "Startup migration $card"}
    $profileNow=$capture.Invoke($null,@('startup',$c,$cudaMode))
    $percent=$renderRatio.Invoke($profileNow,@($rtx))*100
    if([Math]::Abs($percent-$expected) -gt .1 -or $c.Preset.ToString() -ne $model -or
       ($rtx -and (!$c.Enabled -or !$c.LockResolution)) -or (!$rtx -and (!$c.XeSpatialLock -or $c.Enabled))){
        throw "$card $height expected $expected% $model, got $percent% $($c.Preset)"
    }
    $c.Mode=0
    $c.XeSpatialMode=0
    $saved=[Text.Json.JsonSerializer]::Serialize($c,$config)
    $reloaded=[Text.Json.JsonSerializer]::Deserialize($saved,$config)
    if($startup.Invoke($target,@($reloaded)) -or $reloaded.Mode -ne 0 -or $reloaded.XeSpatialMode -ne 0){throw "Reapplied $card"}
}
$target=[Activator]::CreateInstance($device,@('GeForce RTX 5070',$true,$true,144,1920u,1080u,8192))
$unready=[Activator]::CreateInstance($device,@('GeForce RTX 5070',$true,$true,144,0u,0u,8192))
$c=[Text.Json.JsonSerializer]::Deserialize('{"Mode":0,"Preset":11,"Enabled":true,"ForceXeSS":true}',$config)
if($startup.Invoke($unready,@($c)) -or $c.StartupScaleApplied){throw 'Migrated before display detection'}
if(!$startup.Invoke($target,@($c)) -or $c.Mode.ToString() -ne 'Dlaa' -or !$c.ForceXeSS -or $c.Preset.ToString() -ne 'K'){
    throw 'Model-only override lost'
}
$c=[Text.Json.JsonSerializer]::Deserialize('{"Mode":100,"CustomScalePercent":73,"LockResolution":false,"Preset":11,"Enabled":true}',$config)
if($startup.Invoke($target,@($c)) -or !$c.StartupScaleApplied -or $c.CustomScalePercent -ne 73 -or $c.LockResolution -or
   $c.Mode.ToString() -ne 'Custom' -or $c.Preset.ToString() -ne 'K'){throw 'Manual DLSS override lost'}
$target=[Activator]::CreateInstance($device,@('Intel Arc B580',$false,$true,144,1920u,1080u,8192))
$c=[Text.Json.JsonSerializer]::Deserialize('{"XeSpatialMode":8,"XeSpatialPercent":71,"XeSpatialLock":false}',$config)
if($startup.Invoke($target,@($c)) -or !$c.StartupScaleApplied -or $c.XeSpatialPercent -ne 71 -or $c.XeSpatialLock -or
   $c.XeSpatialMode -ne 8){throw 'Manual XeSS override lost'}
'PASS: startup DLSS/XeSS scaling, tier thresholds, existing overrides and one-time migration'
$small=Get-BuiltInPreset 2 240 1920 1080 'GeForce RTX 2060' 6144
if($small.Output.Flow -ne 0 -or $small.Output.Multiplier -ne 2){throw 'Small card should use coarse CUDA flow and x2'}
$unknown=Get-BuiltInPreset 2 240 3840 2160 'NVIDIA RTX 5000 Ada Generation'
if($unknown.Output.Generation -or $unknown.Model.ToString() -ne 'NvidiaDefault'){throw 'Unknown RTX must not assume GeForce support'}
$optOut=Get-BuiltInPreset 2 240 -Flip $false
if($optOut.Output.Flip -or $optOut.Output.Generation){throw 'Flip opt-out lost'}
if(!$original.ForceXeSS -or $original.Percent -ne 73){throw 'Personal options changed'}
if($null -ne $original.Nr -or $null -ne $original.Light){throw 'Implicit effects'}
# Built-in presets recommend DLSS on RTX, but must not undo FSR elsewhere.
$settings.ForceXeSS=$false
$settings.FsrUpscaling=$true
$withXe=$original
$original=$capture.Invoke($null,@('FSR',$settings,[Enum]::Parse($modes,'FsrFlip')))
if(!$original.FsrUpscaling -or $original.ForceXeSS -or $withXe.FsrUpscaling){throw 'Preset lost the FSR upscaler'}
foreach($index in 0..3){
    if((Get-BuiltInPreset $index 144).FsrUpscaling -or
       !(Get-BuiltInPreset $index 144 2560 1440 'AMD Radeon RX 7800 XT').FsrUpscaling){throw "FSR upscaler in built-in preset $index"}
}
$original=$withXe
$settings.FsrUpscaling=$false
$settings.ForceXeSS=$true
'PASS: built-in presets keep the chosen upscaler without RTX'
$original.Nr=[Activator]::CreateInstance($Assembly.GetType('FramePerfect.NrProfile'),@($true,"[SodiumNR]`nNRStyle=1",$false))
$original.Light=[Activator]::CreateInstance($Assembly.GetType('FramePerfect.LightProfile'),@($true,'LWPRESET1:test',3))
$recommended=Get-BuiltInPreset 1 144
if($null -ne $recommended.Nr -or $null -ne $recommended.Light){throw 'Built-in preset inherited personal effects'}
$settings.GraphicsPresets.Add($original)
$settings.PreviousPreset=$smooth
$json=[Text.Json.JsonSerializer]::Serialize($settings,$config,[Text.Json.JsonSerializerOptions]::Default)
$copy=[Text.Json.JsonSerializer]::Deserialize($json,$config,[Text.Json.JsonSerializerOptions]::Default)
if(!$original.Equals($copy.GraphicsPresets[0]) -or !$smooth.Equals($copy.PreviousPreset)){throw 'Preset roundtrip'}
$normal=$forDevice.Invoke($copy.GraphicsPresets[0],@($true,$true,165))
if(!$normal.Nr.Equals($original.Nr) -or !$normal.Light.Equals($original.Light)){throw 'Effects lost on monitor change'}
if($normal.Output.Target -ne 165 -or $normal.Output.Original -ne 95){throw 'Preset monitor change'}
if(!$normal.Output.LimitBackground -or $normal.Output.BackgroundLimit -ne 18){throw 'Preset lost background frame cap'}
'PASS: quality, balanced, smooth and latency presets, 13 refresh rates, VRAM, opt-outs and JSON'

# Exercise the same persistence path as both the command and the Apply button.
$stage=$type.GetMethod('StageOutput',$flags)
$finish=$type.GetMethod('FinishOutput',$flags)
$apply=$type.GetMethod('ApplyPending',$flags)
$type.GetProperty('Rtx',$flags).SetValue($Generation,$true)
$type.GetField('hasAdapter',$flags).SetValue($Generation,$true)
$candidate=$output.GetMethod('Read',$static).Invoke($null,@($settings,[Enum]::Parse($modes,'DlssFlip')))
$stage.Invoke($Generation,@($candidate,$settings))
if($settings.PreferStreamline -or $null -ne $finish.Invoke($Generation,@($settings))){throw 'Premature config write'}
$task=$type.GetField('dlssCheck',$flags).GetValue($Generation)
try{$task.GetAwaiter().GetResult()|Out-Null}catch{if($_.Exception.GetBaseException() -isnot [IO.IOException]){throw}}
$apply.Invoke($Generation,@())
if($false -ne $finish.Invoke($Generation,@($settings)) -or $settings.PreferStreamline -or
   [Text.Json.JsonSerializer]::Serialize($settings,$config,[Text.Json.JsonSerializerOptions]::Default) -cne $json){
    throw 'Failed request changed saved output'
}
$candidate=$output.GetMethod('Read',$static).Invoke($null,@($settings,[Enum]::Parse($modes,'Native')))
$stage.Invoke($Generation,@($candidate,$settings))
$apply.Invoke($Generation,@())
if($true -ne $finish.Invoke($Generation,@($settings)) -or $settings.PreferGeneration -or
   $null -ne $finish.Invoke($Generation,@($settings))){throw 'Successful request was not committed exactly once'}
'PASS: validation failure preserves startup config and successful manual mode commits once'
$manager=$type.GetField('Runtimes',$flags).GetValue($Generation)
$bundle=$manager.GetType().GetField('Fsr',$flags).GetValue($manager)
$bundle.GetType().GetField('Installed',$flags).SetValue($bundle,$true)
$candidate=$output.GetMethod('Read',$static).Invoke($null,@($settings,[Enum]::Parse($modes,'FsrFlip')))
$stage.Invoke($Generation,@($candidate,$settings))
$apply.Invoke($Generation,@())
$type.GetField('InWorld',$flags).SetValue($Generation,$true)
$type.GetField('showing',$flags).SetValue($Generation,$true)
if($null -ne $finish.Invoke($Generation,@($settings)) -or $settings.PreferGeneration){throw 'Plain frames accepted as generated'}
$type.GetMethod('CancelSettings',$flags).Invoke($Generation,@($settings))
$apply.Invoke($Generation,@())
if($null -ne $finish.Invoke($Generation,@($settings)) -or $settings.PreferGeneration){throw 'Cancellation persisted settings'}
$stage.Invoke($Generation,@($candidate,$settings))
$apply.Invoke($Generation,@())
$type.GetField('showing',$flags).SetValue($Generation,$true)
$type.GetField('confirmedGeneration',$flags).SetValue($Generation,$true)
if($true -ne $finish.Invoke($Generation,@($settings)) -or !$settings.PreferGeneration){throw 'First generated frame did not confirm'}
'PASS: deferred generation, cancellation and first confirmed frame'
