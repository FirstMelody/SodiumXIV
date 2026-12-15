$ErrorActionPreference = 'Stop'
$root = Join-Path $env:APPDATA 'XIVLauncherCN'
$dest = Join-Path $root 'devPlugins\SodiumXIV'
New-Item -ItemType Directory -Force $dest | Out-Null
$dll = Join-Path $dest 'SodiumXIV.dll'
$config = Get-Content -LiteralPath (Join-Path $root 'dalamudConfig.json') -Raw | ConvertFrom-Json -AsHashtable
if (!$config.DevPluginSettings[$dll].AutomaticReloading) { Write-Warning 'SodiumXIV 自动重载未开启' }
$env:DALAMUD_HOME = Join-Path $root 'addon\Hooks\dev'
$env:HTTP_PROXY = $env:HTTPS_PROXY = 'http://127.0.0.1:10808'
& "$PSScriptRoot/Pack.ps1"
$stage=Join-Path $PSScriptRoot 'bin/Release/SodiumXIV'
foreach($folder in 'Streamline','FSR','XeSS'){
    $target=Join-Path $dest $folder
    New-Item -ItemType Directory -Force $target | Out-Null
    foreach($asset in Get-ChildItem (Join-Path $stage $folder) -File | Sort-Object { $_.Name -eq 'bridge.sha256' }){
        $out=Join-Path $target $asset.Name
        if((Test-Path -LiteralPath $out) -and (Get-FileHash $out).Hash -eq (Get-FileHash $asset.FullName).Hash){continue}
        $temp="$out.$([guid]::NewGuid()).tmp"
        Copy-Item -LiteralPath $asset.FullName -Destination $temp
        if((Get-FileHash $temp).Hash -ne (Get-FileHash $asset.FullName).Hash){throw "校验失败 $out"}
        [IO.File]::Move($temp,$out,$true)
    }
}
$dlssgDll=Join-Path $stage 'DLSSG\SodiumDlssg.dll'
if(Test-Path -LiteralPath $dlssgDll){
    $dlssgDest=Join-Path $dest 'DLSSG'
    New-Item -ItemType Directory -Force $dlssgDest | Out-Null
    $out=Join-Path $dlssgDest 'SodiumDlssg.dll'
    if(!(Test-Path -LiteralPath $out) -or (Get-FileHash $out).Hash -ne (Get-FileHash $dlssgDll).Hash){
        $temp="$out.$([guid]::NewGuid()).tmp"
        Copy-Item -LiteralPath $dlssgDll -Destination $temp
        [IO.File]::Move($temp,$out,$true)
    }
}
$log = Join-Path $root 'pluginConfigs\SodiumXIV\startup.log'
$start = if (Test-Path $log) { (Get-Item $log).Length } else { 0 }
foreach ($name in 'SodiumXIV.deps.json','SodiumXIV.json','SodiumXIV.dll') {
    $src = Join-Path $stage $name
    $target = Join-Path $dest $name
    $temp = "$target.$([guid]::NewGuid()).tmp"
    Copy-Item -LiteralPath $src -Destination $temp
    if ((Get-FileHash $src).Hash -ne (Get-FileHash $temp).Hash) { throw "校验失败 $name" }
    [IO.File]::Move($temp,$target,$true)
}
[IO.File]::SetLastWriteTimeUtc($dll,[DateTime]::UtcNow)
$version = [Reflection.AssemblyName]::GetAssemblyName($dll).Version
$displayVersion = if ($version.Revision -gt 0) { $version.ToString() } else { $version.ToString(3) }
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
                if ($recent.Contains("SodiumXIV $displayVersion ·") -and $recent -match '画质模块 True · Present True') { Write-Output $recent; return }
            } finally { $stream.Dispose() }
        }
    }
    Write-Warning '未确认热重载，请查看 Dalamud 日志'
}
