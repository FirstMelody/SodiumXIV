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
        var draw=ImGui.GetForegroundDrawList(ImGui.GetMainViewport());
        draw.AddRectFilled(new Vector2(20,20),new Vector2(80,80),0xffffffff);
        if(frame==1024)tail.Dispose();
        ImGui.Render();
        int count=0;
        for(int index=0;index<draw.CmdBuffer.Size;++index){
            var command=draw.CmdBuffer[index];
            if((nint)command.UserCallback==marker)count++;
            if(command.ElemCount!=0&&count!=0)throw new Exception("Geometry after submit");
        }
        if(count!=(frame==1024?0:1))throw new Exception($"Frame {frame}: markers {count}");
    }
    long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
    ImGui.DestroyContext();
    if(allocated!=0)throw new Exception($"Frame tail allocated {allocated} bytes");
    Console.WriteLine($"PASS: 1024 late drawings, one marker per frame, cancellation, {allocated} B allocated after warmup");
}
