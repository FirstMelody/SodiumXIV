// External ReShade only. Scope temporary changes to one effect pass so preset
// saves, edits in the overlay and other windows still see the original state.
using Technique = reshade::api::effect_technique;
using Command = reshade::api::command_list;
using View = reshade::api::resource_view;
using Microsoft::WRL::ComPtr;

static bool lightEffect(const char *file) {
    if (_strnicmp(file,"Lightwarden_",12)) return false;
    for (auto &s:settings) if (!_stricmp(file,s.file)) return true;
    return false;
}

// Hints only. Never switch an effect off based on its display name.
static DWORD category(char *text) {
    for(char *p=text; *p; ++p) if(*p>='A' && *p<='Z') *p+='a'-'A';
    auto has=[&](const char *word){return strstr(text,word)!=nullptr;};
    DWORD bits=0;
    if(has("bloom")||has("halation")||has("diffusion"))bits|=1;
    if(has("grade")||has("lut")||has("tonemap")||has("colour")||has("color"))bits|=2;
    if(has("sharpen")||has("finish")||has("cas.fx")||has("luma_sharp"))bits|=4;
    if(has("dof")||has("depthoffield"))bits|=8;
    if(has("motionblur")||has("motion_blur"))bits|=16;
    if(has("flare"))bits|=32;
    return bits;
}

// One outstanding sample at most. Render-technique is a post-draw event.
// Read only completed DX11 timestamps, never flush or stall the game.
struct EffectTimer {
    ComPtr<ID3D11Query> disjoint, stamps[65];
    bool light[64]{};
    unsigned count=0;
    bool recording=false, pending=false, overflow=false;
    ULONGLONG next=0;
    LONG sampleMode=0;

    static bool query(ID3D11DeviceContext *ctx,ComPtr<ID3D11Query>& q,D3D11_QUERY type){
        if(q)return true;
        ComPtr<ID3D11Device> device;
        ctx->GetDevice(&device);
        D3D11_QUERY_DESC desc={type,0};
        return SUCCEEDED(device->CreateQuery(&desc,&q));
    }
    void start(ID3D11DeviceContext *ctx,Channel &c,LONG mode,ULONGLONG now){
        if(pending){
            D3D11_QUERY_DATA_TIMESTAMP_DISJOINT data{};
            auto hr=ctx->GetData(disjoint.Get(),&data,sizeof(data),D3D11_ASYNC_GETDATA_DONOTFLUSH);
            if(hr==S_FALSE)return;
            pending=false;
            if(hr==S_OK && !data.Disjoint && data.Frequency && sampleMode==mode){
                UINT64 last=0,t=0,totals[2]={};
                for(unsigned i=0;i<=count;++i){
                    hr=ctx->GetData(stamps[i].Get(),&t,sizeof(t),D3D11_ASYNC_GETDATA_DONOTFLUSH);
                    if(hr!=S_OK || t<last){pending=hr==S_FALSE;return;}
                    if(i)totals[light[i-1]]+=t-last;
                    last=t;
                }
                c.lwMs=float(1000.0*totals[1]/data.Frequency);
                c.userMs=float(1000.0*totals[0]/data.Frequency);
                MemoryBarrier();
                c.measured=now;
            }
        }
        if(now<next)return;
        next=now+250;
        if(!query(ctx,disjoint,D3D11_QUERY_TIMESTAMP_DISJOINT)||
           !query(ctx,stamps[0],D3D11_QUERY_TIMESTAMP))return;
        count=0; overflow=false; sampleMode=mode;
        ctx->Begin(disjoint.Get());
        ctx->End(stamps[0].Get());
        recording=true;
    }
    void mark(ID3D11DeviceContext *ctx,Runtime *rt,Technique tech){
        if(!recording||overflow)return;
        if(count==std::size(light)||!query(ctx,stamps[count+1],D3D11_QUERY_TIMESTAMP)){
            overflow=true;return;
        }
        ctx->End(stamps[count+1].Get());
        char file[260]{};
        rt->get_technique_effect_name(tech,file);
        light[count++]=lightEffect(file);
    }
    void finish(ID3D11DeviceContext *ctx){
        if(!recording)return;
        ctx->End(disjoint.Get());
        recording=false;
        pending=!overflow && count!=0;
    }
};

struct EffectGroups {
    Runtime *runtime=nullptr;
    Command *pass=nullptr;
    std::vector<Technique> hidden;
    EffectTimer timer;
    ULONGLONG scan=0;
    LONG mode=0;
    void reset(Runtime *rt){
        if(runtime!=rt)return;
        *this=EffectGroups{};
        if(channel){channel->measured=0;channel->overlap=0;}
    }
} static groups;

static void beginGroup(Runtime *rt,Command *cmd,View,View){
    std::lock_guard lock(guard);
    if(!channel || groups.pass || (groups.runtime && groups.runtime!=rt))return;
    auto &c=*channel;
    const LONG flags=InterlockedCompareExchange(&c.mix,0,0);
    const LONG mode=flags&3;
    const auto now=GetTickCount64();
    if(!mode || now-c.heartbeat>2000){groups.reset(rt);return;}
    if(rt->get_device()->get_api()!=reshade::api::device_api::d3d11 ||
       c.window!=reinterpret_cast<UINT64>(rt->get_hwnd()))return;
    if(groups.mode!=mode){groups.reset(rt);groups.mode=mode;}
    groups.runtime=rt;
    const bool visible=(flags&8)!=0;
    const bool scan=visible && now>=groups.scan;
    if(mode==3 && !visible)return;
    groups.pass=cmd;
    if(mode!=3 || scan){
        DWORD bits[2]={};
        bool hasLight=false;
        rt->enumerate_techniques(nullptr,[&](Runtime *r,Technique t){
            if(!r->get_technique_state(t))return;
            char file[260]{};
            r->get_technique_effect_name(t,file);
            const bool lw=lightEffect(file);
            if(!(mode & (lw?1:2)))groups.hidden.push_back(t);
            else if(scan){
                hasLight|=lw;
                char name[256]{};
                r->get_technique_name(t,name);
                bits[lw]|=category(file)|category(name);
            }
        });
        if(scan){
            c.overlap=(mode&1)&&!hasLight ? 0x100 : bits[0]&bits[1];
            groups.scan=now+1000;
        }
        for(auto t:groups.hidden)rt->set_technique_state(t,false);
    }
    if(visible){
        auto ctx=reinterpret_cast<ID3D11DeviceContext*>(cmd->get_native());
        if(ctx && ctx->GetType()==D3D11_DEVICE_CONTEXT_IMMEDIATE)groups.timer.start(ctx,c,mode,now);
    }
}
static void endTechnique(Runtime *rt,Technique tech,Command *cmd,View,View){
    std::lock_guard lock(guard);
    if(groups.pass==cmd && groups.runtime==rt && groups.timer.recording)
        groups.timer.mark(reinterpret_cast<ID3D11DeviceContext*>(cmd->get_native()),rt,tech);
}
static void endGroup(Runtime *rt,Command *cmd,View,View){
    std::lock_guard lock(guard);
    if(groups.pass!=cmd || groups.runtime!=rt)return;
    if(groups.timer.recording)groups.timer.finish(reinterpret_cast<ID3D11DeviceContext*>(cmd->get_native()));
    for(auto t:groups.hidden)rt->set_technique_state(t,true);
    groups.hidden.clear();
    groups.pass=nullptr;
}
