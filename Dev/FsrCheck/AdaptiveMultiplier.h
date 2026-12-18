#pragma once
#include <algorithm>

// Worker-owned. Measure producer cadence across rejected inputs, independently
// of temporal resets (each gap invalidates motion, not the pressure sample).
struct AdaptiveMultiplier {
    unsigned policy{}, level=2, samples{}, missed{};
    float elapsed{}, hold{}, mean{}, retry{};
    void resume(){
        if(!(policy>>8))return;
        level=2;
        elapsed=mean=0;
        samples=missed=0;
        hold=std::max(hold,2000.f);
    }
    unsigned choose(unsigned request,unsigned maximum,float dt,unsigned busy){
        if(policy!=request || dt>500){
            *this={};
            policy=request;
        }
        const unsigned cap=std::min(request&255u,maximum);
        const unsigned target=request>>8;
        if(!target)return level=cap;
        level=std::min(level,cap);
        if(!(dt>0 && dt<=250))return level;
        elapsed+=dt;
        missed+=busy;
        ++samples;
        hold=std::max(0.f,hold-dt);
        // Let expensive multipliers yield first. A single slow capture never
        // shortens the normal 500 ms window, and promotions still use it.
        const bool burst=level>2 && elapsed>=200 && samples>=4 &&
                         missed>=3 && missed*5>=samples+missed;
        if(elapsed<500&&!burst)return level;
        const float fps=1000.f*(samples+missed)/elapsed;
        const bool congested=missed>=2 && missed*10>=samples+missed;
        mean=mean ? .4f*mean+.6f*fps : fps;
        samples=missed=0;
        elapsed=0;
        if(congested || fps<38){
            if(level>2)level=fps<38?2:level-1;
            if(congested){
                if(hold<=1000.f)retry=std::min(30000.f,std::max(5000.f,retry*2));
                hold=std::max(hold,retry);
            }else hold=std::max(hold,1200.f);
        }else if(level>2 && mean*(level-1)>=target*.84f && fps*(level-1)>=target*.95f){
            --level;
            hold=std::max(hold,1200.f);
        }else if(!hold && level<cap && target>=40*(level+1) && std::min(fps,mean)>=43 && std::max(fps,mean)*level<target*.90f){
            ++level;
            hold=1000;
        }
        return level;
    }
};
