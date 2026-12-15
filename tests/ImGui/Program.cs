using System.Numerics;
using System.Runtime.InteropServices;
using Dalamud.Bindings.ImGui;
using FramePerfect;

unsafe {
    ImGui.CreateContext();
    var io=ImGui.GetIO();
    io.Handle->IniFilename=null;
    io.DisplaySize=new Vector2(640,480);
    io.DeltaTime=1f/60;
    byte* pixels;
    int width,height;
    io.Fonts.GetTexDataAsRGBA32(0,&pixels,&width,&height);
    ImDrawCallback callback=(_,_)=>{};
    var marker=Marshal.GetFunctionPointerForDelegate(callback);
    using var tail=new UiTail(callback,Console.WriteLine);
    long before=0;
    for(int frame=0;frame<=1024;++frame){
        if(frame==24)before=GC.GetAllocatedBytesForCurrentThread();
        ImGui.NewFrame();
        tail.Queue();tail.Queue();
        ImGui.GetBackgroundDrawList().AddImage(1UL,new Vector2(10,10),new Vector2(40,40));
        ImGui.SetNextWindowSize(new Vector2(200,150));
        ImGui.Begin("##Overlay"u8);
        var origin=ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddImage(2UL,origin,origin+new Vector2(40,40));
        ImGui.End();
        var draw=ImGui.GetForegroundDrawList(ImGui.GetMainViewport());
        draw.AddRectFilled(new Vector2(20,20),new Vector2(80,80),0xffffffff);
        if(frame==1024)tail.Dispose();
        ImGui.Render();
        int count=0,images=0;
        var data=ImGui.GetDrawData().Handle;
        for(int list=0;list<data->CmdListsCount;list++){
            var commands=data->CmdLists[list]->CmdBuffer;
            for(int index=0;index<commands.Size;++index){
                var command=commands[index];
                if((nint)command.UserCallback==marker)count++;
                if(command.ElemCount!=0&&count!=0)throw new Exception("Geometry after submit");
                if(command.ElemCount!=0&&command.TextureId.Handle is 1 or 2)images|=(int)command.TextureId.Handle;
            }
        }
        if(images!=3)throw new Exception($"Frame {frame}: missing background or window images");
        if(count!=(frame==1024?0:1))throw new Exception($"Frame {frame}: markers {count}");
    }
    long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
    ImGui.DestroyContext();
    if(allocated!=0)throw new Exception($"Frame tail allocated {allocated} bytes");
    Console.WriteLine($"PASS: 1024 late background, window and foreground draws, one marker per frame, cancellation, {allocated} B allocated after warmup");
}
