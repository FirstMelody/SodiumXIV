using System.IO.MemoryMappedFiles;

namespace FramePerfect;

// The control channel can mute LW without constructing the scene controller.
// Shared ReShade must keep its own effects enabled and its preset unchanged.
internal static class LightMaster
{
    internal static int Publish(MemoryMappedViewAccessor view,bool shared,bool active,int mix,bool visible,int last){
        int state;
        if(shared){
            state=(active?mix:2)|(visible?8:0);
            view.Write(344,Environment.TickCount64);
            if(state!=last)view.Write(320,state);
        }else{
            state=active?1:2;
            if(state!=last)view.Write(56,state);
        }
        return state;
    }

    internal static void Release(MemoryMappedViewAccessor view,bool shared,int last,bool handoff){
        if(last==0)return;
        if(shared){
            if(view.ReadInt32(320)!=last)return;
            view.Write(320,0);
            if(view.Capacity>=360&&view.ReadInt32(352)==1)view.Write(356,0);
        }else if(view.ReadInt32(56)==last){
            // Zero restores the original (often enabled) SodiumLight preset.
            view.Write(56,handoff?0:2);
        }
    }
}

// Lightwarden 1.208.4. The renderer owns status fields in both blocks. Only
// write documented input offsets and publish each block with its own sequence.
internal sealed class LightLink : IDisposable
{
    internal const string RendererHash="FA8DEB58652DA6CC1A568B7E3D00D1E29328C6209E0562D000EC2FC35CC30D5E";
    const int Scene=256;
    readonly MemoryMappedViewAccessor fx,game;
    readonly long window;
    int fxSeq,frameSeq,sceneSeq;
    long last;
    bool closed;
    internal int Matched=>fx.ReadInt32(24)==fxSeq?fx.ReadInt32(28):0;
    internal uint Post=>game.ReadUInt32(Scene+3748);
    internal bool SceneAlive=>Environment.TickCount64-game.ReadInt64(Scene+80) is >=0 and <1500;

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    internal static LightLink Open(long window){
        // The local control add-on and the game renderer create both mappings.
        using var control=MemoryMappedFile.OpenExisting(@"Local\SodiumXIV.Light."+Environment.ProcessId,MemoryMappedFileRights.ReadWrite);
        using var shared=MemoryMappedFile.OpenExisting(@"Local\FFXIVDofBridge.v1",MemoryMappedFileRights.ReadWrite);
        return new(control,shared,window);
    }
    internal LightLink(MemoryMappedFile control,MemoryMappedFile shared,long hwnd){
        window=hwnd;
        fx=control.CreateViewAccessor(0,320);
        try{
            game=shared.CreateViewAccessor(0,4096);
            if(fx.ReadUInt32(0)!=0x584C5753||fx.ReadUInt32(4)!=LightLook.Layout)
                throw new InvalidDataException("控制组件版本不一致，请更新后重启");
            Validate(0,0x42464F44,3);
            Validate(Scene,0x4853574C,65);
            var now=Environment.TickCount64;
            if(now-game.ReadInt64(48) is <0 or >1500)throw new IOException("渲染组件尚未提交画面");
            if(Recent(fx.ReadInt64(16))||Recent(game.ReadInt64(40))||Recent(game.ReadInt64(Scene+48)))
                throw new IOException("其他控制端正在写入，已让位");
            bool Recent(long t)=>t!=0&&now-t<2000;
            frameSeq=game.ReadInt32(8);
            sceneSeq=game.ReadInt32(Scene+8);
            fxSeq=fx.ReadInt32(8);
        }catch{game?.Dispose();fx.Dispose();throw;}
    }
    void Validate(int start,uint magic,uint version){
        var id=game.ReadUInt32(start);
        if(id!=0&&(id!=magic||game.ReadUInt32(start+4)!=version))
            throw new InvalidDataException("光照通信协议不匹配，已停止写入");
    }
    static int Next(int s){
        var next=unchecked((s&~1)+2);
        return next==0?2:next;
    }
    bool Owned()=>game.ReadInt32(8)==frameSeq&&game.ReadInt32(Scene+8)==sceneSeq&&
        (last==0||(game.ReadInt64(40)==last&&game.ReadInt64(Scene+48)==last));
    internal void Suspend(LightLook look,bool changed){
        if(!Owned()||fx.ReadInt32(8)!=fxSeq)throw new IOException("检测到其他控制端，已停止写入");
        if(last!=0){
            game.Write(40,0L);
            game.Write(Scene+48,0L);
            last=0;
        }
        PublishEffects(look,changed,Environment.TickCount64,true);
    }
    internal void Tick(LightLook look,bool changed,float fov,float aspect,float near,int mode){
        if(!Owned()||fx.ReadInt32(8)!=fxSeq)throw new IOException("检测到其他控制端，已停止写入");
        var now=Environment.TickCount64;
        if(now-game.ReadInt64(48) is <0 or >2200)throw new IOException("等待渲染组件恢复");
        changed|=last==0;
        PublishEffects(look,changed,now,false);
        PublishFrame(look,changed,fov,aspect,near,mode,now);
    }
    void PublishEffects(LightLook look,bool changed,long now,bool mute){
        if(changed){
            fxSeq=Next(fxSeq);
            fx.Write(8,fxSeq-1);
            Thread.MemoryBarrier();
            fx.Write(12,LightLook.Effects);
            fx.Write(32,window);
            for(int i=0;i<LightLook.Effects;i++){
                var setting=LightLook.All[i];
                fx.Write(64+i*4,mute&&setting.Kind=='T'?0f:look.Current[setting.Key]);
            }
            fx.Write(16,now);
            Thread.MemoryBarrier();
            fx.Write(8,fxSeq);
        }else fx.Write(16,now);

    }
    void PublishFrame(LightLook look,bool changed,float fov,float aspect,float near,int mode,long now){
        frameSeq=Next(frameSeq);
        game.Write(8,frameSeq-1);
        Thread.MemoryBarrier();
        if(changed){
            game.Write(0,0x42464F44);game.Write(4,3);
            game.Write(16,0);game.Write(20,0);
            game.Write(24,0f);game.Write(28,0f);game.Write(32,1f);
            game.Write(76,0);game.Write(96,0);
        }
        game.Write(12,mode);
        game.Write(64,float.IsFinite(fov)&&fov is >0 and <3.15f?fov:0);
        game.Write(68,float.IsFinite(aspect)&&aspect>0?aspect:0);
        game.Write(72,float.IsFinite(near)&&near>0?near:0);
        game.Write(40,now);
        Thread.MemoryBarrier();
        game.Write(8,frameSeq);

        sceneSeq=Next(sceneSeq);
        game.Write(Scene+8,sceneSeq-1);
        Thread.MemoryBarrier();
        if(changed)PublishScene(look);
        game.Write(Scene+48,now);
        Thread.MemoryBarrier();
        game.Write(Scene+8,sceneSeq);
        last=now;
    }
    void PublishScene(LightLook look){
        void F(int offset,float value)=>game.Write(Scene+offset,value);
        void I(int offset,int value)=>game.Write(Scene+offset,value);
        I(0,0x4853574C);I(4,65);
        // Baseline bias, contact tracing, AO, bounce and reflection parameters.
        F(20,1);F(24,8);I(36,0);F(44,.5f);F(56,.001f);F(60,1);
        F(100,.15f);F(104,40);I(108,16);F(124,1);F(128,120);I(136,0);I(140,1);
        F(164,.5f);I(172,0);I(176,0);I(204,0);F(208,.4f);F(212,.65f);F(228,1);
        I(232,0);F(256,1);I(260,0);I(300,0);F(336,1);F(340,1);F(344,1);
        F(348,-1);I(360,0);F(384,1);
        // No stale advanced lamp, autofocus or debug requests after hand-off.
        foreach(int offset in Inactive)I(offset,0);
        I(3744,31); // Before UI, preserve alpha, motion, scene and FG hand-off.
        for(int i=LightLook.Effects;i<LightLook.All.Length;i++){
            var key=LightLook.All[i];
            var value=look.Current[key.Key];
            if(key.Kind=='F')F(key.Offset,value);else I(key.Offset,(int)value);
        }
    }
    static readonly int[] Inactive=[1248,1260,1568,2632,2664,2696,2716,2776,2816,2860,2864,2944,2972,3460,3464,3468,3472,3496,3692,3740,3788];
    public void Dispose(){
        if(closed)return;
        closed=true;
        try{
            if(fx.ReadInt32(8)==fxSeq)fx.Write(16,0L);
            if(last!=0&&Owned()){
                game.Write(40,0L);
                game.Write(Scene+48,0L);
            }
        }finally{game.Dispose();fx.Dispose();}
    }
}
