#pragma once
#include <initializer_list>
#include <sl_result.h>

namespace sodium {
// Normal retirement stays below the managed host's 15 s limit.
// Poll the same signal through a transient GPU stall. Never resubmit it or
// replay a completed SDK operation. Device removal is not a completed fence.
template<class Completed,class Healthy,class Now,class Delay>
bool waitForRetirement(Completed completed,Healthy healthy,Now now,Delay delay,unsigned long long deadline){
    const auto start=now();
    while(!completed()){
        const auto t=now();
        if(t>=deadline||!healthy())return false;
        delay(t-start<2000?1u:25u);
    }
    return healthy();
}

// Only run on the retiring worker. A budget warning is not proof that Off
// took effect. Retry that operation, never replay a Present or a frame token.
template<class Operation,class Healthy,class Now,class Delay>
sl::Result retireUntil(Operation operation,Healthy healthy,Now now,Delay delay,unsigned long long deadline){
    auto result=operation();
    for(unsigned ms:{50u,150u,350u,750u,1000u,1500u,2500u}){
        if(result!=sl::Result::eWarnOutOfVRAM || now()+ms>=deadline || !healthy())break;
        delay(ms);
        if(!healthy()||now()>=deadline)break;
        result=operation();
    }
    return result;
}

// Keep the original worker, proxy and host lease while the local budget is
// exhausted. Only repeat the unconfirmed SDK step. Never restart a GPU drain
// or infer successful release from a change in the memory budget.
template<class Operation,class Tight,class Healthy,class Now,class Delay>
sl::Result recoverBudget(Operation operation,Tight tight,Healthy healthy,Now now,Delay delay,
                         unsigned long long deadline){
    using R=sl::Result;
    unsigned attempts=0;
    auto nextProbe=now()+15000;
    while(now()+1000<deadline && healthy()){
        delay(1000);
        if(now()>=deadline||!healthy())break;
        // A warning can clear without a large drop in DXGI usage. Probe
        // occasionally even under pressure, but never loop on a sticky error.
        bool pressure=tight();
        if(pressure&&now()<nextProbe)continue;
        auto result=operation();
        if(result!=R::eWarnOutOfVRAM)return result;
        if(!pressure&&++attempts>=4)break;
        nextProbe=now()+15000;
    }
    return R::eWarnOutOfVRAM;
}
}
