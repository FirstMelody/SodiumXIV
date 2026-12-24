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
    const string key="SodiumXIV.WorldGuides.v1";
    var old=new WorldGuideMarkers(()=>true,_=>throw new Exception("stale editor provider"));
    var stale=(Action<bool>)AppDomain.CurrentDomain.GetData(key)!;
    bool active=true;
    int phase=0;
    using(var guides=new WorldGuideMarkers(()=>active,start=>{
        if(start==1&&phase==0)phase=1;
        else if(start==0&&phase==1)phase=2;
        else throw new Exception("Unexpected guide marker");
    })){
        old.Dispose();
        var mark=(Action<bool>)AppDomain.CurrentDomain.GetData(key)!;
        foreach(bool enabled in new[]{true,false,true}){
            active=enabled;
            phase=0;
            ImGui.NewFrame();
            var bg=ImGui.GetBackgroundDrawList();
            bg.AddImage(1UL,new(0,0),new(8,8));
            bg.AddDrawCmd();
            bg.ChannelsSplit(3);
            stale(true);
            mark(true);
            bg.ChannelsSetCurrent(2);
            bg.AddImage(4UL,new(1,1),new(8,8));
            bg.ChannelsSetCurrent(0);
            bg.AddImage(2UL,new(2,2),new(8,8));
            bg.ChannelsSetCurrent(1);
            bg.AddImage(3UL,new(3,3),new(8,8));
            bg.ChannelsSetCurrent(0);
            mark(false);
            bg.ChannelsSetCurrent(1);
            bg.ChannelsMerge();
            ImGui.Render();
            var list=ImGui.GetDrawData().Handle->CmdLists[0];
            int order=0;
            for(int i=0;i<list->CmdBuffer.Size;i++){
                var cmd=list->CmdBuffer[i];
                if(cmd.UserCallback!=null)
                    Marshal.GetDelegateForFunctionPointer<ImDrawCallback>((nint)cmd.UserCallback)(list,&cmd);
                if(cmd.ElemCount==0)continue;
                int image=(int)cmd.TextureId.Handle;
                if(image!=++order||phase!=(enabled?Math.Min(2,image-1):0))
                    throw new Exception($"Wrong editor draw order, image {image}, phase {phase}");
            }
            if(order!=4)throw new Exception("Missing editor channel");
        }
    }
    if(AppDomain.CurrentDomain.GetData(key)!=null)throw new Exception("World guide provider leaked");
    Console.WriteLine("PASS world guide callback ordering, toolbar and fixed notices, disabled, reload and cleanup");
    ImDrawCallback callback=(_,_)=>{};
    var marker=Marshal.GetFunctionPointerForDelegate(callback);
    using var tail=new UiTail(callback,Console.WriteLine);
    // With all UI hidden the output callback may be the only draw command.
    ImGui.NewFrame();
    tail.Queue();
    ImGui.Render();
    var empty=ImGui.GetDrawData().Handle;
    if(empty->TotalVtxCount!=0||empty->CmdListsCount!=1||
       (nint)empty->CmdLists[0]->CmdBuffer[0].UserCallback!=marker)
        throw new Exception("Hidden UI lost the output marker or drew visible geometry");
    var samples=new float[240];
    var points=new Vector2[240];
    Array.Fill(samples,4f);
    samples[70]=samples[71]=samples[239]=20f;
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
        var runs=HudGraph.Draw(draw,samples,points,8,new(0,0),new(239,18),0xff00ffff,0xffffffff);
        if(runs!=4||points[0]!=new Vector2(0,9)||points[70]!=new Vector2(70,1)||points[239]!=new Vector2(239,1))
            throw new Exception("Invalid HUD graph segmentation");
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
    if(args.Contains("--bench")){
        // Compare identical 240-sample traces in alternating order. This
        // measures CPU-side draw-list construction, not game frame rate.
        double Measure(bool batched){
            long ticks=0;
            for(int i=0;i<1100;i++){
                ImGui.NewFrame();
                var list=ImGui.GetBackgroundDrawList();
                long start=System.Diagnostics.Stopwatch.GetTimestamp();
                if(batched)HudGraph.Draw(list,samples,points,8,new(0,0),new(239,18),0xff00ffff,0xffffffff);
                else for(int j=1;j<samples.Length;j++)
                    list.AddLine(points[j-1],points[j],samples[j]>8?0xffffffff:0xff00ffff,1.4f);
                if(i>=100)ticks+=System.Diagnostics.Stopwatch.GetTimestamp()-start;
                ImGui.Render();
            }
            return ticks*1000.0/System.Diagnostics.Stopwatch.Frequency;
        }
        for(int i=0;i<4;i++)Console.WriteLine($"HUD draw us: {(i%2==0?"lines":"batch")} {Measure(i%2!=0):F2}");
    }
    ImGui.DestroyContext();
    if(allocated!=0)throw new Exception($"Frame tail allocated {allocated} bytes");
    Console.WriteLine($"PASS: 1024 late background, window and foreground draws, one marker per frame, cancellation, {allocated} B allocated after warmup");
}
