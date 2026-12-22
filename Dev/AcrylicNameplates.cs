using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using FFXIVClientStructs.FFXIV.Component.GUI;
using HarmonyLib;

namespace FramePerfect;

// AcrylicXIV captures the scene before the game draws nameplates, so they stay
// sharp behind windows. Its capture marker is moved behind them until a release
// with https://github.com/MapleRecall/AcrylicXIV/pull/6 is out. Only the marker
// moves, inside AcrylicXIV's own copy of the UI list.
internal sealed class AcrylicNameplates(Action<string> log): IDisposable
{
    // Checked against these releases. Newer ones are left alone.
    private static readonly Version[] Known=[new(0,1,1,0),new(0,1,2,0)];
    private static readonly List<Target> Targets=[];
    private static Action<string>? failed,write;
    private static volatile int moved;
    private readonly Harmony harmony=new("SodiumXIV.AcrylicNameplates."+Guid.NewGuid().ToString("N"));
    private readonly List<WeakReference<Assembly>> retired=[];
    private Version? loaded;

    internal string Status { get; private set; }="未加载";
    internal string Report => Targets.Count>0?$"{Status} · 最近跨过 {moved} 条":Status;

    internal void Refresh(Version? version)
    {
        if(version==loaded&&(version==null||Targets.Count>0||!Known.Contains(version)))return;
        Remove();
        loaded=version;
        if(version==null){Status="未加载";return;}
        if(!Known.Contains(version)){Set($"{version} 不处理");return;}
        try
        {
            // An unloaded copy can linger until it is collected.
            foreach(var assembly in AssemblyLoadContext.All.SelectMany(c=>c.Assemblies).ToArray())
                if(assembly.GetName() is {Name:"AcrylicXIV"} name&&name.Version==version&&
                    !retired.Any(r=>r.TryGetTarget(out var old)&&old==assembly))Patch(assembly);
            Set(Targets.Count>0?$"{version} 已处理铭牌模糊":$"{version} 未找到程序集");
        }
        catch(Exception e)
        {
            Remove();
            Set($"{version} 处理失败，保持原样：{e.GetBaseException().Message}");
        }
    }

    internal void Patch(Assembly assembly)
    {
        var target=new Target(assembly);
        failed=Fail;
        write=log;
        Targets.Add(target);
        harmony.Patch(target.Consume,prefix:new HarmonyMethod(typeof(AcrylicNameplates),nameof(BeforeConsume)));
    }

    private void Set(string status){Status=status;log("AcrylicXIV "+status);}

    // Unpatching here would replace the method that is running.
    private void Fail(string reason)=>Set($"{loaded} 处理失败，已停用：{reason}");

    private void Remove()
    {
        var methods=Targets.Select(t=>t.Consume).ToHashSet<MethodBase>();
        foreach(var target in Targets)retired.Add(new(target.Hooks.Assembly));
        Targets.Clear();
        retired.RemoveAll(r=>!r.TryGetTarget(out _));
        moved=0;
        if(methods.Count==0)return;
        harmony.UnpatchAll(harmony.Id);
        // Harmony remembers every replacement it ever built. The one that calls
        // BeforeConsume would keep this plugin loaded after a reload or update.
        if(typeof(Harmony).Assembly.GetType("HarmonyLib.HarmonySharedState")?
            .GetField("originals",BindingFlags.Static|BindingFlags.NonPublic)?.GetValue(null) is Dictionary<MethodInfo,MethodBase> originals)
            lock(originals)
                foreach(var stale in originals.Where(p=>methods.Contains(p.Value)).Select(p=>p.Key).ToArray())originals.Remove(stale);
    }

    public void Dispose(){Remove();failed=write=null;}

