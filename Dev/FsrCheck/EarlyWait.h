#pragma once
#include <algorithm>
#include <chrono>

// Reflex can only sleep at frame start once the worker has presented the
// previous frame. Decide how long the producer may wait for that. While
// Reflex is not holding frames back there is nothing to gain, so a CPU-bound
// game never pays for it. A worker still far from done is not waited for.
struct EarlyWait {
    static constexpr unsigned usefulSleepUs=300, limitUs=2000, marginUs=300;
    static unsigned budgetUs(unsigned sleepUs,unsigned leadUs,long long spentUs){
        if(sleepUs<usefulSleepUs||!leadUs||spentUs<0)return 0;
        const long long left=std::max(0ll,static_cast<long long>(leadUs)-spentUs)+marginUs;
        return left>limitUs?0u:static_cast<unsigned>(left);
    }
    static unsigned average(unsigned before,long long sampleUs){
        const auto value=static_cast<unsigned>(std::clamp(sampleUs,0ll,1000000ll));
        return before?(before*7+value+4)/8:value;
    }
};
