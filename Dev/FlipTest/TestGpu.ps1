$ErrorActionPreference='Stop'
$dev=Split-Path $PSScriptRoot
$a=[Reflection.Assembly]::LoadFrom("$dev/bin/Release/SodiumXIV.dll")
$t=$a.GetType('FramePerfect.GpuLoad',$true)
$flags=[Reflection.BindingFlags]'NonPublic,Instance'
$g=[Activator]::CreateInstance($t,$true)
$observe=$t.GetMethod('Observe',$flags)
foreach($n in 99,98,97,96,80,96,96,96,96){
    if($observe.Invoke($g,@($n))){throw "early warning"}
}
foreach($n in 97,75,70){if(!$observe.Invoke($g,@($n))){throw "warning lost"}}
if($observe.Invoke($g,@(70))){throw "warning persisted"}
'PASS: GPU threshold and recovery'
$root=[IO.Directory]::CreateTempSubdirectory('SodiumGpuTest-')
try{
    $dir=New-Item -ItemType Directory "$($root.FullName)/FSR"
    $source="$dev/bin/Release/SodiumXIV/FSR"
    $hash=(Get-Content "$source/bridge.sha256" -Raw).Trim()
    Copy-Item "$source/$hash.dll","$source/bridge.sha256" $dir.FullName
    $old=[IO.File]::ReadAllBytes("$source/$hash.dll")
    $old[-1]=$old[-1] -bxor 1
    $id=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($old))
    $path=Join-Path $dir.FullName "$id.dll"
    [IO.File]::WriteAllBytes($path,$old)
    $unknown=Join-Path $dir.FullName ('0'*64+'.dll')
    [IO.File]::WriteAllBytes($unknown,$old)
    $run=$a.GetType('FramePerfect.RuntimeCleanup').GetMethod('Run',[Reflection.BindingFlags]'NonPublic,Static')
    $lock=[IO.File]::OpenRead($path)
    try{if($run.Invoke($null,@($root.FullName)) -ne 0){throw 'locked file removed'}}finally{$lock.Dispose()}
    if($run.Invoke($null,@($root.FullName)) -ne $old.Length -or (Test-Path $path) -or !(Test-Path $unknown) -or !(Test-Path "$($dir.FullName)/$hash.dll")){throw 'cleanup failed'}
    'PASS: stale bridge cleanup, active, locked and unknown files retained'
}finally{
    if($root.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $root.Name.StartsWith('SodiumGpuTest-')){$root.Delete($true)}
}