    private static unsafe void BeforeConsume(object __instance,AtkServer* __0)
    {
        Target? target=null;
        foreach(var t in Targets)if(t.Hooks==__instance.GetType())target=t;
        if(target==null||target.Failed||__0==null)return;
        try
        {
            // Same conditions as ConsumeUiList. Another plugin's list is not touched.
            var entries=(Entry*)target.Entries(__instance);
            if(target.Ready(__instance)==0||entries==null||(Entry*)__0->UICommandList!=entries||__0->UICommandCount>65536)return;
            var list=new Span<Entry>(entries,(int)__0->UICommandCount);
            nint marker=target.Marker(__instance);
            Func<nint,bool> excluded=c=>target.Excluded(__instance,c);
            // One line for the first success, and one if nameplates are there but something is in the way.
            string? layout=target.Reported||target.Blocked||++target.Calls%300!=0?null:Describe(list,marker,excluded);
            moved=Move(list,marker,excluded);
            if(moved>0&&!target.Reported)
            {
                target.Reported=true;
                write?.Invoke($"AcrylicXIV 截取点已跨过 {moved} 条铭牌绘制");
            }
            else if(moved==0&&layout?.Contains('P')==true)
            {
                target.Blocked=true;
                write?.Invoke($"AcrylicXIV 截取点未移动 · {layout}");
            }
        }
        catch(Exception e)
        {
            target.Failed=true;
            failed?.Invoke(e.GetBaseException().Message);
        }
    }

    // Depth-priority UI, which includes the REST beacon and all nameplates but the
    // current target's, executes before ordinary UI whatever the list order. The
    // marker stays in that group and in front of everything that needs blur.
    internal static unsafe int Move(Span<Entry> entries,nint marker,Func<nint,bool> excluded)
    {
        int from=0;
        while(from<entries.Length&&entries[from].Command!=marker)from++;
        if(marker==0||from==entries.Length)return 0;
        uint band=0;
        for(int i=from-1;i>=0&&band==0;i--)if(IsDraw(entries[i].Command))band=Band(entries[i].Command);
        if(band==0)return 0;
        int to=from,count=0;
        for(int i=from+1;i<entries.Length;i++)
        {
            nint command=entries[i].Command;
            if(command==0||*(uint*)command==ClipRect)continue;
            if(!IsDraw(command))break; // ClipMask can redirect the UI.
            uint current=Band(command);
            if(current==0)continue;
            if(current!=band||!excluded(command))break;
            to=i;
            count++;
        }
        if(to==from)return 0;
        var entry=entries[from];
        entry.SortKey=entries[to].SortKey;
        entries[(from+1)..(to+1)].CopyTo(entries[from..]);
        entries[to]=entry;
        return count;
    }

    // Runs after the marker: P depth nameplate, D other depth UI, p ordinary
    // nameplate, U ordinary UI, C clip rectangle, M mask, X unknown priority.
    internal static unsafe string Describe(ReadOnlySpan<Entry> entries,nint marker,Func<nint,bool> excluded)
    {
        int from=0;
        while(from<entries.Length&&entries[from].Command!=marker)from++;
        if(from==entries.Length)return "没有标记";
        var text=new System.Text.StringBuilder($"信标 {(from>0&&IsDraw(entries[from-1].Command)?Band(entries[from-1].Command):0):X} · ");
        for(int i=from+1,runs=0;i<entries.Length&&runs<40;runs++)
        {
            char kind=Kind(entries[i].Command,excluded);
            int start=i;
            while(i<entries.Length&&Kind(entries[i].Command,excluded)==kind)i++;
            text.Append(kind).Append(i-start).Append(' ');
        }
        return text.ToString().TrimEnd();
    }
    private static unsafe char Kind(nint command,Func<nint,bool> excluded)
    {
        if(command==0)return '0';
        if(!IsDraw(command))return *(uint*)command==ClipRect?'C':'M';
        bool plate=excluded(command);
        return Band(command) switch{0x100=>plate?'P':'D',0=>plate?'p':'U',_=>'X'};
    }

    private const uint ClipRect=2;
    private static unsafe bool IsDraw(nint command)=>command!=0&&*(uint*)command>ClipRect;
    // AtkUICommandDraw priority bits, read by both ProcessUICommands variants.
    private static unsafe uint Band(nint command)=>*(uint*)(command+0x30)&0xF00;

    [StructLayout(LayoutKind.Explicit,Size=0x10)]
    internal struct Entry
    {
        [FieldOffset(0)] internal uint SortKey;
        [FieldOffset(8)] internal nint Command;
    }

