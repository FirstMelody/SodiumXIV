#pragma once
#include <initializer_list>
#include <sl_result.h>

namespace sodium {
// Only run on the retiring worker. A budget warning is not proof that Off
// took effect. Retry that operation, never replay a Present or a frame token.
template<class Operation,class Delay>
sl::Result retireWithBudgetRetry(Operation operation,Delay delay){
    auto result=operation();
    for(unsigned ms:{50u,150u,350u,750u,1000u}){
        if(result!=sl::Result::eWarnOutOfVRAM)break;
        delay(ms);
        result=operation();
    }
    return result;
}
}
