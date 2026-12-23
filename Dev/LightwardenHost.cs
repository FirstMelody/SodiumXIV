using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace FramePerfect;

// Matches LightRoute in SodiumLight/Route.hpp. Only read state, never load a graphics DLL.
internal sealed record LightwardenHost(int Route=-1,string External="",bool Limited=false,bool Multiple=false)
{
    internal bool Forwarding=>Route is >=2 and <=5;
    internal string Description {
        get{
            string host=Route switch{
                0=>"SodiumLight 等待创建设备",1=>"SodiumLight 已接管",-2=>"旧版 SodiumLight",
                _=>External!=""?"外部宿主 "+External:"未检测到已加载的特效宿主"
            };
            string reason=Route switch{
                2=>"发现已加载的外部宿主",3=>"检测到其他代理文件",4=>"接口库缺失或不匹配",
                5=>"无法确认进程模块",_=>""
            };
            return host+(Forwarding?" · SodiumLight 仅转发 DXGI，"+reason:"")+
                (Limited?" · 可能不支持完整附加组件":"")+(Multiple?" · 多重宿主":"");
        }
    }

    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern bool GetModuleHandleExW(uint flags,nint address,out nint handle);

    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern unsafe bool K32EnumProcessModules(nint hProcess,nint* lphModule,uint cb,out uint lpcbNeeded);

    [DllImport("kernel32.dll",ExactSpelling=true)]
    static extern unsafe uint GetModuleFileNameW(nint hModule,char* lpFilename,uint nSize);

    static bool StandardBuild(string path){
        try{
            // Same indicator as Dalamud. Signer name is a compatibility hint, not a trust check.
#pragma warning disable SYSLIB0057
            using var cert=X509Certificate.CreateFromSignedFile(path);
#pragma warning restore SYSLIB0057
            return cert.Subject.Split(',').Any(part=>part.Trim().Equals("CN=ReShade",StringComparison.OrdinalIgnoreCase));
        }catch(Exception e)when(e is CryptographicException or IOException or UnauthorizedAccessException){return false;}
    }

    internal static unsafe LightwardenHost Capture(){
        if(!OperatingSystem.IsWindows())return new();
        nint process=GetCurrentProcess();
        var modules=new nint[2048];
        uint needed=0;
        fixed(nint* ptr=modules){
            if(!K32EnumProcessModules(process,ptr,(uint)(modules.Length*sizeof(nint)),out needed))return new();
        }
        if(needed>(uint)(modules.Length*sizeof(nint))){
            modules=new nint[(int)(needed/(uint)sizeof(nint))];
            fixed(nint* ptr=modules){
                if(!K32EnumProcessModules(process,ptr,(uint)(modules.Length*sizeof(nint)),out needed))return new();
            }
        }
        int moduleCount=(int)Math.Min((uint)modules.Length,needed/(uint)sizeof(nint));
        int route=-1,count=0;
        string external="";
        bool limited=false;
        char* pathBuf=stackalloc char[1024];
        for(int i=0;i<moduleCount;i++){
            if(!GetModuleHandleExW(4,modules[i],out var handle))continue;
            try{
                uint len=GetModuleFileNameW(handle,pathBuf,1024);
                if(len==0||len>=1024)continue;
                var fullPath=new ReadOnlySpan<char>(pathBuf,(int)len);
                int slash=fullPath.LastIndexOfAny('\\','/');
                var name=slash>=0?fullPath[(slash+1)..]:fullPath;
                if(!name.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||
                   name.Equals("SodiumLightApi.dll",StringComparison.OrdinalIgnoreCase))continue;
                bool Has(string symbol)=>NativeLibrary.TryGetExport(handle,symbol,out _);
                if(Has("SodiumLightVersion")){
                    route=NativeLibrary.TryGetExport(handle,"SodiumLightRoute",out var data)?Marshal.ReadInt32(data):-2;
                }else if(Has("ReShadeVersion")||(Has("ReShadeRegisterAddon")&&Has("ReShadeRegisterEvent"))){
                    count++;
                    external=new string(name);
                    limited|=!Has("ReShadeRegisterAddon")||!Has("ReShadeRegisterEvent")||StandardBuild(new string(fullPath));
                }
            }finally{NativeLibrary.Free(handle);}
        }
        return new(route,external,limited,count>1||(count>0&&route is 1 or -2));
    }
}
