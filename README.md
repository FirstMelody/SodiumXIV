# SodiumXIV

适用于最终幻想 XIV 的 Dalamud 图形插件。支持 DLSS 和 XeSS 超分、FSR FG 和 XeFG 补帧、窗口化 Flip、Reflex、XeLL、性能浮窗与运行库管理。

## 安装

在 Dalamud 设置的自定义插件仓库中添加以下[共享仓库](https://github.com/FirstMelody/DalamudPlugins)地址。已订阅 LithiumXIV 旧源的用户可继续使用原地址，迁移时替换旧条目即可。

    https://raw.githubusercontent.com/FirstMelody/DalamudPlugins/main/pluginmaster.json

首次加载会提示按需下载运行库。AMD 组件供 Flip 和 FSR FG 使用，Intel 组件包含 XeSS、XeFG 和 XeLL。下载使用固定的官方版本，校验 SHA-256 和厂商签名后安装。可以跳过，稍后在「运行库与状态」页安装。旧版已经安装的组件会保留。RTX 显卡上，若游戏 DLSS 低于 310.9.16，安装提示会默认勾选 DLSS。点击「下载并安装」后会先备份并覆盖游戏目录的 nvngx_dlss.dll。请完全退出并重启游戏，仅重载插件无效。同版本或更新版本会跳过。

停用 FramePerfectCN、Frame Perfect 和 XivDlssFix 后安装 SodiumXIV。使用 `/sodium` 打开设置，也支持旧命令 `/fpcn`。旧开发版配置和 DLSS 备份保存在原目录，请在旧版中完成需要的恢复操作。

## 使用

- 超分页调整渲染比例、锐化与低延迟。修改后点击应用。
- 首次使用时，普通窗口或无边框全屏处于前台且交换链兼容就会自动开启 Flip。独立 Flip 通过 DX12 输出原始帧，需要单独安装 AMD 运行库，默认不生成额外帧。手动关闭并应用后记住选择。自动启动失败或启动验证期间异常退出后暂停自动开启，手动启用并稳定输出 3 秒后恢复。Windows 根据硬件和窗口遮挡情况选择 Independent Flip 或 Composed Flip，两者均可补帧。
- 独占全屏会暂停插件 Flip 和 XeFG，已选 FSR FG 时尝试独立补帧，回到窗口模式后恢复。启用 ReShade 和 ShaderToggler 时保留 Flip 与补帧。输出端优先使用 DX12 设备工厂，不改动游戏的 ReShade 配置。不同分支的兼容性仍需实测。
- GPose、过场动画和隐藏游戏界面时，插件隐藏自己的界面并保留送帧回调。游戏暂时停止送帧时会露出原生画面，收到新帧后恢复输出。
- 在「补帧与 Flip」页分别切换 Flip 和补帧，再点底部「应用」。运行中可直接调整。关闭两个开关并应用即可恢复游戏原生输出，也可输入 `/sodium off`。XeFG 需要同时开启 Flip，单独补帧使用 FSR FG。
- 点「应用」后，重启会恢复 Flip、补帧、引擎、帧调度、UI 分离和限帧设置。超分页单独应用，浮窗开关即时保存。持续模式命令会保存选择，限时试用不覆盖设置。
- 切换设置页或关闭面板会保留未应用的修改。切到其他应用时暂停补帧并隐藏输出窗口，回到游戏后自动恢复。标题和选角界面仅显示原始帧，角色进入游戏后按所选模式补帧。默认不会因提交量低而关闭补帧。可在「补帧与 Flip」页自行打开连续两秒提交量低于输入量时停用补帧的选项，此时保留 Flip。拖动时跟随游戏客户区，调整尺寸时暂时恢复原生画面并自动尝试重建输出。输出窗口失效或前台输出超时会恢复游戏原生输出。
- 要限时试用联合输出，可输入 `/sodium combo`，或用 `/sodium xefg` 试用 XeFG。试用时长为 15 秒。
- 补帧仍属实验功能，可能出现卡顿、画面异常或不兼容。
- 仓库每 6 小时检查一次厂商发布。插件首次打开运行库页时读取共享版本清单，缓存 6 小时，无需玩家的 GitHub API 额度。网络失败时会标注「离线清单」，兼容版可独立下载。安装或恢复 DLSS 会改写游戏目录的 nvngx_dlss.dll，需重启游戏。卸载插件不会自动恢复该文件。其他运行库存放在插件配置目录。
- 已在国服开发环境测试部分功能。其他客户端版本、显卡和显示模式的兼容性尚待验证。

## CleanWindow 兼容性

仅对已确认冲突的 CleanWindow 1.0.0.2 构建启用运行时过滤。SodiumXIV 只允许游戏主交换链进入该构建的抓帧方法，保留其他交换链的正常呈现。不会改写 CleanWindow 文件。其他版本或重新编译的同版本默认沿用自身逻辑，未逐一验证兼容性。可在「运行库与状态」查看实际路径。

无法确认插件实例或安装过滤失败时会暂停补帧。测试中移除过滤后抓帧方法恢复正常，但旧加载上下文可能保留到游戏进程结束。避免频繁热重载。

## 自动超分与帧率控制

- **自动超分**按游戏交换链对应的 DXGI 显卡和游戏输入通道选择。NVIDIA 设备名称包含 RTX 时优先用游戏 DLSS 通道。若仍在游戏 FSR 通道，或显卡未识别为 RTX，则尝试 XeSS。也可手动强制 XeSS。是否接管成功请看运行状态。
- **帧调度**默认均衡，也可选低延迟或流畅优先。状态页的 GPU 完成时间从入队开始计算，不含屏幕显示时间。
- **首次自动启动补帧**只在非 RTX、自动超分、已选 Flip 和 FSR FG、XeSS 已接管且游戏在前台时尝试。每次插件加载最多尝试一次。手动停止或切换输出方式后，本次加载期间不会自行重启。手动应用过的补帧引擎优先于首次自动选择。
- **自适应目标**使用补帧的实测提交倍率估算原始帧上限。例如目标 144 FPS、实测 ×2 时，原始帧上限为 72 FPS。另设手动上限时取较低值。限帧仅对前台游戏生效。提交帧数和实际显示帧数可能不同。
- 低延迟按输出路径选择。XeFG 使用 XeLL，XeSS 超分不会单独启动 XeLL。RTX 使用 FSR FG 时保留 Reflex 设置。AMD 显卡使用 FSR FG + Flip 时默认尝试 Anti-Lag 2（实验），可在「超分」页关闭。已有设置优先，恢复默认时重新启用。单独 FSR FG 暂不支持此选项。避免与驱动 Anti-Lag 叠加。
- XeLL 和 Anti-Lag 2 在 Dalamud 帧更新时调用。无法保证早于游戏采集输入。XeLL 的模拟结束标记取自深度与运动矢量采集阶段，属于近似时间。状态页的耗时不代表输入到显示的延迟。AMD 实现使用 [Anti-Lag 2 SDK](https://github.com/GPUOpen-LibrariesAndSDKs/AntiLag2-SDK/tree/390aa4a8c8655d0ae6e90079db2c85e103a96da3) 的 DX12 接口。
- SodiumXIV 不读取 NVIDIA 驱动档案来判断 G-SYNC，也不会按显示器刷新率自动设限。PresentMon 用于手动诊断，Reflex 用于低延迟控制。当前限帧器没有与垂直消隐同步，固定刷新率下也可能掉帧。上游的零掉帧记录只代表那次测试。

## 构建

在 Windows x64 使用 .NET 10、Dalamud API 15、Visual Studio C++ Build Tools 和 PowerShell 7。进入 Dev 目录，依次运行 Xe/Prepare.ps1、FsrCheck/Test-Fsr.ps1、FsrCheck/BuildBridge.cmd 和 Pack.ps1。按本机环境调整脚本中的代理和 SDK 路径。运行 FlipTest/TestSwitches.ps1 检查打包产物。在仓库根目录运行 `dotnet run --project tests/CoreTests.csproj -c Release` 可检查性能统计、回调和日志。

## 自动构建与发布

推送 main、提出 PR 或手动运行 [Build and release](https://github.com/FirstMelody/SodiumXIV/actions/workflows/build-release.yml) 时，工作流会校验 Dalamud 和 SDK 依赖，编译托管插件及两个原生桥接库，运行离线回归，上传 `SodiumXIV.zip` 和候选 `repo.json`。实际 GPU 插帧与游戏内切换仍需本地验证。

推送指向 main 历史的 `v主版本.次版本.修订号` 标签时，工作流会创建 GitHub 预发布版，核对安装包 SHA-256 后再更新本仓库的单插件发布清单。新旧两个订阅源会定时读取清单。普通提交不会改变玩家安装的版本。

## 来源

本项目由 FirstMelody 维护，基于 Lucas 的 [Frame Perfect](https://github.com/ldallacqua/FramePerfect/tree/5e412fb) 分叉开发。保留上游贡献记录。AMD 和 Intel 运行库分别附带 AMD-LICENSE.md 和 LICENSE.txt。原生桥接测试说明及 SDK 来源见 Dev/FsrCheck/README.md。

