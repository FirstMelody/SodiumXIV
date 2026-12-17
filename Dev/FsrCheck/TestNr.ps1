param([string]$ReShadeIni)
$ErrorActionPreference='Stop'
$lib=if($env:DALAMUD_LIB_PATH){$env:DALAMUD_LIB_PATH}else{Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'}
foreach($name in 'TerraFX.Interop.Windows','Dalamud.Bindings.ImGui','FFXIVClientStructs','Dalamud'){
    [void][Reflection.Assembly]::LoadFrom("$lib\$name.dll")
}
$package=(Resolve-Path "$PSScriptRoot/../bin/Release/SodiumXIV").Path
$asm=[Reflection.Assembly]::LoadFrom("$package/SodiumXIV.dll")
$type=$asm.GetType('FramePerfect.FrameGeneration',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$labels=$asm.GetType('FramePerfect.NrLabels',$true).GetField('All',[Reflection.BindingFlags]'NonPublic,Static').GetValue($null)
foreach($key in $labels.Keys){
    if($labels[$key].Item2 -notmatch '[\u4e00-\u9fff]'){throw "Untranslated key $key"}
}
if($ReShadeIni){
    $section=$false
    $count=0
    foreach($line in Get-Content -LiteralPath $ReShadeIni){
        if($line.StartsWith('[')){$section=$line -eq '[RenoDX.DLSS5]'}
        if($section -and $line -match '^(NR\w+|NeuralUplift)=([-+0-9.eE]+)$'){
            if(!$labels.ContainsKey($Matches[1])){throw "Missing label $($Matches[1])"}
            $count++
        }
    }
    if(!$count){throw 'No NR settings found'}
    "PASS Chinese labels for $count numeric settings"
}
$fg=$type.GetConstructors($flags)[0].Invoke(@($package,[Action[string]]{param($line)}))
$dir=New-Item -ItemType Directory -Force "$PSScriptRoot/../obj/NrTest"
Push-Location $dir
try{
    cmd.exe /d /c 'call ..\..\NativeToolchain.cmd && cl /nologo /std:c++20 /EHsc /DNOMINMAX ..\..\FsrCheck\TestAdaptive.cpp && .\TestAdaptive.exe && cl /nologo /std:c++20 /EHsc /DNOMINMAX /LD ..\..\FsrCheck\MockNr.cpp /link /OUT:renodx-dlss5.addon64'
    if($LASTEXITCODE){throw 'Native tests failed'}
    $mock=[Runtime.InteropServices.NativeLibrary]::Load("$dir\renodx-dlss5.addon64")
    '[RenoDX.DLSS5]','NRIntensity=1','NRResolutionScale=1','NRFollowInputRes=0','NRHookPoint=0','NRRuntimePath=unused' | Set-Content mock.ini
    $master=$type.GetMethod('NrMaster',$flags)
    if($master.Invoke($fg,@($mock,1,117)) -ne -1){throw 'Unknown provider accepted'}
    $read=$type.GetMethod('NrRead',$flags)
    $write=$type.GetMethod('NrApply',$flags)
    $argsRead=@($mock,$mock,"$dir\mock.ini")
    $rows=$read.Invoke($fg,$argsRead)
    $old=$read.Invoke($fg,$argsRead)
    if($rows.Count -ne 4){throw "Expected four settings, got $($rows.Count)"}
    $edit=$rows[0].GetType().GetField('Edit',$flags)
    foreach($row in $rows[0..1]){
        $edit.SetValue($row,[float]0.75)
        if(!$write.Invoke($fg,@($mock,$mock,$row))){throw 'Write failed'}
    }
    $edit.SetValue($old[1],[float]0.5)
    if($write.Invoke($fg,@($mock,$mock,$old[1]))){throw 'Overwrote external change'}
    foreach($row in ($read.Invoke($fg,$argsRead))[0..1]){
        if($edit.GetValue($row) -ne 0.75){throw 'Readback failed'}
    }
    foreach($ratio in 1,.75,.67,.58,.5){
        $follow=[float]($ratio -eq 1)
        $edit.SetValue($rows[1],[float]$ratio)
        $edit.SetValue($rows[2],$follow)
        foreach($row in $rows[1..2]){
            if(!$write.Invoke($fg,@($mock,$mock,$row))){throw 'NR resolution write failed'}
        }
        $check=$read.Invoke($fg,$argsRead)
        if($edit.GetValue($check[1]) -ne [float]$ratio -or $edit.GetValue($check[2]) -ne $follow){throw 'Resolution readback failed'}
    }
    'PASS NR follow input and fixed resolution pairs'
    $stage=$rows[3].GetType().GetMethod('StageOrder',[Reflection.BindingFlags]'Static,NonPublic')
    foreach($next in 1,0){
        if(!$stage.Invoke($null,@($rows[3],$rows[1],$rows[2],$next))){throw 'Order preset rejected'}
        foreach($row in $rows[1..3]){
            if(!$write.Invoke($fg,@($mock,$mock,$row))){throw 'Order write failed'}
        }
        $check=$read.Invoke($fg,$argsRead)
        if($edit.GetValue($check[1]) -ne 1 -or $edit.GetValue($check[2]) -ne $next -or $edit.GetValue($check[3]) -ne $next){throw 'Order readback failed'}
    }
    'PASS pre-SR preset and post-SR restoration'
    [Runtime.InteropServices.NativeLibrary]::Free($mock)
    if($write.Invoke($fg,@($mock,$mock,$rows[0]))){throw 'Accepted unloaded provider'}
    'PASS packaged NR live and startup controls, stale config and unload'
}finally{Pop-Location;$fg.Dispose()}