    private sealed class Target
    {
        private const BindingFlags Any=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.DeclaredOnly;
        internal readonly Type Hooks;
        internal readonly MethodInfo Consume;
        internal readonly Func<object,nint> Entries,Marker,Ready;
        internal readonly Func<object,nint,bool> Excluded;
        internal bool Failed,Reported,Blocked;
        internal int Calls;

        internal Target(Assembly assembly)
        {
            Hooks=assembly.GetType("AcrylicXIV.Graphics.RenderHooks",true)!;
            Consume=Hooks.GetMethod("ConsumeUiList",Any)??throw new MissingMethodException("ConsumeUiList");
            var args=Consume.GetParameters();
            if(Consume.ReturnType!=typeof(void)||args.Length!=3||args[0].ParameterType!=typeof(AtkServer*)||args[1].ParameterType!=typeof(bool))
                throw new MissingMethodException("ConsumeUiList 参数不匹配");
            var frame=Field("recordingFrame",null);
            var addons=Field("addonCommands",null);
            Entries=Get(Field("beaconEntries",typeof(AtkUICommandEntry*)));
            Marker=Get(Field("beaconBoundaryCommand",typeof(AtkUICommandClipMask*)));
            var isExcluded=addons.FieldType.GetMethod("IsExcluded",Any)??throw new MissingMethodException("IsExcluded");
            args=isExcluded.GetParameters();
            if(isExcluded.ReturnType!=typeof(bool)||args.Length!=2||args[0].ParameterType!=typeof(AtkUICommand*)||
                args[1].ParameterType!=frame.FieldType.MakeByRefType())throw new MissingMethodException("IsExcluded 参数不匹配");
            Excluded=Build<Func<object,nint,bool>>(typeof(bool),[typeof(object),typeof(nint)],il=>
            {
                Load(il,addons);
                il.Emit(OpCodes.Ldarg_1);
                Load(il,frame,true);
                il.Emit(OpCodes.Callvirt,isExcluded);
            });
            Ready=Build<Func<object,nint>>(typeof(nint),[typeof(object)],il=>
            {
                var no=il.DefineLabel();
                Load(il,Field("beaconBoundaryInstalled",typeof(bool)));il.Emit(OpCodes.Brfalse,no);
                Load(il,Field("coverageListInstalled",typeof(bool)));il.Emit(OpCodes.Brtrue,no);
                Load(il,frame,true);il.Emit(OpCodes.Call,Flag(frame.FieldType,"ExcludeAddons"));il.Emit(OpCodes.Brfalse,no);
                Load(il,frame,true);il.Emit(OpCodes.Call,Flag(frame.FieldType,"SkipEffect"));il.Emit(OpCodes.Brtrue,no);
                il.Emit(OpCodes.Ldc_I4_1);il.Emit(OpCodes.Conv_I);il.Emit(OpCodes.Ret);
                il.MarkLabel(no);
                il.Emit(OpCodes.Ldc_I4_0);il.Emit(OpCodes.Conv_I);
            });
        }

        private FieldInfo Field(string name,Type? type)
        {
            var field=Hooks.GetField(name,Any)??throw new MissingFieldException(name);
            return type==null||field.FieldType==type?field:throw new MissingFieldException(name+" 类型不匹配");
        }

        private static MethodInfo Flag(Type type,string name)=>
            type.GetProperty(name,Any) is {GetMethod:{} get}&&get.ReturnType==typeof(bool)?get:throw new MissingMethodException(name);

        private Func<object,nint> Get(FieldInfo field)=>Build<Func<object,nint>>(typeof(nint),[typeof(object)],il=>Load(il,field));

        private void Load(ILGenerator il,FieldInfo field,bool address=false)
        {
            il.Emit(OpCodes.Ldarg_0);
            il.Emit(OpCodes.Castclass,Hooks);
            il.Emit(address?OpCodes.Ldflda:OpCodes.Ldfld,field);
        }

        private static T Build<T>(Type result,Type[] args,Action<ILGenerator> body)where T:Delegate
        {
            var method=new DynamicMethod("AcrylicNameplates",result,args,typeof(AcrylicNameplates).Module,true);
            var il=method.GetILGenerator();
            body(il);
            il.Emit(OpCodes.Ret);
            return method.CreateDelegate<T>();
        }
    }
}
