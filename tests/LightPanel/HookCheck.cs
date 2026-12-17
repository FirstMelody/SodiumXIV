using System.Reflection;
using System.Runtime.InteropServices;

internal static class HookCheck
{
    private delegate int Add(int input);

    internal static void Run(Assembly panel,string lib,string fixture)
    {
        // Only exercise our standalone test export. Do not run inside the game.
        NativeLibrary.Load(Path.GetFullPath(Path.Combine(lib,"Dalamud.Boot.dll")));
        var module=NativeLibrary.Load(Path.GetFullPath(fixture));
        var entry=NativeLibrary.GetExport(module,"AddOne");
        var invoke=Marshal.GetDelegateForFunctionPointer<Add>(entry);
        byte[] Head(){
            var bytes=new byte[16];
            Marshal.Copy(entry,bytes,0,bytes.Length);
            return bytes;
        }
        var initial=Head();
        var type=panel.GetType("Lightwarden.RestoringHook`1",true)!.MakeGenericType(typeof(Add));
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var ctor=type.GetConstructors(flags).Single();
        var enter=type.GetMethod("Enter",flags)!;
        var original=enter.ReturnType.GetProperty("Original",flags)!;
        var dalamud=Assembly.Load("Dalamud");
        var tracked=dalamud.GetType("Dalamud.Hooking.Internal.HookManager",true)!
            .GetProperty("TrackedHooks",BindingFlags.Static|BindingFlags.NonPublic)!.GetValue(null)!;
        int Count()=>(int)tracked.GetType().GetProperty("Count")!.GetValue(tracked)!;
        var before=Count();
        Add unused=value=>value;
        ((IDisposable)ctor.Invoke([entry,unused])).Dispose();
        for(int round=0;round<64;round++){
            if(round==32){
                // Reproduce the old backend's disabled forwarding chain in the fixture.
                var old=dalamud.GetType("Dalamud.Hooking.Internal.ReloadedHook`1",true)!
                    .MakeGenericType(typeof(Add)).GetConstructors(flags).Single();
                for(int i=0;i<3;i++)((IDisposable)old.Invoke([entry,unused,panel])).Dispose();
                if(initial.SequenceEqual(Head())||invoke(1)!=2)throw new Exception("missing legacy chain");
                initial=Head();
            }
            IDisposable? hook=null;
            Add detour=value=>{
                using var call=(IDisposable)enter.Invoke(hook,null)!;
                if(round%2==1)hook!.Dispose(); // in flight while disabled
                return ((Add)original.GetValue(call)!)(value)+10;
            };
            using(hook=(IDisposable)ctor.Invoke([entry,detour])){
                type.GetMethod("Enable",flags)!.Invoke(hook,null);
                if(invoke(1)!=12)throw new Exception("detour or trampoline failed");
            }
            hook.Dispose();
            if(Count()!=before||!initial.SequenceEqual(Head())||invoke(1)!=2||detour(1)!=12)
                throw new Exception($"unrestored entry or failed late call at {round}");
        }
        Console.WriteLine("PASS 32 clean and 32 legacy-chain cycles, hook count, original bytes, in-flight disposal and late callbacks");
    }
}
