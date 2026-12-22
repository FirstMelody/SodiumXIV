// Usage: dotnet run -- <path to the released AcrylicXIV.dll>
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using FFXIVClientStructs.FFXIV.Component.GUI;
using FramePerfect;

static unsafe class Program
{
    const uint Depth=0x100;
    static readonly List<nint> memory=[];
    static void Check(bool ok,string reason){if(!ok)throw new InvalidOperationException(reason);}
    static nint Command(uint type,uint flags=0)
    {
        var p=(uint*)NativeMemory.AllocZeroed(0x60);
        p[0]=type;p[12]=flags;
        memory.Add((nint)p);
        return (nint)p;
    }

    static void Main(string[] args)
    {
        Placement();
        string dir=Path.GetDirectoryName(typeof(HarmonyLib.Harmony).Assembly.Location)!;
        string home=Environment.GetEnvironmentVariable("DALAMUD_HOME")??dir;
        string path=Path.GetFullPath(args[0]);
        Installed(path,home);
        var gone=Reload(path,home);
        for(int i=0;i<15&&gone.IsAlive;i++){GC.Collect();GC.WaitForPendingFinalizers();}
        Check(!gone.IsAlive,"SodiumXIV stays loaded after dispose");
        Console.WriteLine("PASS AcrylicXIV capture marker placement, live patch, restore, version gate and unload");
    }

