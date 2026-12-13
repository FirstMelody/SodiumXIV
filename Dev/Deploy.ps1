$ErrorActionPreference = 'Stop'
$root = Join-Path $env:APPDATA 'XIVLauncherCN'
$dest = Join-Path $root 'devPlugins\SodiumXIV'
New-Item -ItemType Directory -Force $dest | Out-Null
$dll = Join-Path $dest 'SodiumXIV.dll'
$config = Get-Content -LiteralPath (Join-Path $root 'dalamudConfig.json') -Raw | ConvertFrom-Json -AsHashtable
if (!$config.DevPluginSettings[$dll].AutomaticReloading) { Write-Warning 'SodiumXIV 自动重载未开启' }
$env:DALAMUD_HOME = Join-Path $root 'addon\Hooks\dev'
$env:HTTP_PROXY = $env:HTTPS_PROXY = 'http://127.0.0.1:10808'
dotnet build (Join-Path $PSScriptRoot 'SodiumXIV.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw '编译失败' }
$native = Join-Path $PSScriptRoot 'obj\FsrCheck'
$fg = Join-Path $root 'pluginConfigs\SodiumXIV\FSR'
New-Item -ItemType Directory -Force -Path $fg | Out-Null
$amd='amd_fidelityfx_framegeneration_dx12.dll'
if((Get-FileHash "$native\$amd").Hash -ne 'E6843252F58B0341A0D80F6A20BC0D840643EE95BC48C22CAC08745344577BB6'){throw 'AMD 文件校验失败'}
$hash=(Get-FileHash "$native\FpFg.dll").Hash
if(Test-Path "$fg\$amd"){
    $old=(Get-FileHash "$fg\$amd").Hash
    if($old -eq '02297BEEDD285E822D3A64F314CF00FAF378DCEC0EDC47FF0C4DD71B3A8C2F18'){
        $backup="$fg\versions\4.0.1.2740"
        New-Item -Type Directory -Force $backup | Out-Null
        Copy-Item "$fg\$amd" $backup
        Set-Content "$backup\$amd.sha256" $old
    }elseif($old -ne (Get-FileHash "$native\$amd").Hash){throw '未知 FSR 版本，未覆盖'}
}
if(!(Test-Path "$fg\$amd") -or (Get-FileHash "$fg\$amd").Hash -ne (Get-FileHash "$native\$amd").Hash){
    Copy-Item "$native\$amd" "$fg\$amd.tmp"
    [IO.File]::Move("$fg\$amd.tmp","$fg\$amd",$true)
}
if(!(Test-Path "$fg\$hash.dll")){Copy-Item "$native\FpFg.dll" "$fg\$hash.dll"}
Set-Content "$fg\bridge.sha256" $hash
$xe=Join-Path $PSScriptRoot 'obj\XeSS'
$xeDest=Join-Path $root 'pluginConfigs\SodiumXIV\XeSS'
New-Item -Type Directory -Force $xeDest | Out-Null
$xeHash=(Get-FileHash "$xe\FpXe.dll").Hash
foreach($name in 'libxess.dll','LICENSE.txt',"$xeHash.dll"){
    $src=switch($name){
        'libxess.dll' {"$xe\bin\libxess.dll"}
        'LICENSE.txt' {"$xe\LICENSE.txt"}
        default {"$xe\FpXe.dll"}
    }
    if($name -eq 'libxess.dll' -and (Get-FileHash $src).Hash -ne '251659DD84A3E84DE67C886A4186E01F3ECA49B00641906FE38BB6B807E5D5B7'){throw "XeSS 校验失败"}
    if(!(Test-Path "$xeDest\$name")){Copy-Item $src "$xeDest\$name"}
    if((Get-FileHash "$xeDest\$name").Hash -ne (Get-FileHash $src).Hash){throw "XeSS 部署校验失败 $name"}
}
Set-Content "$xeDest\bridge.sha256" $xeHash
foreach($name in 'libxell.dll','libxess_fg.dll'){
    $expected=if($name -eq 'libxell.dll'){'D2030DCD694FDA8F2EC7E044B13E6DB8F0B56D4BA9113A5EFAD334E3F3DED8C7'}else{'EC5E0C65E075570C6EDE72618BB666D0BE0C2E10B2EA9762C0FE8CB8E375AB27'}
    if((Get-FileHash "$xe\bin\$name").Hash -ne $expected){throw "Intel FG runtime mismatch"}
    if(!(Test-Path "$xeDest\$name")){Copy-Item "$xe\bin\$name" $xeDest}
    if((Get-FileHash "$xeDest\$name").Hash -ne $expected){throw "Intel FG deployment mismatch"}
}
$log = Join-Path $root 'pluginConfigs\SodiumXIV\startup.log'
$start = if (Test-Path $log) { (Get-Item $log).Length } else { 0 }
foreach ($name in 'SodiumXIV.json','SodiumXIV.dll') {
    $src = Join-Path $PSScriptRoot "bin\Release\$name"
    $target = Join-Path $dest $name
    $temp = "$target.$([guid]::NewGuid()).tmp"
    Copy-Item -LiteralPath $src -Destination $temp
    if ((Get-FileHash $src).Hash -ne (Get-FileHash $temp).Hash) { throw "校验失败 $name" }
    [IO.File]::Move($temp,$target,$true)
}
[IO.File]::SetLastWriteTimeUtc($dll,[DateTime]::UtcNow)
$version = [Reflection.AssemblyName]::GetAssemblyName($dll).Version
Write-Output "已部署 $version"
if (Get-Process ffxiv_dx11 -ErrorAction SilentlyContinue) {
    for ($i=0; $i -lt 32; $i++) {
        Start-Sleep -Milliseconds 250
        if ((Test-Path $log) -and (Get-Item $log).Length -gt $start) {
            $stream = [IO.File]::Open($log,'Open','Read','ReadWrite')
            try {
                $stream.Position=$start
                $reader=[IO.StreamReader]::new($stream)
                $recent=$reader.ReadToEnd()
                if ($recent -match 'Dev [0-9.]+ ·' -and $recent -match '画质模块 True · Present True') { Write-Output $recent; return }
            } finally { $stream.Dispose() }
        }
    }
    Write-Warning '未确认热重载，请查看 Dalamud 日志'
}
