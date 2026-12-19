#pragma once
// Producer only. Keep two bounded atlases of unmodified UI regions.
// Decide once per plate. Never send different strokes to different timelines.
// Final color, game vectors, original frame and input hit boxes are untouched.
struct PlateMotion {
    static constexpr int limit=50;
    static bool supports(DXGI_FORMAT format){
        return format==DXGI_FORMAT_R8G8B8A8_UNORM||format==DXGI_FORMAT_R10G10B10A2_UNORM;
    }
    struct Box { int x,y,w,h; UINT key; };
    static_assert(sizeof(Box)==20);
    // One exterior bit per pixel. The click target need not enclose a
    // whole job icon or title. This margin is independent of camera speed.
    static constexpr int margin=31;
    struct Room { int left=margin,top=margin,right=margin,bottom=margin; };
    struct Tile { int x,y,w,h,dx,dy,previous,source,cx,cy,px,py; Room room; };
    struct Params { int W,H,rw,rh; float sx,sy; UINT groups,base; Tile tiles[2*limit]; };
    static_assert(sizeof(Params)==32+128*limit);
    Box boxes[limit]{},old[limit]{},older[limit]{};
    int oldFrom[limit]{},olderCount{};
    struct Pair { const Box *now,*prior; const int* matches; int n,last; };
    // PostDraw and Present need not refer to the same game update. Compare
    // two geometry snapshots against the SAME pair of GPU images. Never
    // queue, delay, or redisplay a frame to make the coordinates line up.
    bool usePrevious{};
    UINT settled{};
    void chooseSnapshot(const UINT* votes){
        UINT active=usePrevious?1:0,other=1-active;
        UINT good=votes[active],alt=votes[other],n=votes[active+2],m=votes[other+2];
        if(!m||!n)return;
        // Demand both more complete glyph matches and a better hit rate.
        // A pan at constant speed may make both offsets equally convincing.
        if(alt>=8 && alt>=2*good+4 && UINT64(alt)*n>UINT64(good)*m*2){
            usePrevious=!usePrevious;
            prev.groupCount=0;
            settled=0;
        }else if(good>=8 && good>=alt)settled=std::min(settled+1,3u);
        else if(alt>good||!good)settled=0;
    }
    bool enabled{},failed{};
    int count{},lastCount{},moved{};
    ComPtr<ID3D11Buffer> counters,read;
    ComPtr<ID3D11UnorderedAccessView> stats,tracking;
    bool pending{};
    // Current and previous geometry each contribute a match count and
    // a sample count. Only these four values are needed to select timing.
    static constexpr UINT counterCount=4;
    UINT samples{};
    void poll(ID3D11DeviceContext* ctx){
        if(!pending)return;
        D3D11_MAPPED_SUBRESOURCE m{};
        if(FAILED(ctx->Map(read.Get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&m)))return;
        chooseSnapshot(static_cast<const UINT*>(m.pData));
        ctx->Unmap(read.Get(),0);
        pending=false;
    }
    ComPtr<ID3D11DeviceContext> recorder;
    ComPtr<ID3D11Buffer> constants;
    struct Region {Box screen; int x,y;};
    struct Group {UINT64 members; int still;};
    struct Buffer {
        ComPtr<ID3D11Texture2D> image;
        ComPtr<ID3D11ShaderResourceView> view;
        ComPtr<ID3D11CommandList> dispatch[3];
        // Membership refers to indices in this snapshot. Look up the exact
        // previous set through the key matches, never by dispatch order.
        Group groups[limit]{};
        int groupCount{};
        UINT base{};
        Region regions[limit]{};
        int size{};
        bool locate(Box b,int& dx,int& dy,Room& room)const{
            for(int i=0;i<size;i++){
                auto& r=regions[i];
                auto s=r.screen;
                if(s.x<=b.x&&s.y<=b.y&&s.x+s.w>=b.x+b.w&&s.y+s.h>=b.y+b.h){
                    dx=r.x-s.x;dy=r.y-s.y;
                    room.left=std::min(room.left,b.x-s.x);
                    room.top=std::min(room.top,b.y-s.y);
                    room.right=std::min(room.right,s.x+s.w-b.x-b.w);
                    room.bottom=std::min(room.bottom,s.y+s.h-b.y-b.h);
                    return true;
                }
            }
            return false;
        }
    } prev,cur;
    int width{},height{};

