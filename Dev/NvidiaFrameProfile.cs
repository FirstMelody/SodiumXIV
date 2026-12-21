using System.Runtime.InteropServices;
namespace FramePerfect;

// Read-only NVAPI DRS snapshot. A configured count is a troubleshooting
// hint, not evidence of which frames Streamline actually presented.
internal sealed unsafe record NvidiaFrameProfile(int Multiplier,string Detail)
{
    private const uint FrameCount=0x104D6667; // NGX_DLSSG_MULTI_FRAME_COUNT_ID
    private const int NotFound=-166,SettingMissing=-160;
    private const int NameLength=2048;

    // NVDRS_APPLICATION_V1 and NVDRS_SETTING_V1 from nvapi.h. Each setting
    // union reserves a four-byte length and 4096 bytes of binary data.
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    private struct Application
    {
        public uint Version,Predefined;
        public fixed ushort Names[3*NameLength];
    }
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    private struct Setting
    {
        public uint Version;
        public fixed ushort Name[NameLength];
        public uint Id,Type,Location,IsPredefined,Valid;
        public fixed byte Predefined[4100];
        public uint Count;
        public fixed byte Rest[4096];
    }

    internal static NvidiaFrameProfile Decode(uint count,uint location,bool global)
    {
        string source=location switch{0=>global?"全局":"游戏",1=>"全局",2=>"基础",3=>"默认",_=>"未知来源"};
        int multiplier=count is >=1 and <=15?(int)count+1:0;
        string label=count==0?"未覆盖":multiplier==0?"未知值":$"×{multiplier}";
        return new(multiplier,$"{source} · {label} (0x{count:X8})");
    }

    internal string? Warning(int requested)=>Multiplier>0&&Multiplier!=requested
        ?$"NVIDIA 驱动设为 ×{Multiplier}，请检查倍率覆盖。":null;

    internal static NvidiaFrameProfile Read(string? path)
    {
        if(string.IsNullOrEmpty(path)||path.Length>=NameLength)return new(0,"无法识别游戏");
        nint library=0;
        try{
            library=NativeLibrary.Load(Path.Combine(Environment.SystemDirectory,"nvapi64.dll"));
            var query=(delegate* unmanaged[Cdecl]<uint,nint>)NativeLibrary.GetExport(library,"nvapi_QueryInterface");
            var init=(delegate* unmanaged[Cdecl]<int>)query(0x0150e828);
            var unload=(delegate* unmanaged[Cdecl]<int>)query(0xd22bdd7e);
            if(init==null||unload==null)return new(0,"无 NVAPI");
            int rc=init();
            if(rc!=0)return new(0,$"初始化失败 {rc}");
            try{
                var create=(delegate* unmanaged[Cdecl]<nint*,int>)query(0x0694d52e);
                var destroy=(delegate* unmanaged[Cdecl]<nint,int>)query(0xdad9cff8);
                var load=(delegate* unmanaged[Cdecl]<nint,int>)query(0x375dbd6b);
                var find=(delegate* unmanaged[Cdecl]<nint,char*,nint*,Application*,int>)query(0xeee566b2);
                var current=(delegate* unmanaged[Cdecl]<nint,nint*,int>)query(0x617bff9f);
                var get=(delegate* unmanaged[Cdecl]<nint,nint,uint,Setting*,int>)query(0x73bf8338);
                if(create==null||destroy==null||load==null||find==null||current==null||get==null)
                    return new(0,"无 DRS 接口");
                nint session=0,profile=0;
                rc=create(&session);
                if(rc!=0)return new(0,$"会话失败 {rc}");
                try{
                    rc=load(session);
                    if(rc!=0)return new(0,$"加载失败 {rc}");
                    Application app=default;
                    app.Version=(uint)sizeof(Application)|(1u<<16);
                    Span<char> name=stackalloc char[NameLength];
                    name.Clear();
                    path.AsSpan().CopyTo(name);
                    fixed(char* p=name)rc=find(session,p,&profile,&app);
                    bool global=rc==NotFound;
                    if(global)rc=current(session,&profile);
                    if(rc!=0)return new(0,$"查询配置失败 {rc}");
                    Setting setting=default;
                    setting.Version=(uint)sizeof(Setting)|(1u<<16);
                    rc=get(session,profile,FrameCount,&setting);
                    if(rc==SettingMissing)return new(0,global?"全局 · 未设置":"游戏 · 未设置");
                    if(rc!=0||setting.Type!=0||setting.Id!=FrameCount)return new(0,$"读取失败 {rc}");
                    return Decode(setting.Count,setting.Location,global);
                }finally{destroy(session);}
            }finally{unload();}
        }catch(Exception ex){return new(0,$"不可用 {ex.GetType().Name}");}
        finally{if(library!=0)NativeLibrary.Free(library);}
    }
}
