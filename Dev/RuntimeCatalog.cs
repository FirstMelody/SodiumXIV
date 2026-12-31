using System.Diagnostics;
using System.Text;

namespace FramePerfect;

// The SDK release tag, a model version and a bridge version are different
// numbers. Keep the four optional downloads independent, including offline.
internal sealed record RuntimeCatalog(NrInstaller.Pack Nr,RuntimeCatalog.LightRelease Light)
{
    internal const string BridgeRepo="FirstMelody/SodiumNR", NativeRepo="RankFTW/rhi-repo",
        Fp16Repo="FirstMelody/SodiumXIV", LightRepo="hbyunjoe/FFXIV-Lightwarden";
    internal static readonly RuntimeCatalog Bundled=Read(GitHubMetadata.Embedded,null);
    private sealed record Pair(NrInstaller.Asset Main,NrInstaller.Asset Extra);
    internal sealed record LightRelease(string Version,LightwardenSetup.Package Render,LightwardenSetup.Package Plugin,
        Dictionary<string,string> Hashes,string Layout);

    internal static bool Numeric(string? text,out Version number,bool allowShort=false){
        number=null!;
        if(text==null||!Version.TryParse(text,out var v)||(!allowShort&&v.Build<0)||v.ToString()!=text)return false;
        number=new(v.Major,v.Minor,Math.Max(0,v.Build),Math.Max(0,v.Revision));
        return true;
    }
    internal static bool Newer(string? installed,string target)=>
        Numeric(installed,out var a,true)&&Numeric(target,out var b,true)&&a>b;
    internal static bool Older(string? installed,string target)=>
        Numeric(installed,out var a,true)&&Numeric(target,out var b,true)&&a<b;
    internal static string? FileNumber(string path,string product){
        var info=FileVersionInfo.GetVersionInfo(path);
        if(!string.Equals(info.ProductName,product,StringComparison.OrdinalIgnoreCase)||info.FileVersion==null)return null;
        var v=new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart,info.FilePrivatePart);
        return v.ToString(v.Revision==0?3:4);
    }
    // Official add-ons currently have no Windows version resource. This banner
    // can suppress a downgrade but can never authorize control or loading.
    internal static string? RendererVersion(string path){
        var version=FileNumber(path,"Lightwarden");
        if(version!=null)return version;
        using var input=File.OpenRead(path);
        if(input.Length is <256 or >134217728||input.ReadByte()!='M'||input.ReadByte()!='Z')return null;
        input.Position=0;
        var buffer=new byte[65536];
        ReadOnlySpan<byte> marker="Lightwarden add-on "u8;
        int carry=0;
        while(true){
            int n=input.Read(buffer.AsSpan(carry));
            if(n==0)return null;
            var bytes=buffer.AsSpan(0,carry+n);
            var rest=bytes;
            int start;
            while((start=rest.IndexOf(marker))>=0){
                rest=rest[(start+marker.Length)..];
                // 2.x logs the package number separately from the release version.
                int end=rest.IndexOfAny((byte)' ',(byte)':');
                if(end is >0 and <=32){
                    var suffix=rest[end..];
                    if(!suffix.StartsWith(": loaded ("u8)&&!suffix.StartsWith(" (package %u): loaded%s."u8))continue;
                    var text=Encoding.ASCII.GetString(rest[..end]);
                    if(Numeric(text,out _))return text;
                }
            }
            carry=Math.Min(bytes.Length,96);
            bytes[^carry..].CopyTo(buffer);
        }
    }

    internal static RuntimeCatalog Read(Dictionary<string,GitHubMetadata.Release> index,RuntimeCatalog? fallback){
        T Section<T>(string repo,T? prior,string? minimum,Func<string,GitHubMetadata.Release,T> read) where T:class{
            try{
                if(!index.TryGetValue(repo,out var entry)||entry?.Tag is not {Length:>1} tag||
                    tag[0]!='v'||!Numeric(tag[1..],out _)||entry.Files==null)
                    throw new InvalidDataException(repo);
                if(minimum!=null&&!Newer(tag[1..],minimum))return prior!;
                return read(tag[1..],entry);
            }catch(InvalidDataException) when(prior!=null){return prior;}
        }
        static (string Hash,int Size) FileData(GitHubMetadata.Release r,string name,int limit=536870912){
            if(!r.Files.TryGetValue(name,out var file)||file?.Sha is not {Length:64} hash||
                !hash.All(Uri.IsHexDigit)||file.Size<1||file.Size>limit)throw new InvalidDataException(name);
            return (hash.ToUpperInvariant(),(int)file.Size);
        }
        static NrInstaller.Asset Asset(GitHubMetadata.Release r,string name,string version,string repo,string tag,int limit=536870912){
            var (hash,size)=FileData(r,name,limit);
            return new(name,size,hash,version,$"https://github.com/{repo}/releases/download/{tag}/{name}");
        }
        var old=fallback?.Nr;
        var bridge=Section(BridgeRepo,old?.Bridge,old?.Bridge.Version,(v,r)=>
            Asset(r,NrInstaller.Host,v,BridgeRepo,r.Tag,16777216));
        var native=Section(NativeRepo,old==null?null:new Pair(old.Native,old.NativeArchive),old?.Native.Version,(v,r)=>{
            string tag="dlssnr-"+v+"-nvidia";
            var dll=Asset(r,NrInstaller.Model,v,NativeRepo,tag) with {Name=$"nvngx_dlssnr-native-{v}.dll"};
            var archive=Asset(r,$"nvngx_dlssnr_{v}-nvidia.zip",v,NativeRepo,tag);
            return new Pair(dll,archive);
        });
        var fp16=Section(Fp16Repo,old==null?null:new Pair(old.Fp16,old.Notices),old?.Fp16.Version,(v,r)=>{
            if(r.ReleaseTag is not {Length:>1} tag||tag[0]!='v'||!Numeric(tag[1..],out _))
                throw new InvalidDataException(Fp16Repo);
            return new Pair(Asset(r,$"nvngx_dlssnr-fp16-{v}-unsigned.dll",v,Fp16Repo,tag),
                Asset(r,"SodiumNR-Notices.txt",v,Fp16Repo,tag,1048576));
        });
        var light=Section(LightRepo,fallback?.Light,fallback?.Light.Version,(v,r)=>{
            if(r.Layout is not {Length:64} layout||!layout.All(Uri.IsHexDigit)||
                fallback!=null&&layout!=fallback.Light.Layout)throw new InvalidDataException("Lightwarden layout");
            LightwardenSetup.Package Package(string name){
                var (hash,size)=FileData(r,name,134217728);
                return new($"https://github.com/{LightRepo}/releases/download/{r.Tag}/{name}",size,hash);
            }
            var hashes=LightInventory.Resources.Select(f=>Path.GetFileName(f)).ToDictionary(n=>n,n=>FileData(r,n,67108864).Hash);
            return new LightRelease(v,Package($"Lightwarden-{v}.zip"),Package("latest.zip"),hashes,layout);
        });
        return new(new(bridge,native.Main,native.Extra,fp16.Main,fp16.Extra),light);
    }
}
