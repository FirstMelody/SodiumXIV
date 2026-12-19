param([Parameter(Mandatory)][Reflection.Assembly]$Assembly)
$ErrorActionPreference='Stop'
$flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$type=$Assembly.GetType('FramePerfect.LightwardenSetup',$true)
$ctor=$type.GetConstructors($flags) | Where-Object {$_.GetParameters().Length -eq 4}
$root=[IO.Directory]::CreateTempSubdirectory('SodiumLauncher-')
try {
    $game=$root.CreateSubdirectory('game').FullName
    [IO.File]::WriteAllText("$game/ffxiv_dx11.exe",'')
    [IO.File]::WriteAllText("$game/ReShade.ini",'[GENERAL]')
    $target=$root.CreateSubdirectory('moved').FullName
    $plugin=$root.CreateSubdirectory('moved/pluginConfigs/SodiumXIV').FullName
    $launcher=Join-Path $root.FullName 'XIVLauncherCN'
    $null=New-Item -ItemType Junction -Path $launcher -Target $target
    $setup=$ctor.Invoke(@($game,"$launcher\pluginConfigs\SodiumXIV",$false,$null))
    $backups=$type.GetProperty('Backups',$flags).GetValue($setup)
    if($backups -ne (Join-Path $plugin 'LightwardenBackup')){throw 'Launcher junction was not resolved'}
    $manage=$type.GetMethod('Manage',$flags)
    $manage.Invoke($setup,@('adopt',$null))
    $inventory=$type.GetMethod('Inventory',$flags).Invoke($setup,$null)
    if(!$inventory.GetType().GetProperty('Exists',$flags).GetValue($inventory)){throw 'Missing relocated inventory'}
    $queue=[Action[string,string,string]]{
        param($gamePath,$backup,$operation)
        if($operation -ne 'remove' -or (Split-Path $backup) -ne $backups){throw 'Incorrect helper path'}
        [IO.File]::WriteAllText("$backup/test-queued",'ok')
    }
    $manage.Invoke($setup,@('remove',$queue))
    if(!(Get-ChildItem -LiteralPath $backups -Recurse -Filter test-queued)){throw 'Backup not queued'}

    # A link inside the backup area or the shader tree must still be rejected.
    $other=$root.CreateSubdirectory('other').FullName
    [IO.Directory]::Move($backups,(Join-Path $plugin 'saved-backups'))
    $null=New-Item -ItemType Junction -Path $backups -Target $other
    try {
        $manage.Invoke($setup,@('adopt',$null))
        throw 'Nested backup link accepted'
    }catch [System.Management.Automation.MethodInvocationException] {
        if($_.Exception.GetBaseException().Message -notlike '*LightwardenBackup*'){throw}
    }
    [IO.Directory]::Delete($backups)
    $shaders=Join-Path $game 'reshade-shaders'
    $null=New-Item -ItemType Junction -Path $shaders -Target $other
    $null=[IO.Directory]::CreateDirectory("$other/Shaders")
    [IO.File]::WriteAllText("$other/Shaders/ReShade.fxh",'custom')
    try {
        $manage.Invoke($setup,@('adopt',$null))
        throw 'Linked shader folder accepted'
    }catch [System.Management.Automation.MethodInvocationException] {
        if($_.Exception.GetBaseException().Message -notlike '*reshade-shaders*'){throw}
    }
    'PASS: relocated launcher, inventory and helper path, nested backup and shader links blocked'
}finally{
    # Remove only the junctions themselves before recursive temp cleanup.
    foreach($relative in 'game/reshade-shaders','moved/pluginConfigs/SodiumXIV/LightwardenBackup','XIVLauncherCN'){
        $link=[IO.DirectoryInfo]::new((Join-Path $root.FullName $relative))
        if($link.LinkTarget){$link.Delete()}
    }
    $root.Delete($true)
}
