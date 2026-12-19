#pragma once
#include <algorithm>

// Worker-owned. Measure producer cadence across rejected inputs, independently
// of temporal resets (each gap invalidates motion, not the pressure sample).
struct AdaptiveMultiplier {
    unsigned policy{}, level=2, samples{}, missed{};
    float elapsed{}, hold{}, mean{}, retry{}, stallWindow{};
    unsigned delivered{}, weak{};
    float baseline{}, probeTime{}, probeFrames{};
    void finishProbe(){
        baseline=probeTime=probeFrames=0;
        weak=0;
    }
    void backoff(){
        if(hold<=1000.f)retry=std::min(30000.f,std::max(5000.f,retry*2));
        hold=std::max(hold,retry);
    }
    void resume(){
        if(!(policy>>8))return;
        level=2;
        elapsed=mean=stallWindow=0;
        samples=missed=delivered=0;
        finishProbe();
        hold=std::max(hold,2000.f);
    }
    // shown is the previous input's actual presentation count. Its elapsed
    // time ends at this input, before any change of multiplier takes effect.
    unsigned choose(unsigned request,unsigned maximum,float dt,unsigned busy,int gpu,unsigned shown){
        if(policy!=request || dt>500){
            *this={};
            policy=request;
        }
        const unsigned cap=std::min(request&255u,maximum);
        const unsigned target=request>>8;
        if(!target)return level=cap;
        if(level>cap){level=cap;finishProbe();}
        if(!(dt>0))return level;
        // Tolerate an isolated hitch. Two long frames inside a second
        // invalidate the current capacity estimate, even at a low GPU load.
        stallWindow=std::max(0.f,stallWindow-dt);
        if(dt>250){
            if(stallWindow>0)resume();
            else hold=std::max(hold,1000.f);
            stallWindow=1000.f;
            return level;
        }
        elapsed+=dt;
        missed+=busy;
        delivered+=shown;
        ++samples;
        hold=std::max(0.f,hold-dt);
        // Let expensive multipliers yield first. A single slow capture never
        // shortens the normal 500 ms window, and promotions still use it.
        const bool burst=level>2 && elapsed>=200 && samples>=4 &&
                         missed>=3 && missed*5>=samples+missed;
        if(elapsed<500&&!burst)return level;
        const float fps=1000.f*(samples+missed)/elapsed;
        const float output=1000.f*delivered/elapsed;
        const bool congested=missed>=2 && missed*10>=samples+missed;
        const bool clean=!missed && delivered>=samples*level*.85f;
        if(baseline>0){
            probeFrames+=delivered;
            probeTime+=elapsed;
        }
        weak=delivered<=(level-1)*samples?weak+1:0;
        mean=mean ? .4f*mean+.6f*fps : fps;
        samples=missed=delivered=0;
        elapsed=0;
        // Only relax the low-input floor with fresh headroom. Retain a
        // wider band once promoted so a small load change cannot flap it.
        const bool room=gpu>=0 && gpu<=80;
        const bool low=fps<23 || (fps<38 && (gpu<0 || gpu>=94));
        if(congested || low){
            if(level>2)level=low||fps<38?2:level-1;
            finishProbe();
            if(congested)backoff();
            else hold=std::max(hold,1200.f);
        }else if(level>2 && (weak>=2 || (probeTime>=1000 && probeFrames*1000<baseline*probeTime*1.05f))){
            // Two windows without useful extra presents: undo just this
            // step and postpone retries, even on an otherwise idle GPU.
            --level;
            finishProbe();
            backoff();
        }else if(level>2 && mean*(level-1)>=target*.84f && fps*(level-1)>=target*.95f){
            --level;
            finishProbe();
            hold=std::max(hold,1200.f);
        }else{
            if(probeTime>=1000)finishProbe();
            if(!hold && !baseline && level<cap && clean && gpu!=-2 && gpu<94 &&
               target>=(room?27:40)*(level+1) && std::min(fps,mean)>=(room?27:43) &&
               std::max(fps,mean)*level<target*.90f && output<target*.90f){
                baseline=output;
                ++level;
                hold=1000;
            }
        }
        return level;
    }
};
