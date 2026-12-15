using System.Security.Cryptography;
using System.Runtime.InteropServices;
namespace FramePerfect;

internal static class RuntimeCleanup
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    private static extern nint GetModuleHandle(string name);
    private static readonly (string File,string Hash)[] Obsolete=[
        ("rr/nvngx_dlssd.dll","8BE37E0DA7A04852A84E45315F7D231CA59A3C3C71F6B4EA9680E883966B3CBF"),
        ("rr/rr_kernels.dll","66450C1E516C8341323ADB95EB4B872B8165EE6BEC0EDC0C7919368C94D4CC7A"),
        ("sr/nvngx_dlss.dll","858CCFF96360C3098DB9264CD6F13D04A027E09B6CE7AD5BBC297570E824B4F2"),
        ("sr/sr_kernels.dll","DA77FB2EE39137145545511B68A179C85942B32615DDC615DCC4807A9C48801C")
    ];
    internal static long Run(string root){
        long freed=0;
        try{
            root=Path.GetFullPath(root);
            foreach(var folder in new[]{"FSR","XeSS","Streamline"}){
                var dir=Path.Combine(root,folder);
                var pointer=Path.Combine(dir,"bridge.sha256");
                if(!File.Exists(pointer))continue;
                string current=File.ReadAllText(pointer).Trim();
                if(current.Length!=64||!current.All(Uri.IsHexDigit))continue;
                using var active=File.OpenRead(Path.Combine(dir,current+".dll"));
                if(Convert.ToHexString(SHA256.HashData(active))!=current)continue;
                foreach(var file in Directory.EnumerateFiles(dir,"*.dll")){
                    var name=Path.GetFileNameWithoutExtension(file);
                    if(name.Length!=64||!name.All(Uri.IsHexDigit)||name.Equals(current,StringComparison.OrdinalIgnoreCase))continue;
                    if(File.ReadAllText(pointer).Trim()!=current)break;
                    freed+=Remove(root,file,name,folder);
                }
            }
            foreach(var folder in new[]{"DLSSG","Compatibility/DLSSG"})
                foreach(var (name,hash) in Obsolete)
                    freed+=Remove(root,Path.Combine(root,folder,"sm86/dlssg_sm86",name),hash,null);
        }catch(Exception){ /* Retry inaccessible directories on next launch. */ }
        return freed;
    }
    private static long Remove(string root,string path,string hash,string? bridge){
        try{
            if(!File.Exists(path)||GetModuleHandle(path)!=0)return 0;
            for(string? p=path;p!=null;p=Path.GetDirectoryName(p)){
                if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return 0;
                if(p.Equals(root,StringComparison.OrdinalIgnoreCase))break;
            }
            long length;
            using(var file=File.Open(path,FileMode.Open,FileAccess.Read,FileShare.None)){
                length=file.Length;
                if(Convert.ToHexString(SHA256.HashData(file))!=hash)return 0;
                if(bridge!=null){
                    if(length>16777216)return 0;
                    file.Position=0;
                    byte[] bytes=new byte[length];
                    file.ReadExactly(bytes);
                    ReadOnlySpan<byte> symbol=bridge switch{
                        "FSR"=>"unifiedOpen\0"u8,
                        "Streamline"=>"sodiumStreamlineHost\0"u8,
                        _=>"adapterInfo\0"u8
                    };
                    if(bytes.AsSpan().IndexOf(symbol)<0)return 0;
                }
            }
            File.Delete(path);
            return length;
        }catch(Exception){return 0;}
    }
}
