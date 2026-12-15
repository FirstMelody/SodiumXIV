param([switch]$Gpu)
$ErrorActionPreference='Stop'
$dev=Split-Path $PSScriptRoot
$dir=Join-Path $dev 'obj/XeMfg'
New-Item -ItemType Directory -Force $dir|Out-Null
$asm=[Reflection.Assembly]::LoadFrom("$dev/bin/Release/SodiumXIV.dll")
$t=$asm.GetType('FramePerfect.XeMfgPrograms',$true)
$flags=[Reflection.BindingFlags]'Public,NonPublic,Instance'
$model=$t.GetConstructors($flags)[0].Invoke(@([string]$dir))
$extract=$t.GetMethod('Extract',[Reflection.BindingFlags]'NonPublic,Static')
$archive="$dir/MFGUnlocker-v1.7.3.zip"
if(!(Test-Path $archive)){
    Invoke-WebRequest 'https://github.com/dashdogy/MFG-Unlocker/releases/download/v1.7.3/MFGUnlocker-v1.7.3.zip' -OutFile $archive
}
$bytes=[IO.File]::ReadAllBytes($archive)
$data=$extract.Invoke($null,(,$bytes))
$bytes[0]=0
$rejected=$false
try{$extract.Invoke($null,(,$bytes))|Out-Null}catch{$rejected=$true}
if(!$rejected){throw 'Altered download accepted'}
[IO.File]::WriteAllBytes("$dir/programs.dat",$data)
$t.GetField('Installed',$flags).SetValue($model,$true)
$t.GetMethod('Prepare',$flags).Invoke($model,@([string](Resolve-Path "$dev/obj/XeSS/bin").Path))
'PASS: XeMFG archive integrity, DXIL extraction, isolated Intel runtime'
if($Gpu){
    & "$dev/FsrCheck/TestCombo.cmd" mfg
    if($LASTEXITCODE){throw "XeMFG D3D12 probe failed $LASTEXITCODE"}
}
