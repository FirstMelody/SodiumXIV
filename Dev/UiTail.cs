using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
namespace FramePerfect;

internal sealed unsafe class UiTail : IDisposable
{
    private readonly ImDrawCallback submit;
    private readonly Action<string> log;
    private readonly ImGuiContextHookCallback callback;
    private readonly void* pointer;
    private ImGuiContextPtr queuedContext;
    private uint pending;
    private bool fallback,disposed;

    internal UiTail(ImDrawCallback submit,Action<string> log){
        this.submit=submit;
        this.log=log;
        callback=OnFrameBuilt;
        pointer=(void*)Marshal.GetFunctionPointerForDelegate(callback);
    }

    internal void Queue(){
        if(disposed)return;
        if(!fallback){
            try{
                var context=ImGui.GetCurrentContext();
                if(pending!=0&&queuedContext==context)return;
                if(context.Handle==null)return;
                var hook=default(ImGuiContextHook);
                hook.Type=ImGuiContextHookType.EndFramePre;
                hook.Callback=pointer;
                queuedContext=context;
                pending=ImGuiP.AddContextHook(context,ref hook);
                if(pending!=0)return;
            }catch(Exception ex){log("ImGui 帧末回调不可用 · "+ex.Message);}
            fallback=true;
        }
        AddMarker();
    }

    private void OnFrameBuilt(ImGuiContext* context,ImGuiContextHook* hook){
        hook->Type=ImGuiContextHookType.PendingRemoval;
        if(pending!=hook->HookId||queuedContext.Handle!=context)return;
        pending=0;
        if(disposed)return;
        try{AddMarker();}catch(Exception ex){fallback=true;log("ImGui 提交标记 · "+ex.Message);}
    }

    private void AddMarker()=>ImGui.GetForegroundDrawList(ImGui.GetMainViewport()).AddCallback(submit,null);

    public void Dispose(){
        disposed=true;
        if(pending==0)return;
        ImGuiP.RemoveContextHook(queuedContext,pending);
        pending=0;
    }
}
