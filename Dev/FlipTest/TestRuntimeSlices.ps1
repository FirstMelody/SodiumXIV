param(
    [string]$Official="$PSScriptRoot/../obj/sl214.zip",
    [string]$Compatibility="$PSScriptRoot/../obj/dlssg_for_sm86-audit/dlssg-release-0.4.3-bugfix2-x64.zip"
)
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::LoadFrom("$PSScriptRoot/../bin/Release/SodiumXIV.dll")
$flags=[Reflection.BindingFlags]'NonPublic,Static'
$files=$assembly.GetType('FramePerfect.FrameGeneration').GetMethod('StreamlineFiles',$flags)
$fetch=$assembly.GetType('FramePerfect.RuntimeSlices').GetMethod('Fetch',$flags)
$asset=$assembly.GetType('FramePerfect.StreamlineInstaller+Asset').MakeArrayType()
if(!('SodiumArchiveHandler' -as [type])){
Add-Type -TypeDefinition @"
using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
public sealed class SodiumArchiveHandler : HttpMessageHandler {
    public static Action<string> Progress=_=>{};
    public string Archive;
    public long Bytes;
    public int Mode;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken cancel){
        if(Mode==1)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        var range=req.Headers.Range.Ranges.Single();
        using var input=File.OpenRead(Archive);
        input.Position=range.From.Value;
        byte[] data=new byte[range.To.Value-input.Position+1];
        input.ReadExactly(data);
        Bytes+=data.Length;
        if(Mode==2)Array.Clear(data);
        var content=new ByteArrayContent(data);
        content.Headers.ContentRange=new ContentRangeHeaderValue(range.From.Value,range.To.Value,input.Length);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=content});
    }
}
"@
}
$handler=[SodiumArchiveHandler]::new()
$client=[Net.Http.HttpClient]::new($handler)
$stage=[IO.Directory]::CreateTempSubdirectory('SodiumSlices-')
try{
    foreach($legacy in $false,$true){
        $assets=$files.Invoke($null,@($legacy))
        foreach($third in $false,$true){
            if($third -and !$legacy){continue}
            $handler.Archive=if($third){(Resolve-Path $Compatibility).Path}else{(Resolve-Path $Official).Path}
            $group=@($assets|Where-Object {($null -ne $_.ThirdParty) -eq $third}) -as $asset
            foreach($mode in 0,1,2){
                $handler.Mode=$mode
                $folder=Join-Path $stage.FullName "$legacy-$third-$mode"
                $argsList=@($client,'https://fixture.invalid/sdk.zip',$third,[string]$folder,$group,[SodiumArchiveHandler]::Progress,[Threading.CancellationToken]::None)
                $task=$fetch.Invoke($null,$argsList)
                try{$success=$task.GetAwaiter().GetResult()}
                catch{
                    if($mode -eq 2 -and $_.Exception.GetBaseException() -is [IO.InvalidDataException]){continue}
                    throw
                }
                if($mode -eq 2 -or $success -ne ($mode -eq 0)){throw "Unexpected range result $mode"}
                if($success){
                    foreach($a in $group){
                        if((Get-FileHash (Join-Path $folder $a.Name)).Hash -ne $a.Hash){throw "Invalid staged file"}
                    }
                }
            }
        }
    }
    'PASS: pinned SDK slices, duplicate runtime, full package fallback signal and damaged data rejection'
    $cached=$assembly.GetType('FramePerfect.StreamlineInstaller').GetMethod('StageCached',$flags)
    $root=Join-Path $stage.FullName 'upgrade'
    $target=Join-Path $root 'DLSSG'
    Copy-Item (Join-Path $stage.FullName 'False-False-0') $target -Recurse
    $compat=@($files.Invoke($null,@($true))) -as $asset
    $copies=Join-Path $stage.FullName 'reuse'
    $remaining=$cached.Invoke($null,@([string]$root,[string]$copies,$compat))
    if($remaining.Length -ne 5 -or ($remaining | Where-Object {$null -eq $_.ThirdParty})){
        throw 'Failed to reuse shared Streamline assets or reused wrong vendor DLL'
    }
    $mirror=Join-Path $stage.FullName 'True-True-0'
    Copy-Item (Join-Path $mirror 'sm86') $target -Recurse
    $copies=Join-Path $stage.FullName 'reuse-all'
    if($cached.Invoke($null,@([string]$root,[string]$copies,$compat)).Length){throw 'Redownloaded identical runtime at another path'}
    foreach($item in $compat){
        if((Get-FileHash (Join-Path $copies $item.Name)).Hash -ne $item.Hash){throw 'Wrong cached DLL'}
    }
    Set-Content (Join-Path $target 'sl.reflex.dll') 'corrupt'
    $remaining=$cached.Invoke($null,@([string]$root,[string](Join-Path $stage.FullName 'partial'),$compat))
    if($remaining.Length -ne 1 -or $remaining[0].Name -ne 'sl.reflex.dll'){throw 'Failed single DLL repair'}
    'PASS: Streamline cache reuse across GPU families, mirrored DLLs, one-file repair'
}finally{
    $client.Dispose()
    if($stage.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and $stage.Name.StartsWith('SodiumSlices-')){$stage.Delete($true)}
}
