param([switch]$PrepareOnly)
$ErrorActionPreference='Stop'
$proxyArgs=if($env:GITHUB_ACTIONS -eq 'true'){@()}else{@('-x','http://127.0.0.1:10808')}
$dest=Join-Path $PSScriptRoot '..\obj\XeSS'
$rev='de0fb9c1c510661c571164e1418ceca8101dab69'
$files=@{
    'inc/xess/xess.h'='D6F09F2DFA7050C09C679FBADA2281CEF421CDB14A51AFD94EFD9AC366D71677'
    'inc/xess/xess_d3d12.h'='E740A3FC97E3E42FAF7B3CBF23D64C5484A297E70523FC44B98433D31774FB98'
    'bin/libxess.dll'='251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7'
    'LICENSE.txt'='784BE42C39A4A4D03CF85D88E15E59D75828FCA773CE45B8DBFFFBD7EAF208DF'
}
foreach($name in $files.Keys){
    $file=Join-Path $dest $name
    if(!(Test-Path $file)){
        New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
        curl.exe @proxyArgs -fsSL --retry 2 --max-time 180 "https://raw.githubusercontent.com/intel/xess/$rev/$name" -o "$file.part"
        if($LASTEXITCODE -ne 0 -or (Get-FileHash "$file.part").Hash -ne $files[$name]){throw "XeSS 下载校验失败 $name"}
        Move-Item -LiteralPath "$file.part" -Destination $file
    }
    if((Get-FileHash $file).Hash -ne $files[$name]){throw "XeSS 文件校验失败 $name"}
}
& "$PSScriptRoot\TestFG.ps1" -PrepareOnly
if($PrepareOnly){return}
& "$PSScriptRoot\Build.cmd"
if($LASTEXITCODE){throw "XeSS 构建或像素检查失败"}
