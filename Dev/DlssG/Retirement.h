#pragma once
#include <initializer_list>
#include <sl_result.h>

namespace sodium {
// One deadline for the whole worker, below the managed host's 15 s limit.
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
}
