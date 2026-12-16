# Live CN dev test. Requires automatic reload and early frame timing enabled.
param([ValidateRange(1,10)][int]$Rounds=3)
$ErrorActionPreference='Stop'
$root=Join-Path $env:APPDATA 'XIVLauncherCN'
$dll=Join-Path $root 'devPlugins\SodiumXIV\SodiumXIV.dll'
$log=Join-Path $root 'dalamud.log'
$startup=Join-Path $root 'pluginConfigs\SodiumXIV\startup.log'
$game=@(Get-Process ffxiv_dx11)
if($game.Count -ne 1){throw 'Run with one FFXIV process'}
$config=Get-Content (Join-Path $root 'dalamudConfig.json') -Raw | ConvertFrom-Json -AsHashtable
if(!$config.DevPluginSettings[$dll].AutomaticReloading){throw 'Automatic reload disabled'}
function Read-LogDelta($Path,$Offset){
    $stream=[IO.File]::Open($Path,'Open','Read','ReadWrite')
    try{
        if($stream.Length -lt $Offset){throw "Log rotated: $Path"}
        $stream.Position=$Offset
        $reader=[IO.StreamReader]::new($stream)
        try{return $reader.ReadToEnd()}finally{$reader.Dispose()}
    }finally{$stream.Dispose()}
}
for($i=1;$i -le $Rounds;$i++){
    $a=(Get-Item $log).Length
    $b=(Get-Item $startup).Length
    [IO.File]::SetLastWriteTimeUtc($dll,[datetime]::UtcNow)
    $limit=[datetime]::UtcNow.AddSeconds(12)
    do{
        Start-Sleep -Milliseconds 250
        $events=Read-LogDelta $log $a
        $frames=Read-LogDelta $startup $b
        if($events -match 'SodiumXIV is leaking|Leaked hook at|SodiumXIV.*Exception'){throw $events}
        if($game[0].HasExited){throw 'Game exited'}
        $done=$events.Contains('完成卸载 SodiumXIV') -and $events.Contains('加载插件 SodiumXIV 完成') -and
            $frames.Contains('Kernel::SwapChain::Present enabled') -and $frames.Contains('Frame loop timing probe enabled') -and
            $frames.Contains('连续 8 帧配对校验通过')
    }until($done -or [datetime]::UtcNow -ge $limit)
    if(!$done){throw "Round $i did not re-arm both hooks"}
    "PASS reload $i / $Rounds, no leaked hooks, Present active and 8 frame pairs verified"
}
