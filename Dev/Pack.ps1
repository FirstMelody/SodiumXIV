$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$env:DALAMUD_HOME = Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'
dotnet build (Join-Path $root 'SodiumXIV.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw '编译失败' }

$stage = Join-Path $root 'bin\Release\SodiumXIV'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
foreach ($name in 'SodiumXIV.dll', 'SodiumXIV.json', 'SodiumXIV.deps.json') {
    Copy-Item (Join-Path $root "bin\Release\$name") $stage
}

# Native bridges: the plugin copies these from its own folder into pluginConfigs on first load.
$native = Join-Path $root 'obj\FsrCheck'
$amd = 'amd_fidelityfx_framegeneration_dx12.dll'
if ((Get-FileHash (Join-Path $native $amd)).Hash -ne 'E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6') { throw 'AMD 文件校验失败' }
$fgHash = (Get-FileHash (Join-Path $native 'FpFg.dll')).Hash
$fg = Join-Path $stage 'FSR'
New-Item -ItemType Directory -Force $fg | Out-Null
Copy-Item (Join-Path $native $amd) $fg
Copy-Item (Join-Path $native 'FpFg.dll') (Join-Path $fg "$fgHash.dll")
Set-Content (Join-Path $fg 'bridge.sha256') $fgHash

$xe = Join-Path $root 'obj\XeSS'
$xeDll = Join-Path $xe 'bin\libxess.dll'
if ((Get-FileHash $xeDll).Hash -ne '251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7') { throw 'XeSS 校验失败' }
$xeHash = (Get-FileHash (Join-Path $xe 'FpXe.dll')).Hash
$xeDest = Join-Path $stage 'XeSS'
New-Item -ItemType Directory -Force $xeDest | Out-Null
Copy-Item $xeDll $xeDest
Copy-Item (Join-Path $xe 'LICENSE.txt') $xeDest
Copy-Item (Join-Path $xe 'FpXe.dll') (Join-Path $xeDest "$xeHash.dll")
Set-Content (Join-Path $xeDest 'bridge.sha256') $xeHash

foreach($item in @{
    'libxess_fg.dll'='EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27'
    'libxell.dll'='D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7'
}.GetEnumerator()){
    $path=Join-Path "$xe\bin" $item.Key
    if((Get-FileHash $path).Hash -ne $item.Value){throw "Intel runtime mismatch"}
    Copy-Item $path $xeDest
}
Copy-Item "$root\AMD-LICENSE.md" $fg
Copy-Item "$root\..\assets\icon.png" $stage
Copy-Item "$root\..\README.md" $stage
$zip = Join-Path $root 'bin\Release\SodiumXIV.zip' 
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip -Force
"已打包 $zip（$([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB）"