    static void Placement()
    {
        nint beacon=Command(0x20,Depth),plain=Command(0x20),marker=Command(1),mask=Command(1),clip=Command(2);
        nint p1=Command(0x20,Depth),p2=Command(0x22,Depth),target=Command(0x20),window=Command(0x20),bubble=Command(0x20,Depth),odd=Command(0x20,0x200);
        HashSet<nint> plates=[p1,p2,target,odd];
        void Expect(string name,nint[] input,nint[] output,int count)
        {
            var list=input.Select((c,i)=>new AcrylicNameplates.Entry{Command=c,SortKey=(uint)i}).ToArray();
            int got=AcrylicNameplates.Move(list,marker,plates.Contains);
            Check(got==count&&list.Select(e=>e.Command).SequenceEqual(output),name);
        }
        void Same(string name,params nint[] input)=>Expect(name,input,input,0);
        Expect("plates",[beacon,marker,p1,p2,window],[beacon,p1,p2,marker,window],2);
        Expect("clip",[beacon,marker,clip,p1,0,p2,clip,window],[beacon,clip,p1,0,p2,marker,clip,window],2);
        Expect("ordinary UI before plates",[beacon,marker,window,p1,window],[beacon,window,p1,marker,window],1);
        Expect("target plate",[beacon,marker,p1,target,window],[beacon,p1,marker,target,window],1);
        Expect("depth UI needing blur",[beacon,marker,p1,bubble,p2],[beacon,p1,marker,bubble,p2],1);
        Expect("mask",[beacon,marker,p1,mask,p2],[beacon,p1,marker,mask,p2],1);
        Expect("unknown band",[beacon,marker,p1,odd,p2],[beacon,p1,marker,odd,p2],1);
        AcrylicNameplates.Entry[] mixed=[..new[]{beacon,marker,clip,p1,p2,bubble,target,window,window,mask,odd}.Select(c=>new AcrylicNameplates.Entry{Command=c})];
        Check(AcrylicNameplates.Describe(mixed,marker,plates.Contains)=="信标 100 · C1 P2 D1 p1 U2 M1 X1","layout");
        Same("leading depth UI",beacon,marker,bubble,p1);
        Same("leading mask",beacon,marker,mask,p1);
        Same("only target plate",beacon,marker,target,window);
        Same("ordinary beacon",plain,marker,p1);
        Same("no marker",beacon,p1);
        Same("nothing",beacon,marker);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference Reload(string path,string home)
    {
        AssemblyLoadContext acrylic=Context(home),sodium=Context(home);
        var version=acrylic.LoadFromAssemblyPath(path).GetName().Version;
        var type=sodium.LoadFromAssemblyPath(typeof(AcrylicNameplates).Assembly.Location).GetType(typeof(AcrylicNameplates).FullName!,true)!;
        const BindingFlags any=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        string status="";
        var fix=(IDisposable)Activator.CreateInstance(type,any,null,[(Action<string>)(s=>status=s)],null)!;
        type.GetMethod("Refresh",any)!.Invoke(fix,[version]);
        Check(status.Contains("已处理"),"second copy: "+status);
        fix.Dispose();
        sodium.Unload();
        return new(sodium);
    }

    static AssemblyLoadContext Context(string home)
    {
        var context=new AssemblyLoadContext(null,true);
        context.Resolving+=(c,n)=>
        {
            // Dalamud shares these with every plugin.
            try{return AssemblyLoadContext.Default.LoadFromAssemblyName(n);}catch(FileNotFoundException){}
            string file=Path.Combine(home,n.Name+".dll");
            return File.Exists(file)?AssemblyLoadContext.Default.LoadFromAssemblyPath(file):null;
        };
        return context;
    }

    static void Installed(string path,string home)
    {
        const BindingFlags any=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        var context=Context(home);
        var assembly=context.LoadFromAssemblyPath(path);
        var version=assembly.GetName().Version!;
        var type=assembly.GetType("AcrylicXIV.Graphics.RenderHooks",true)!;
        var hooks=RuntimeHelpers.GetUninitializedObject(type);
        void Set(string name,object? value)=>type.GetField(name,any)!.SetValue(hooks,value);

        // The real tracker, holding one nameplate command.
        var trackerType=assembly.GetType("AcrylicXIV.Graphics.UiAddonCommandTracker",true)!;
        var tracker=RuntimeHelpers.GetUninitializedObject(trackerType);
        var commands=trackerType.GetField("commands",any)!;
        var map=(System.Collections.IDictionary)Activator.CreateInstance(commands.FieldType)!;
        nint beacon=Command(0x20,Depth),marker=Command(1),plate=Command(0x20,Depth),window=Command(0x20);
        map[plate]=Enum.ToObject(commands.FieldType.GetGenericArguments()[1],1);
        commands.SetValue(tracker,map);
        Set("addonCommands",tracker);

        var frameType=type.GetField("recordingFrame",any)!.FieldType;
        object Frame(bool exclude,bool skip)
        {
            var f=Activator.CreateInstance(frameType)!;
            frameType.GetProperty("ExcludeNameplates")!.SetValue(f,exclude);
            frameType.GetProperty("SkipEffect")!.SetValue(f,skip);
            return f;
        }
        var entries=(AcrylicNameplates.Entry*)NativeMemory.AllocZeroed(5*16);
        var foreign=(AcrylicNameplates.Entry*)NativeMemory.AllocZeroed(5*16);
        var server=(AtkServer*)NativeMemory.AllocZeroed((nuint)sizeof(AtkServer));
        Set("beaconBoundaryCommand",Pointer.Box((void*)marker,typeof(AtkUICommandClipMask*)));
        Set("beaconEntries",Pointer.Box(entries,typeof(AtkUICommandEntry*)));

        var consume=type.GetMethod("ConsumeUiList",any)!;
        nint[]? seen=null;
        AtkServer.Delegates.ProcessUICommandsAlt original=(s,_)=>
            seen=Enumerable.Range(0,(int)s->UICommandCount).Select(i=>((AcrylicNameplates.Entry*)s->UICommandList)[i].Command).ToArray();
        nint[] Run(bool exclude=true,bool skip=false,bool installed=true,bool otherList=false)
        {
            nint[] input=[beacon,marker,plate,window];
            var list=otherList?foreign:entries;
            for(int i=0;i<input.Length;i++)list[i]=new(){Command=input[i]};
            server->UICommandList=(AtkUICommandEntry*)list;
            server->UICommandCount=(uint)input.Length;
            Set("recordingFrame",Frame(exclude,skip));
            Set("beaconBoundaryInstalled",installed);
            seen=null;
            consume.Invoke(hooks,[Pointer.Box(server,typeof(AtkServer*)),true,original]);
            return seen!;
        }
        nint[] before=[beacon,marker,plate,window],after=[beacon,plate,marker,window];
        Check(Run().SequenceEqual(before),"released AcrylicXIV order");
        var log=new List<string>();
        using(var fix=new AcrylicNameplates(log.Add))
        {
            fix.Refresh(null);
            Check(log.Count==0&&Run().SequenceEqual(before),"not loaded");
            fix.Refresh(version);
            Check(Run().SequenceEqual(after),"patched order: "+string.Join(" | ",log));
            Check(fix.Report.Contains("最近跨过 1 条"),"report");
            Check(Run(exclude:false).SequenceEqual(before),"exclusion off");
            Check(Run(skip:true).SequenceEqual(before),"skipped frame");
            Check(Run(installed:false).SequenceEqual(before),"no beacon");
            Check(Run(otherList:true).SequenceEqual(before),"foreign list");
            fix.Refresh(version);
            Check(log.Count==2&&log[1].Contains("已跨过 1 条")&&Run().SequenceEqual(after),"repeat refresh");
            fix.Refresh(new Version(99,0));
            Check(Run().SequenceEqual(before)&&fix.Status.Contains("不处理"),"unknown version");
        }
        using(var fix=new AcrylicNameplates(log.Add))
        {
            fix.Refresh(version);
            Check(Run().SequenceEqual(after),"plugin reload");
            // A broken tracker must not break AcrylicXIV's own call.
            Set("addonCommands",null);
            Check(Run().SequenceEqual(before)&&fix.Status.Contains("已停用"),"failure keeps the original");
            Set("addonCommands",tracker);
        }
        Check(Run().SequenceEqual(before),"dispose restores");
        context.Unload();
    }
}