    // Compile during CUDA input preparation, never in the game's UI callback.
    static ComPtr<ID3D11ComputeShader> compile(ID3D11Device* dev){
        static constexpr char code[]=R"(
            struct Tile { int4 rect; int2 delta; int previous; int source; int2 current; int2 history; int4 room; };
            cbuffer P:register(b0){int2 display,render;float2 scale;uint groups,base;Tile tiles[100];}
            Texture2D<float4> now:register(t0), prior:register(t1);
            Texture2D<float4> finalColor:register(t2);
            RWTexture2D<float4> clean:register(u0), ui:register(u1);
            RWTexture2D<float2> motion:register(u2);
            RWBuffer<uint> stats:register(u3);
            RWBuffer<uint> track:register(u4);
            groupshared uint touched,unsupported;
            groupshared uint edgeNow[4],edgeOld[4],edgeMoving[4],exterior[4];
            groupshared uint age,predictedOverlap,predictedMatch;
            groupshared uint pixels, previous, overlap, matching, fixedOnly, clipped, core, fading;
            groupshared int2 sumNow,sumOld;
            // First test the perimeter. Only occupied sides need a strip
            // search. Directions are left, top, right, bottom.
            int2 onSide(Tile t,uint side,int i,int inset){
                int2 p=t.rect.xy;
                if(side&1)return p+int2(i,side==1?inset:t.rect.w-1-inset);
                return p+int2(side==0?inset:t.rect.z-1-inset,i);
            }
            void perimeter(Tile t,uint lane){
                uint hit=0,detached=0;
                for(int i=lane;i<2*(t.rect.z+t.rect.w);i+=128){
                    int k=i/2;
                    uint side=(i&1)*2+(k>=t.rect.w);
                    int j=k>=t.rect.w?k-t.rect.w:k;
                    int2 p=onSide(t,side,j,0);
                    bool a=now[p+t.current].a>0,b=prior[p+t.delta+t.history].a>0;
                    if(a || b){
                        hit|=1u<<side;
                        int2 q=onSide(t,side,j,1);
                        if(now[q+t.current].a==0 || prior[q+t.delta+t.history].a==0)detached|=1u<<side;
                    }
                }
                if(hit)InterlockedOr(touched,hit);
                if(detached)InterlockedOr(unsupported,detached);
            }
            int trimLimit(int depth,uint side){
                return min(14,min(depth/4,(depth-(side&1?6:8))/2));
            }
            // Premultiplied outlines can be within the colour tolerance
            // of transparent black. Empty history never proves a fixed HUD.
            bool stationary(float4 cur,float4 last){
                return last.a>0 && all(abs(cur-last)<.012);
            }
            // Interior and exterior have separate bitsets. The extra room
            // can never shrink the test for a stationary panel inside the box.
            void edges(Tile t,uint lane){
                for(uint side=0;side<4;side++){
                    if(!(touched&(1u<<side)))continue;
                    int span=side&1?t.rect.z:t.rect.w;
                    int depth=side&1?t.rect.w:t.rect.z;
                    int trim=trimLimit(depth,side);
                    uint a=0,b=0,moving=0,outer=0;
                    for(int i=lane;i<span*(t.room[side]+trim+1);i+=128){
                        int inset=i/span-t.room[side];
                        int2 p=onSide(t,side,i%span,inset);
                        float4 cur=now[p+t.current];
                        bool was=prior[p+t.delta+t.history].a>0;
                        if(inset<0){
                            if(cur.a>0 || was)outer|=1u<<(-inset-1);
                            continue;
                        }
                        uint bit=1u<<inset;
                        if(cur.a>0){
                            a|=bit;
                            if(!stationary(cur,prior[p+t.history]))moving|=bit;
                        }
                        if(was)b|=bit;
                    }
                    InterlockedOr(edgeNow[side],a);InterlockedOr(edgeOld[side],b);
                    InterlockedOr(edgeMoving[side],moving);InterlockedOr(exterior[side],outer);
                }
            }
            int boundary(uint side,int room,int depth){
                if(!(touched&(1u<<side)))return 0;
                int trim=trimLimit(depth,side);
                uint a=edgeNow[side],b=edgeOld[side];
                // A difference-mask outline can touch the click edge on
                // one or both frames. Include it only with support one pixel in
                // on BOTH frames and a shared empty line immediately outside.
                // Do this before trimming, or a narrow stroke can blink out.
                if((a&b&2u) && room>0 && !(exterior[side]&1u)){
                    if(!(unsupported&(1u<<side)) && (((a^b)|edgeMoving[side])&1u))return -1;
                    if((a^b)&1u)return 0;
                }
                uint clear=~(a|b)&((1u<<(trim+1))-1);
                // An overlay that just appeared or disappeared has no ink on
                // the other frame. Leave the entire strip on the UI layer
                // only across two clear lines shared by BOTH frames.
                int cut=firstbitlow(clear&(clear>>1));
                if(cut>=0){
                    uint strip=(1u<<cut)-1;
                    bool transient=!(a&strip) || !(b&strip);
                    if(cut<=3 || transient || !(edgeMoving[side]&strip))return cut;
                }
                int edge=firstbitlow(~exterior[side]&((1u<<room)-1));
                return edge>=0 && (a&b&1u)?-1-edge:0;
            }
            void comparePixel(int2 p,float4 a,float4 b,int2 history,
                              inout uint both,inout uint match,inout uint fixedUi,inout uint solid,inout uint fade){
                if(a.a==0)return;
                bool was=b.a>0;
                both+=was;
                float change=abs(a.a-b.a);
                bool aligned=was && change<.12 && all(abs(a.rgb-b.rgb)<.12);
                match+=aligned;
                solid+=aligned && min(a.a,b.a)>.85;
                fade+=was && change>.20;
                if(!aligned && stationary(a,prior[p+history]))fixedUi++;
            }
            // One workgroup decides for an entire label before writing any pixel.
            [numthreads(128,1,1)] void main(uint3 group:SV_GroupID,uint lane:SV_GroupIndex){
                if(group.x>=groups)return;
                Tile t=tiles[group.x];
                if(!lane){
                    pixels=previous=overlap=matching=fixedOnly=clipped=0;
                    predictedOverlap=predictedMatch=0;
                    core=fading=0;
                    sumNow=sumOld=0;
                    touched=unsupported=0;
                    age=t.previous?track[50-base+t.previous-1]:0;
                }
                if(lane<4)edgeNow[lane]=edgeOld[lane]=edgeMoving[lane]=exterior[lane]=0;
                GroupMemoryBarrierWithGroupSync();
                perimeter(t,lane);
                GroupMemoryBarrierWithGroupSync();
                edges(t,lane);
                GroupMemoryBarrierWithGroupSync();
                int4 inset=int4(boundary(0,t.room.x,t.rect.z),boundary(1,t.room.y,t.rect.w),
                                boundary(2,t.room.z,t.rect.z),boundary(3,t.room.w,t.rect.w));
                int2 lo=t.rect.xy+inset.xy,hi=t.rect.xy+t.rect.zw-inset.zw;
                t.rect.zw=hi-lo;
                uint n=0,prev=0,both=0,match=0,fixedUi=0,bad=0,solid=0,fade=0;
                int2 posNow=0,posOld=0;
                for(int i=lane;i<t.rect.z*t.rect.w;i+=128){
                    int2 p=lo+int2(i%t.rect.z,i/t.rect.z);
                    float4 a=now[p+t.current], b=prior[p+t.delta+t.history];
                    bool visible=a.a>0, was=b.a>0;
                    n+=visible;prev+=was;
                    if((visible||was) && (any(p==lo)||any(p==hi-1)))bad++;
                    posNow+=(p-lo)*int(visible);
                    posOld+=(p-lo)*int(was);
                    comparePixel(p,a,b,t.history,both,match,fixedUi,solid,fade);
                }
                InterlockedAdd(pixels,n);InterlockedAdd(previous,prev);
                InterlockedAdd(sumNow.x,posNow.x);InterlockedAdd(sumNow.y,posNow.y);
                InterlockedAdd(sumOld.x,posOld.x);InterlockedAdd(sumOld.y,posOld.y);
                InterlockedAdd(clipped,bad);
                InterlockedAdd(predictedOverlap,both);InterlockedAdd(predictedMatch,match);
                GroupMemoryBarrierWithGroupSync();
                // Click bounds and glyphs round independently. A changing
                // background can add/remove a few faint outline pixels in
                // difference mode. Use each mask's own centre of mass to
                // propose at most ONE adjacent offset, never to approve it.
                int2 delta=t.delta;
                uint extent=max(pixels,previous);
                float2 drift=float2(sumOld)/max(previous,1u)-float2(sumNow)/max(pixels,1u);
                int2 adjust=clamp(int2(round(drift)),-1,1);
                bool exact=pixels==previous && all(sumOld-sumNow==int(pixels)*adjust);
                bool near=extent>=64 && abs(int(pixels)-int(previous))*100<=int(extent)*3 &&
                          all(abs(drift-adjust)<=.20) && (predictedOverlap*100<extent*90 || predictedMatch*100<extent*75);
                if(!clipped && pixels>=8 && any(adjust!=0) && (exact||near)){
                    delta+=adjust;
                    both=match=fixedUi=solid=fade=0;
                    for(int j=lane;j<t.rect.z*t.rect.w;j+=128){
                        int2 p=lo+int2(j%t.rect.z,j/t.rect.z);
                        float4 a=now[p+t.current];
                        if(a.a==0)continue; // visible pixels are inside the one-pixel border
                        comparePixel(p,a,prior[p+delta+t.history],t.history,both,match,fixedUi,solid,fade);
                    }
                }
                InterlockedAdd(overlap,both);InterlockedAdd(matching,match);
                InterlockedAdd(fixedOnly,fixedUi);InterlockedAdd(core,solid);InterlockedAdd(fading,fade);
                GroupMemoryBarrierWithGroupSync();
                bool still=all(delta==0);
                // A short integer-position plateau during slow motion must
                // not move the label back into the HUD for a single frame.
                bool stable=age>=2 && abs(int(pixels)-int(previous))*100<=int(extent)*4 &&
                            matching*100>=extent*75;
                bool uncertain=any(delta!=t.delta) && !exact && (overlap*100<extent*96 || matching*100<extent*85);
                bool reject=clipped || fixedOnly || (still&&!age) || pixels<8 ||
                    pixels*4>t.rect.z*t.rect.w*3 || fading || core<4 || uncertain ||
                    overlap*100<extent*(still?98:stable?86:90) || matching*100<extent*(still?90:55);
                // Both timings vote with identical thresholds, without any
                // bonus for a previously successful track. The negative
                // source is read-only and owns no motion cells or history.
                if(!lane && t.source && any(t.delta!=0)){
                    int index=abs(t.source)-1;
                    InterlockedAdd(stats[2+index],1);
                    if(!reject && !still && overlap*100>=extent*90)InterlockedAdd(stats[index],1);
                }
                if(t.source<0)return;
                // Do not commit an isolated match. On confirmation give the
                // interpolator a complete prior image while retaining opaque
                // text in the UI. Only then may it take over the whole label.
                uint next=reject?0:still?age:min(age+1,3u);
                if(!lane)track[base+group.x]=next;
                if(next<2)return;
                // One writer per render-resolution vector at fractional DLSS scales.
                int2 start=lo*render/display;
                int2 size=(hi-1)*render/display+1-start;
                for(int j=lane;j<size.x*size.y;j+=128){
                    int2 r=start+int2(j%size.x,j/size.x);
                    int2 a=max(lo,(r*display+render-1)/render);
                    int2 b=min(hi,((r+1)*display+render-1)/render);
                    bool covered=false;
                    for(int y=a.y;y<b.y;y++)for(int x=a.x;x<b.x;x++){
                        int2 p=int2(x,y);
                        float4 c=now[p+t.current];
                        if(c.a==0)continue;
                        // Keep the exact composited RGB, including premultiplied
                        // SDR edges and all 10 bits of PQ. No alpha inversion.
                        float4 finalPixel=float4(finalColor[p].rgb,1);
                        clean[p]=finalPixel;
                        ui[p]=next==2?finalPixel:0;
                        covered=true;
                    }
                    // A display pixel samples the vector field at
                    // (p + .5) * render/display - .5. A thin stroke can lose
                    // most of its motion if just the containing cell moves.
                    // Cover the other bilinear taps, never the colour or UI
                    // between strokes. Keep shared border cells read-only.
                    if(!covered && any(render!=display) && all(a>lo) && all(b<hi)){
                        int2 first=max(lo,((2*r-1)*display+render)/(2*render));
                        int2 end=min(hi,((2*r+3)*display+render-1)/(2*render));
                        for(int v=first.y;v<end.y && !covered;v++)
                            for(int u=first.x;u<end.x;u++)
                                if(now[int2(u,v)+t.current].a>0){covered=true;break;}
                    }
                    if(covered)motion[r]=float2(delta)*scale;
                }
            })";
        ComPtr<ID3DBlob> blob;
        ComPtr<ID3D11ComputeShader> shader;
        if(SUCCEEDED(D3DCompile(code,sizeof(code)-1,nullptr,nullptr,nullptr,"main","cs_5_0",0,0,&blob,nullptr)))
            dev->CreateComputeShader(blob->GetBufferPointer(),blob->GetBufferSize(),nullptr,&shader);
        return shader;
    }
    bool init(ID3D11Device* dev,ID3D11Texture2D* source){
        D3D11_TEXTURE2D_DESC d{};source->GetDesc(&d);
        if(!supports(d.Format)||FAILED(dev->CreateDeferredContext(0,&recorder)))return false;
        D3D11_BUFFER_DESC bd{};bd.ByteWidth=sizeof(Params);bd.BindFlags=D3D11_BIND_CONSTANT_BUFFER;
        if(FAILED(dev->CreateBuffer(&bd,nullptr,&constants)))return false;
        bd.ByteWidth=2*limit*sizeof(UINT);bd.BindFlags=D3D11_BIND_UNORDERED_ACCESS;
        D3D11_UNORDERED_ACCESS_VIEW_DESC view{};
        view.Format=DXGI_FORMAT_R32_UINT;view.ViewDimension=D3D11_UAV_DIMENSION_BUFFER;
        ComPtr<ID3D11Buffer> states;
        view.Buffer.NumElements=2*limit;
        if(FAILED(dev->CreateBuffer(&bd,nullptr,&states))||
           FAILED(dev->CreateUnorderedAccessView(states.Get(),&view,&tracking)))return false;
        cur.base=limit;
        bd.ByteWidth=counterCount*sizeof(UINT);view.Buffer.NumElements=counterCount;
        if(FAILED(dev->CreateBuffer(&bd,nullptr,&counters))||
           FAILED(dev->CreateUnorderedAccessView(counters.Get(),&view,&stats)))return false;
        bd.BindFlags=0;bd.Usage=D3D11_USAGE_STAGING;bd.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
        if(FAILED(dev->CreateBuffer(&bd,nullptr,&read)))return false;
        width=d.Width=std::min(d.Width,2048u);
        height=d.Height=std::min(d.Height,1024u);
        d.MiscFlags=0;d.BindFlags=D3D11_BIND_SHADER_RESOURCE;
        for(auto b:{&prev,&cur})
            if(FAILED(dev->CreateTexture2D(&d,nullptr,&b->image))||
               FAILED(dev->CreateShaderResourceView(b->image.Get(),nullptr,&b->view)))return false;
        return true;
    }
    void set(const Box* data,int n){
        if(n<0){if(enabled)*this={};return;}
        enabled=true;
        count=data&&n<=limit?n:0;
        if(count)memcpy(boxes,data,count*sizeof(Box));
    }
    static bool valid(Box b,int W,int H){
        return b.key&&b.w>=8&&b.h>=6&&b.w<=640&&b.h<=160&&b.x>=0&&b.y>=0&&b.x<=W-b.w&&b.y<=H-b.h;
    }
    static bool touches(Box a,Box b,int gap){
        return a.x<b.x+b.w+gap && b.x<a.x+a.w+gap &&
               a.y<b.y+b.h+gap && b.y<a.y+a.h+gap;
    }
    static Box bounds(Box a,Box b){
        int x=std::min(a.x,b.x),y=std::min(a.y,b.y);
        return {x,y,std::max(a.x+a.w,b.x+b.w)-x,std::max(a.y+a.h,b.y+b.h)-y,a.key};
    }
    // Test two paths at the SAME time within the interval. Testing just
    // the endpoints misses labels swapping places between two real frames.
    static bool crosses(Box b,int dx,int dy,Box c,Box prior,int gap){
        int vx=dx-(prior.x-c.x),vy=dy-(prior.y-c.y);
        if(!vx&&!vy)return false;
        float first=0,last=1;
        auto axis=[&](int offset,int size,int other,int v){
            int lo=-size-gap-offset,hi=other+gap-offset;
            if(!v)return lo<0&&hi>0;
            float nearTime=float(lo)/v,farTime=float(hi)/v;
            if(v<0)std::swap(nearTime,farTime);
            first=std::max(first,nearTime);last=std::min(last,farTime);
            return first<last;
        };
        return axis(b.x-c.x,b.w,c.w,vx)&&axis(b.y-c.y,b.h,c.h,vy);
    }
    void match(int* from,int n,int W,int H)const{
        for(int i=0;i<n;i++){
            from[i]=-1;
            auto b=boxes[i];
            if(!valid(b,W,H))continue;
            for(int j=0;j<lastCount;j++){
                auto a=old[j];
                if(a.key==b.key&&valid(a,W,H)&&a.w==b.w&&a.h==b.h){from[i]=j;break;}
            }
        }
    }
    // Keep the entire search margin beyond the predicted shift, in both
    // directions. A sudden acceleration past the crop safely skips a match.
    // Merge overlapping crops when that costs less than two separate copies.
    // Retry with less padding in crowds. A crop that doesn't fit stays HUD.
    bool pack(Pair pair,int W,int H,int cap){
        auto regions=cur.regions;
        int count=0;
        for(int i=0;i<pair.n;i++){
            auto b=pair.now[i];
            if(!valid(b,W,H))continue;
            const bool known=pair.matches[i]>=0;
            auto a=known?pair.prior[pair.matches[i]]:b;
            int border=known&&b.x==a.x&&b.y==a.y&&!prev.groupCount?16:margin;
            int px=std::min(cap,std::abs(b.x-a.x)+border),py=std::min(cap,std::abs(b.y-a.y)+border);
            int x=std::max(0,b.x-px),y=std::max(0,b.y-py);
            b={x,y,std::min(W,b.x+b.w+px)-x,std::min(H,b.y+b.h+py)-y,b.key};
            for(int j=0;j<count;){
                auto a=regions[j].screen;
                if(touches(a,b,1)){
                    auto c=bounds(a,b);
                    if(c.w<=width&&c.h<=height&&c.w*c.h<=a.w*a.h+b.w*b.h){
                        b=c;regions[j]=regions[--count];j=0;continue;
                    }
                }
                ++j;
            }
            regions[count++]={b};
        }
        std::sort(regions,regions+count,[](auto& a,auto& b){return a.screen.h>b.screen.h;});
        cur.size=0;
        int x=0,y=0,row=0;
        for(int i=0;i<count;i++){
            auto b=regions[i].screen;
            if(x+b.w>width){x=0;y+=row;row=0;}
            if(b.w>width||y+b.h>height)continue;
            regions[cur.size++]={b,x,y};
            row=std::max(row,b.h);
            x+=b.w;
        }
        return cur.size==count;
    }
    // A neighbour on the right must not clip the top of a title. Reserve
    // space only along the separating axis, including fractional MV cells.
    static bool avoid(Room& room,Box a,Box b,int gap,bool split=true){
        int l=a.x-b.x-b.w,r=b.x-a.x-a.w,t=a.y-b.y-b.h,d=b.y-a.y-a.h;
        int distance=std::max({l,r,t,d});
        // The shader rejects every non-empty outer row/column before
        // writing vectors. Those two read-only guard pixels already count
        // towards the separation of the writable areas at render scale.
        const int reserve=std::max(0,gap-2);
        if(distance<(split?gap:reserve))return false;
        int& side=distance==l?room.left:distance==r?room.right:distance==t?room.top:room.bottom;
        side=std::min(side,(distance-reserve)/(split?2:1));
        return true;
    }
    static Box grow(Box b,Room room){
        return {b.x-room.left,b.y-room.top,b.w+room.left+room.right,b.h+room.top+room.bottom,b.key};
    }
    // OnPlates includes five pixels beyond each hit target. If only
    // this padding collides, split it before grouping. Keep at least one
    // guard pixel on each side. Use identical insets at both times so the
    // change of available space never becomes part of the motion vector.
    static void separateMargins(Pair pair,int gap,Box* boxes,Box* old){
        memcpy(boxes,pair.now,pair.n*sizeof(Box));
        memcpy(old,pair.prior,pair.last*sizeof(Box));
        for(int i=0;i<pair.n;i++){
            int k=pair.matches[i];
            if(k<0)continue;
            Room trim{0,0,0,0};
            auto split=[&](Box a,Box b){
                if(!touches(a,b,gap))return;
                int l=a.x-b.x-b.w,r=b.x-a.x-a.w,t=a.y-b.y-b.h,d=b.y-a.y-a.h;
                int dist=std::max({l,r,t,d});
                int cut=(gap-dist+1)/2;
                if(cut>4 || std::min(a.w,b.w)<18 || std::min(a.h,b.h)<16)return;
                int& side=dist==l?trim.left:dist==r?trim.right:dist==t?trim.top:trim.bottom;
                side=std::max(side,cut);
            };
            for(int j=0;j<pair.n;j++){
                int p=pair.matches[j];
                if(i==j||p<0)continue;
                split(pair.now[i],pair.now[j]);
                split(pair.prior[k],pair.prior[p]);
            }
            Room inset{-trim.left,-trim.top,-trim.right,-trim.bottom};
            boxes[i]=grow(pair.now[i],inset);
            old[k]=grow(pair.prior[k],inset);
        }
    }
    // Overlapping names with the same translation can share one decision.
    // If any member changed slots, split off, or moved independently, keep
    // the whole group in the HUD. Never let two groups write the same MV.
    int collect(Params& data,Pair pair,int gap,int source,int start=0){
        Box boxes[limit],old[limit];
        separateMargins(pair,gap,boxes,old);
        const auto from=pair.matches;
        const int n=pair.n,lastCount=pair.last;
        const bool probe=source<0;
        auto tiles=data.tiles+start;
        int W=data.W,H=data.H,moved=0;
        UINT64 used=0;
        for(int i=0;i<n;i++){
            if(from[i]<0||(used&(1ull<<i)))continue;
            Box b=boxes[i],a=old[from[i]];
            int dx=a.x-b.x,dy=a.y-b.y;
            int shift=std::max(abs(dx),abs(dy));
            if(shift>128||(!shift&&(probe||!prev.groupCount)))continue;
            UINT64 group=1ull<<i,prior=1ull<<from[i];
            bool safe=true,grew=true;
            while(grew&&safe){
                grew=false;
                for(int j=0;j<n;j++){
                    Box c=boxes[j];
                    if((group&(1ull<<j))||!valid(c,W,H)||!touches(b,c,gap))continue;
                    if((used&(1ull<<j))||from[j]<0||old[from[j]].x-c.x!=dx||old[from[j]].y-c.y!=dy){
                        safe=false;break;
                    }
                    b=bounds(b,c);
                    group|=1ull<<j;prior|=1ull<<from[j];
                    grew=true;
                    if(!valid(b,W,H)){safe=false;break;}
                }
            }
            if(!safe)continue;
            a={b.x+dx,b.y+dy,b.w,b.h,b.key};
            int previous=0;
            for(int j=0;!probe&&j<prev.groupCount;j++)
                if(prev.groups[j].members==prior){previous=j+1;break;}
            if(!shift&&(!previous||prev.groups[previous-1].still>=2))continue;
            // Only borrow unoccupied space, never another label's pixels or
            // its render-resolution motion cell. Split free space both ways.
            auto& t=tiles[moved];
            t={b.x,b.y,b.w,b.h,dx,dy,previous,source};
            // Both prior[p] (stationary HUD) and prior[p+delta] (motion)
            // must come from a region actually copied in the previous frame.
            if(!cur.locate(b,t.cx,t.cy,t.room)||!prev.locate(bounds(a,b),t.px,t.py,t.room))continue;
            for(int j=0;j<lastCount;j++){
                if((prior&(1ull<<j))||!valid(old[j],W,H))continue;
                if(!avoid(t.room,a,old[j],gap)){safe=false;break;}
            }
            for(int j=0;j<n&&safe;j++){
                if((group&(1ull<<j))||!valid(boxes[j],W,H))continue;
                if(!avoid(t.room,b,boxes[j],gap)){safe=false;break;}
                if(from[j]<0)continue;
                if(crosses(b,dx,dy,boxes[j],old[from[j]],gap)){safe=false;break;}
                auto c=boxes[j],p=old[from[j]];
                p.x-=dx;p.y-=dy;
                if(!avoid(t.room,b,bounds(c,p),gap)){
                    // Diagonal near miss: the bounding paths overlap, but
                    // the core boxes never touch at the same point in time.
                    t.room={0,0,0,0};
                }
            }
            for(int j=0;j<moved&&safe;j++){
                auto& other=tiles[j];
                auto extent=grow({other.x,other.y,other.w,other.h,1},other.room);
                safe=avoid(t.room,b,extent,gap,false);
            }
            if(!safe)continue;
            if(!probe)cur.groups[moved]={group,shift?0:prev.groups[previous-1].still+1};
            used|=group;
            ++moved;
        }
        return moved;
    }
    // The three input slots rotate independently of the two atlases.
    // Cache their six possible bindings. Only the constants vary per frame.
    bool record(ID3D11ComputeShader* shader,Surface* input,int slot){
        ID3D11ShaderResourceView* views[]={cur.view.Get(),prev.view.Get(),input[0].finalView.Get()};
        ID3D11UnorderedAccessView* targets[]={input[5].uav.Get(),input[3].uav.Get(),input[2].uav.Get(),stats.Get(),tracking.Get()};
        recorder->CSSetShader(shader,nullptr,0);
        recorder->CSSetConstantBuffers(0,1,constants.GetAddressOf());
        recorder->CSSetShaderResources(0,3,views);
        recorder->CSSetUnorderedAccessViews(0,5,targets,nullptr);
        recorder->Dispatch(2*limit,1,1);
        return SUCCEEDED(recorder->FinishCommandList(FALSE,&cur.dispatch[slot]));
    }
    void apply(ID3D11Device* dev,ID3D11DeviceContext* ctx,Surface* input,int W,int H,int rw,int rh,
               float mx,float my,bool allow,bool cut,ID3D11ComputeShader* shader,int slot){
        moved=0;
        int n=count;count=0; // a missed callback must never replay stale geometry
        if(!enabled||failed||!allow||!n||rw<1||rh<1||rw>W||rh>H||
           !std::isfinite(mx)||!std::isfinite(my)||std::abs(mx)<.001f||std::abs(my)<.001f){
            lastCount=0;return;
        }
        if(!shader||!input[0].finalView||(!constants&&!init(dev,input[3].image.Get()))){*this={};enabled=failed=true;return;}
        if(cut)lastCount=0;
        int from[limit];
        match(from,n,W,H);
        poll(ctx);
        const Pair latest{boxes,old,from,n,lastCount},prior{old,older,oldFrom,lastCount,olderCount};
        const bool delayed=usePrevious && lastCount>0;
        Pair primary=delayed?prior:latest;
        if(!pack(primary,W,H,128)&&!pack(primary,W,H,32))pack(primary,W,H,8);
        if(!cur.size){lastCount=0;return;}
        Params data{W,H,rw,rh,float(rw)/W/mx,float(rh)/H/my};
        int gap=std::max((W+rw-1)/rw,(H+rh-1)/rh);
        if(!samples){UINT zeros[4]{};ctx->ClearUnorderedAccessViewUint(stats.Get(),zeros);}
        bool compare=lastCount && olderCount && (settled<3 || samples%4==0);
        moved=collect(data,primary,gap,compare?(delayed?2:1):0);
        cur.groupCount=moved;
        int extra=compare?collect(data,delayed?latest:prior,gap,delayed?-1:-2,moved):0;
        if((moved||extra)&&!cur.dispatch[slot]&&!record(shader,input,slot)){*this={};enabled=failed=true;return;}
        memcpy(older,old,lastCount*sizeof(Box));olderCount=lastCount;
        memcpy(oldFrom,from,n*sizeof(int));
        memcpy(old,boxes,n*sizeof(Box));lastCount=n;
        for(int i=0;i<cur.size;i++){
            auto& region=cur.regions[i];
            auto b=region.screen;
            D3D11_BOX rect{UINT(b.x),UINT(b.y),0,UINT(b.x+b.w),UINT(b.y+b.h),1};
            ctx->CopySubresourceRegion(cur.image.Get(),0,region.x,region.y,0,input[3].image.Get(),0,&rect);
        }
        if(moved||extra){
            data.groups=moved+extra;
            data.base=cur.base;
            ctx->UpdateSubresource(constants.Get(),0,nullptr,&data,0,0);
            ctx->ExecuteCommandList(cur.dispatch[slot].Get(),TRUE);
        }
        if(++samples>=32&&!pending){
            ctx->CopyResource(read.Get(),counters.Get());
            pending=true;samples=0;
        }
        std::swap(prev,cur);
    }
};
