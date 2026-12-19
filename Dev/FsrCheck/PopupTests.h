#pragma once

// Use real, off-screen, non-activating Win32 windows. Only the focus samples
// and worker counters are scripted. Never take focus from the desktop.
static int testPopupFocus(bool plain){
    struct Window {
        HWND value=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW,L"STATIC",L"",WS_POPUP,
            -30000,-30000,160,90,nullptr,nullptr,GetModuleHandleW(nullptr),nullptr);
        ~Window(){if(value)DestroyWindow(value);}
        bool show(){return value&&SetWindowPos(value,nullptr,0,0,0,0,
            SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_NOZORDER|SWP_SHOWWINDOW);}
    } game;
    if(!game.show())return 211;
    auto ref=std::make_shared<UnifiedSession>();
    auto& s=*ref;
    s.owner=game.value;
    s.bounds={-30000,-30000,-29840,-29910};
    s.popup=makeComboWindow(s.owner,s.bounds);
    Window other;
    if(!s.popup||!other.show()||GetWindow(s.popup,GW_OWNER)!=s.owner)return 212;
    auto above=[](HWND upper,HWND lower){
        for(unsigned n=0;n<512&&lower;++n){
            lower=GetWindow(lower,GW_HWNDPREV);
            if(lower==upper)return true;
        }
        return false;
    };
    // Establish a competitor explicitly. The test host can initially place
    // WS_EX_NOACTIVATE windows below the last active window group.
    if(!SetWindowPos(s.popup,other.value,0,0,0,0,SWP_NOACTIVATE|SWP_NOMOVE|SWP_NOSIZE))return 210;
    if(!above(other.value,s.popup)||!above(s.popup,s.owner)){
        printf("unexpected test order: other above popup %d, popup above game %d\n",
            above(other.value,s.popup),above(s.popup,s.owner));
        return 213;
    }
    auto& e=*s.e;
    e.plainOutput=plain;
    UINT info[4]{};
    const auto epoch=GetTickCount64();
    auto frames=[&](){
        e.realCount=UINT(e.frame+=2);
        e.displayCount+=plain?2:4;
    };
    auto hidden=[&](){return !s.shown&&!IsWindowVisible(s.popup);};
    auto visible=[&](){return s.shown&&IsWindowVisible(s.popup)&&GetForegroundWindow()!=s.popup&&
        above(other.value,s.popup)&&above(s.popup,s.owner);};
    auto poll=[&](ULONGLONG t,int loseAt=0){
        int reads=0;
        return pollUnifiedWindow(s,info,epoch+t,[&](RECT& r){
            r=s.bounds;
            return ++reads!=loseAt;
        });
    };
    frames();
    if(poll(0)!=0||poll(499)!=0||!hidden()||poll(500)!=1||!visible())return 214;
    // The real foreground window is never our dummy game.
    if(unifiedPoll(&ref,info)!=2||!hidden()||!s.paused)return 215;
    for(auto duration:{247u,406u}){
        const ULONGLONG t=duration*10;
        if(poll(t)!=2||poll(t+41)!=2)return 216;
        frames(); // old queued frames retiring during a brief focus grant
        if(poll(t+duration-1)!=2||!hidden()||poll(t+duration,1)!=2)return 217;
    }
    auto resume=[&](ULONGLONG t,int loseAt){
        if(poll(t)!=2||poll(t+499)!=2||!s.paused||!hidden())return false;
        if(poll(t+500)!=0||s.paused||!hidden())return false;
        if(!SetWindowPos(s.popup,nullptr,0,0,0,0,
            SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|SWP_NOZORDER|SWP_SHOWWINDOW))return false;
        e.displayCount+=2;
        if(poll(t+510)!=0||!hidden())return false; // no fresh original yet
        frames();
        auto rc=poll(t+520,loseAt);
        return loseAt?rc==2&&hidden()&&s.paused:rc==1&&visible();
    };
    // Lose focus immediately before SetWindowPos, then during the show.
    if(!resume(6000,2)||!resume(7000,3)||!resume(8000,0))return 218;
    if(poll(8521,1)!=2||!hidden()||!s.paused)return 219;
    // A restore may show an owned popup while the owner is still inactive.
    ShowWindow(s.popup,SW_SHOWNOACTIVATE);
    if(poll(8600,1)!=2||!hidden()||!resume(9000,0))return 220;
    // An intentional queue drain is not another Alt+Tab.
    if(!unifiedRecover(&ref)||!hidden())return 221;
    s.drainStarted=epoch+9520;
    if(poll(9620)!=4||poll(9740)!=0||s.paused)return 222;
    frames();
    if(poll(9760)!=1||!visible())return 223;
    printf("PASS: %s popup, 247/406ms blips, z-order, pre/post-show focus loss, fresh resume and drain\n",
        plain?"Flip":"FG");
    return 0;
}
