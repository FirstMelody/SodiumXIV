# 国服 FF14 输入采集与低延迟等待

2026-12-14，SodiumXIV v0.12.15（1edbe67）。本次检查了运行中的客户端所加载的组件版本，再离线分析磁盘上的程序。没有记录按键内容、修改客户端或测量输入到显示的延迟。

## 结论

常规游戏帧中，SodiumXIV 的等待位于 Windows 消息分发之后、原生 Tick 内的输入设备更新之前。按消息接收的输入和稍后从设备读取的输入有不同的采样时点。当前实现不能保证等待期间的所有新输入都进入本帧。

| 顺序 | 本机程序中的证据 |
| --- | --- |
| 1 | 游戏主循环用 PeekMessageW 取消息，并在有待分发的消息时调用 DispatchMessageW。退出和非正常帧另有分支。 |
| 2 | 主循环取 Framework 实例并调用 Tick。Dalamud.Game.Framework 构造函数把 HandleFrameworkUpdate 绑定在这一入口。 |
| 3 | HandleFrameworkUpdate 先执行 RunFrameworkTick，后调用原 Tick。前者依次执行 BeforeUpdate、框架调度任务、Update 订阅者。 |
| 4 | SodiumXIV 在 Dev/Plugin.cs 的 UpdateTrial 进入 Dev/Quality.cs 的 UpdateQuality。先执行原帧限制，再由 FramePacing.cs 的 FrameStart 调用所选低延迟方案。 |
| 5 | 原生 Tick 在 TaskManager 中逐组执行任务。框架初始化时在第 7 号任务组注册的输入处理函数向设备管理器传入手柄、光标和键盘状态。普通路径调用设备 Update，再通过 GetData 取回数据。另有跳过更新、直接读取已有状态的分支。 |

## 输入路径

- 键盘。KeyboardDevice.ProcessKeyboardInputMessage 在消息处理期间维护状态，并可调用 GetKeyboardState。该 API 的线程键盘状态随消息出队而更新。等待期间新到的消息可能留到下次消息循环。参考 [Microsoft GetKeyboardState](https://learn.microsoft.com/en-us/windows/desktop/api/winuser/nf-winuser-getkeyboardstate)。
- 鼠标。MouseDevice.ProcessMouseInputMessage 处理消息。MouseDevice.Update 另有 GetCursorPos 和 DirectInput 设备 GetDeviceData 的条件分支。后者由本机 Windows SDK 10.0.26100.0 的 dinput.h 接口布局核对。符合条件的移动数据可能在等待后被采到。不能据此推断每个按键、每种鼠标模式或每个场景。
- 在相同的 Tick 入口内从 Update 提前至 BeforeUpdate 仍晚于消息分发。若要覆盖消息路径，应先验证每个真实游戏帧的消息循环边界。不要对每条消息执行等待，空消息帧、窗口拖动和嵌套消息循环都可能造成误判。

## 验证范围

尚未证实输入延迟净收益。建议在同一前台场景、相同补帧、帧率限制和显示设置下，分别对键盘动作与鼠标转向做配对测试。比较外部输入到像素变化的中位数和 P95，同时记录原始帧间隔与实际等待耗时。提交时间不能代替屏幕显示时间。

| 本机组件 | SHA-256 |
| --- | --- |
| ffxiv_dx11.exe 国服 2026.11.25.0000.0000 | 15A24E8E26491B0CD0CB210897B8CC3540B786CF9D982E4102F6681FEFDB3FB4 |
| Dalamud.dll 15.0.4.2 | 59CE7005C68C3A58EE7FC6A0217D8C9E7B90709913BE58FC5F629A6B708FC6C7 |
| FFXIVClientStructs.dll 2c6e084 | E438AD21C4C9D12DA5B3DEEF1A982EAFDEFF2E6BCA302064C2F0FB79A3551A0B |

## 0.13.0 开发版复核

上文时序对应 0.12.15。0.13.0 在主循环入口和 Tick 调用位置校验成功后，先观察连续 8 帧。只有同一框架线程且上一轮框架更新已授权时才在消息分发前执行一次等待。遇到缺失或重复的回调会重新校验。等待期间无按键采集。由驱动先等待，限帧器复用原有截止时间。XeLL 的模拟开始标记仍在驱动等待结束时发出，统计可能包含剩余的限帧等待。

本机国服客户端热重载后记录了「帧首等待 · 消息分发前，连续 8 帧配对校验通过」和 Reflex 开启。此结果仅确认执行位置。主循环校验不通过的客户端仍在框架更新时等待。

FSR FG 独立测试程序按旧、新、新、旧顺序运行 focus-fsr，每轮三组，每组 260 帧。0.12.15 接收 1558/1560，0.13.0 接收 1560/1560。各组入队至 GPU 完成的 P95 分别为 7.00–10.24 ms 和 5.95–16.95 ms。存在波动，无法判定延迟净收益。XeFG 的 focus-intel 三组接收 779/780，XeLL 标记状态均为 0。Anti-Lag 2 仅用模拟驱动端验证帧分类。前台同场景原始帧率、外部输入到显示延迟和其他显卡仍待实测。
