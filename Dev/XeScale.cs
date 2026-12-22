namespace FramePerfect;

// DoSetTargetCommand precedes the actual D3D bind. Record only identities,
// never retain or dereference a previous command's resources.
internal struct XeUiPair
{
    private nint back,color,depth,scene;
    // sceneDepth is only set where the game draws UI on the scene depth, see UiDepth.
    internal bool Match(nint swap,nint swapDepth,nint target,nint uiDepth,bool hasDepth,bool full,nint sceneDepth=0){
        bool ready=full&&hasDepth&&swap!=0&&target!=0&&target!=swap&&swap==back&&color==target&&
            (swapDepth==depth&&UiDepth.Matches(uiDepth,swapDepth,0)||
             sceneDepth==scene&&UiDepth.Matches(uiDepth,0,sceneDepth));
        this=default;
        if(!hasDepth&&full&&target!=swap){back=swap;color=target;depth=swapDepth;scene=sceneDepth;}
        return ready;
    }
}

// The game draws UI on the scene depth when it has the size of the UI target
// (100% render scale), and on the swap chain depth otherwise. Full-size FP16
// scene passes bind colour, then scene depth, in the same order. Only the
// 8-bit UI target may use this rule.
internal static class UiDepth
{
    internal static nint Scene(nint depth,uint depthW,uint depthH,uint targetW,uint targetH,bool uiFormat)=>
        uiFormat&&depthW==targetW&&depthH==targetH?depth:0;
    internal static bool Matches(nint bound,nint swapDepth,nint sceneDepth)=>
        bound!=0&&(bound==swapDepth||bound==sceneDepth);
}

// Applies only to the game's spatial input path. The RTX DLSS input path
// already drives its own feature creation, range and sharpness.
internal readonly record struct XeScale(int Mode,float Percent,bool Locked,float Sharpness)
{
    internal const int Custom=8;
    internal static readonly XeScale Default=new(0,66.7f,true,0);
    internal static XeScale From(int mode,float percent,bool locked,float sharpness)=>new(
        mode is >=0 and <=Custom?mode:0,
        float.IsFinite(percent)?Math.Clamp(percent,100f/3,100):Default.Percent,
        locked,float.IsFinite(sharpness)?Math.Clamp(sharpness,0,1):0);
    internal float Ratio=>Mode switch{
        1=>1,2=>1/1.3f,3=>1/1.5f,4=>1/1.7f,5=>.5f,6=>1/2.3f,7=>1/3f,Custom=>Percent/100f,_=>0
    };
    internal int Quality{
        get{
            if(Mode==0)return 0;
            if(Locked&&Mode!=Custom)return 107-Mode;
            // The spatial controller can go down to 2/3 of its maximum.
            // Pick one SDK range for that whole interval, never rebuild per frame.
            float minimum=Locked?Ratio:Ratio*(2f/3);
            return minimum>=1?106:minimum>=1/1.3f?105:minimum>=1/1.5f?104:
                minimum>=1/1.7f?103:minimum>=.5f?102:minimum>=1/2.3f?101:100;
        }
    }
    internal static bool SmallPass(uint outputW,uint outputH,uint w,uint h,uint nextW,uint nextH)=>
        w>=128&&h>=72&&w<outputW&&h<outputH&&nextW>0&&nextH>0&&
        // A quarter-display allocation can hold a much smaller active viewport.
        // The bridge checks that viewport and the texture identity at the next bind.
        ((nextW<=w/2+1&&nextH<=h/2+1)||(nextW==outputW/4&&nextH==outputH/4))&&
        Math.Abs((long)nextW*h-(long)nextH*w)<=3L*Math.Max(w,h);

    // Resolve the same active rect at the auxiliary bind and at submission.
    // A display-sized pair alone cannot prove the active subrect. Require the
    // game's applied (not requested) height and matching aspect as well.
    internal static bool SpatialSize(uint outputW,uint outputH,ushort appliedH,float scale,ref uint w,ref uint h,
                                     uint depthW,uint depthH,uint motionW,uint motionH,out bool paired){
        paired=false;
        if(!SceneSize(outputW,outputH,appliedH,scale,ref w,ref h,depthW,depthH,motionW,motionH))return false;
        paired=depthW==motionW&&depthH==motionH&&(
            (depthW==w&&depthH==h)||
            (depthW==outputW&&depthH==outputH&&w<outputW&&h<outputH&&appliedH==h&&
             Math.Abs((long)w*outputH-(long)h*outputW)<=Math.Max(outputW,outputH)));
        return true;
    }

    internal static bool SceneSize(uint outputW,uint outputH,ushort appliedH,float scale,ref uint w,ref uint h,
                                   uint depthW=0,uint depthH=0,uint motionW=0,uint motionH=0){
        // RTM can expose the display allocation or round the width differently
        // from the actual scene. Trust a smaller, aspect-matched pair only when
        // both frame resources agree. Preserve a smaller active dynamic subrect.
        bool paired=depthW==motionW&&depthH==motionH&&depthW>=128&&depthH>=72&&
            depthW<outputW&&depthH<outputH&&
            Math.Abs((long)depthW*outputH-(long)depthH*outputW)<=3L*Math.Max(outputW,outputH);
        if(paired&&(appliedH<72||appliedH+3>=depthH)&&
           ((w==outputW&&h==outputH)||(Math.Abs((long)w-depthW)<=3&&Math.Abs((long)h-depthH)<=3))){
            w=depthW;h=depthH;
        }
        if(w==outputW&&h==outputH){
            if(appliedH>=72&&appliedH<h){
                // Some clients report the output allocation even for scaled
                // rendering. The bridge still checks the exact scene SRV.
                w=(uint)((ulong)outputW*appliedH/outputH);
                h=appliedH;
            }else if(scale<.999f)return false;
        }
        return w>=128&&h>=72&&w<=outputW&&h<=outputH&&w*3+2>=outputW&&h*3+2>=outputH&&
            (!paired||w<=depthW&&h<=depthH);
    }
}

// Remember only values we actually override. Changes from the game settings
// menu while active become the new restore point, including dynamic scaling.
internal sealed class XeScaleOverride
{
    private nint owner;
    private float saved,last;
    private byte savedDynamic,lastDynamic;
    private long retry;
    internal bool Active=>owner!=0;
    internal bool Update(nint address,ref float scale,ref byte dynamicFlag,XeScale options,long now){
        if(owner!=address){owner=0;retry=0;}
        if(address==0)return false;
        if(options.Mode==0){
            if(!Active)return false;
            owner=0;retry=0;
            bool restoreScale=scale==last&&scale!=saved;
            bool restoreDynamic=dynamicFlag==lastDynamic&&dynamicFlag!=savedDynamic;
            if(restoreScale)scale=saved;
            if(restoreDynamic)dynamicFlag=savedDynamic;
            return restoreScale||restoreDynamic;
        }
        if(!float.IsFinite(scale)||scale<=0||scale>1.01f)return false;
        var requested=options.Ratio;
        byte dynamic=options.Locked?(byte)0:(byte)1;
        if(Active&&last==requested&&lastDynamic==dynamic&&now<retry)return false;
        if(!Active||scale!=last)saved=scale;
        if(!Active||dynamicFlag!=lastDynamic)savedDynamic=dynamicFlag;
        owner=address;
        last=requested;lastDynamic=dynamic;
        if(scale==requested&&dynamicFlag==dynamic)return false;
        scale=requested;dynamicFlag=dynamic;
        retry=now+3000;
        return true;
    }
}
