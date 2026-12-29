param([string]$PreviousPackage,[string]$PackagePath="$PSScriptRoot/../bin/Release/SodiumXIV")
$ErrorActionPreference='Stop'
$lib=if($env:DALAMUD_LIB_PATH){$env:DALAMUD_LIB_PATH}else{Join-Path $env:APPDATA 'XIVLauncherCN\addon\Hooks\dev'}
foreach($name in 'TerraFX.Interop.Windows','Dalamud.Bindings.ImGui','FFXIVClientStructs','Dalamud'){
    [void][Reflection.Assembly]::LoadFrom("$lib\$name.dll")
}
$package=(Resolve-Path -LiteralPath $PackagePath).Path
if($PreviousPackage){
    $PreviousPackage=(Resolve-Path -LiteralPath $PreviousPackage).Path
    if((Get-Content -LiteralPath "$PreviousPackage/FSR/bridge.sha256" -Raw).Trim() -eq
       (Get-Content -LiteralPath "$package/FSR/bridge.sha256" -Raw).Trim()){throw 'Expected two different renderer builds'}
}else{$PreviousPackage=$package}
$asm=[Reflection.Assembly]::LoadFrom("$package/SodiumXIV.dll")
$type=$asm.GetType('FramePerfect.FrameGeneration',$true)
$static=[Reflection.BindingFlags]'NonPublic,Static'
$flags=[Reflection.BindingFlags]'NonPublic,Public,Instance'
$ownerKey=$type.GetField('OwnerKey',$static).GetRawConstantValue()
$domain=[AppDomain]::CurrentDomain
if($null -ne $domain.GetData($ownerKey)){throw 'Use a clean test process'}
$assets=$asm.GetType('FramePerfect.NativeAssets',$true).GetMethod('Ensure',$static)
$module=$type.GetField('module',$flags)
$loaded=$asm.GetType('FramePerfect.RuntimeCleanup',$true).GetMethod('GetModuleHandle',$static)
$ready=$type.GetMethod('HostReady',$flags)
$logger=[Action[string]]{param($line) [Console]::WriteLine($line)}
$generations=foreach($generation in 1,2){
    $dir=(New-Item -ItemType Directory -Force "$PSScriptRoot/../obj/HostTest/$generation").FullName
    $source=if($generation -eq 1){$PreviousPackage}else{$package}
    [void]$assets.Invoke($null,@($dir,[string]$source,$logger))
    $instance=$type.GetConstructors($flags)[0].Invoke(@($dir,$logger))
    [void]$type.GetMethod('Load',$flags).Invoke($instance,@())
    $instance
}
$first,$second=$generations
if($module.GetValue($first) -eq [IntPtr]::Zero -or $module.GetValue($first) -eq $module.GetValue($second)){throw 'Expected distinct renderer modules'}
$domain.SetData($ownerKey,$module.GetValue($first))
try{
    $ready.Invoke($first,@())
    throw 'Accepted a legacy monolithic owner'
}catch{
    if($_.Exception.GetBaseException().Message -notlike '*首次升级*'){throw}
}finally{$domain.SetData($ownerKey,$null)}
if(!$ready.Invoke($first,@())){throw 'Host did not attach'}
$resident=$domain.GetData($ownerKey)
if($resident -isnot [IntPtr] -or $resident -eq [IntPtr]::Zero -or $resident -eq $module.GetValue($first)){throw 'Resident host must be independent'}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class HostContract {
    public delegate IntPtr Query(uint version,uint size,uint frame,uint stats);
    public delegate int Acquire();
    public delegate void Release();
    private delegate int ReadFailure([Out] uint[] data,uint count);
    private delegate int Prepare([MarshalAs(UnmanagedType.LPWStr)]string path,long luid,uint flags,uint w,uint h,out uint detail);
    public static void CheckPreflight(IntPtr owner) {
        var read=Marshal.GetDelegateForFunctionPointer<ReadFailure>(NativeLibrary.GetExport(owner,"sodiumStreamlineBindFailureV1"));
        var start=Marshal.GetDelegateForFunctionPointer<Prepare>(NativeLibrary.GetExport(owner,"sodiumStreamlinePrepareV1"));
        if(read(new uint[3],3)!=0 || start("unused.dll",0,0,1920,1080,out _)!=-3119)
            throw new InvalidOperationException("Preflight did not respect the resident lease");
    }
    public static Query Api(IntPtr address) => Marshal.GetDelegateForFunctionPointer<Query>(address);
    public static Acquire Claim(IntPtr api) => Marshal.GetDelegateForFunctionPointer<Acquire>(Marshal.ReadIntPtr(api));
    public static Release Drop(IntPtr api) => Marshal.GetDelegateForFunctionPointer<Release>(Marshal.ReadIntPtr(api,IntPtr.Size));
}
'@
$query=[HostContract]::Api([Runtime.InteropServices.NativeLibrary]::GetExport($resident,'sodiumStreamlineHost'))
if($query.Invoke(1,128,88,32) -ne [IntPtr]::Zero -or $query.Invoke(2,120,88,32) -ne [IntPtr]::Zero -or
    $query.Invoke(2,128,80,32) -ne [IntPtr]::Zero -or $query.Invoke(2,128,88,24) -ne [IntPtr]::Zero){
    throw 'Accepted an incompatible host contract'
}
$api=$query.Invoke(2,128,88,32)
if($api -eq [IntPtr]::Zero){throw 'Rejected the v2 host contract'}
$claim=[HostContract]::Claim($api)
$drop=[HostContract]::Drop($api)
if($claim.Invoke() -ne 0){throw 'Failed to reserve the host'}
try{
    if($claim.Invoke() -ne -3119 -or $ready.Invoke($second,@())){throw 'Accepted concurrent sessions'}
    if($PreviousPackage -eq $package){
        [HostContract]::CheckPreflight($resident)
        if($claim.Invoke() -ne -3119){throw 'Preflight released an active renderer'}
        'PASS: empty bind snapshot and exclusive NR preflight on resident host'
    }
    $oldHash=(Get-Content "$PSScriptRoot/../obj/HostTest/1/FSR/bridge.sha256" -Raw).Trim()
    $oldPath=[IO.Path]::Combine((Resolve-Path "$PSScriptRoot/../obj/HostTest/1/FSR").Path,"$oldHash.dll")
    if($loaded.Invoke($null,@($oldPath)) -ne $module.GetValue($first)){throw 'Unexpected renderer path'}
    $first.Dispose()
    if($loaded.Invoke($null,@($oldPath)) -ne [IntPtr]::Zero){throw 'Renderer was pinned by the host'}
    if($domain.GetData($ownerKey) -ne $resident -or $ready.Invoke($second,@())){throw 'Lost the live host lease'}
}finally{$drop.Invoke()}
if(!$ready.Invoke($second,@()) -or $claim.Invoke() -ne 0){throw 'Could not reuse the host after retirement'}
$drop.Invoke()
# Model an output worker that is still retiring while the managed assembly changes.
foreach($backend in 'FSR','Intel','Streamline'){
    $evt=[Threading.ManualResetEvent]::new($false)
    try{
        $worker=$type.GetField('retiringWorker',$flags)
        $worker.SetValue($first,$evt.SafeWaitHandle)
        $type.GetField('retirementStarted',$flags).SetValue($first,[Environment]::TickCount64)
        $type.GetField('retiringIntel',$flags).SetValue($first,($backend -ne 'FSR'))
        $type.GetField('retiringStreamline',$flags).SetValue($first,($backend -eq 'Streamline'))
        $type.GetMethod('HandOffWorker',$flags).Invoke($first,@())
        $type.GetMethod('AdoptWorker',$flags).Invoke($second,@())
        $retiring=$type.GetMethod('Retiring',$flags)
        if($worker.GetValue($first) -or $worker.GetValue($second) -ne $evt.SafeWaitHandle -or
            !$retiring.Invoke($second,@())){throw "Lost $backend retirement barrier"}
        [void]$evt.Set()
        if(!$retiring.Invoke($second,@()) -or $retiring.Invoke($second,@()) -or
            $worker.GetValue($second)){throw "Did not drain $backend"}
        "PASS: $backend pending worker ownership transferred and drained"
    }finally{$evt.Dispose()}
}
$second.Dispose()
'PASS: matching host ABI, legacy migration guard, cross-DLL lease, renderer unload and reuse'
