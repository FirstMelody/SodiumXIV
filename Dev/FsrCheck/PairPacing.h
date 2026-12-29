#pragma once
#include <algorithm>
#include <cmath>

enum class Cadence : unsigned { LowLatency, Balanced, Smooth };

// Original-window FSR shows real N-1, then the interpolated N-1/2.
// Target the middle of the real-to-real period. Bound the latency cost
// at low input rates and never carry a missed deadline into the next pair.
struct PairPacing {
    float period{};
    float target(Cadence mode,float interval,bool paired){
        if(!paired||!std::isfinite(interval)||interval<2||interval>50){
            period=0;
            return 0;
        }
        // Don't stretch the next pair to match a single hitch. Respond
        // immediately when input speeds up to avoid delaying a new frame.
        if(!period||interval<period)period=interval;
        else period+=std::min(interval-period,period*.25f)*.25f;
        const float limit=mode==Cadence::LowLatency?6.f:mode==Cadence::Smooth?10.f:8.f;
        return std::min(period*.5f,limit);
    }
    static float remaining(float targetMs,float elapsedMs){
        return std::max(0.f,targetMs-elapsedMs);
    }
};
