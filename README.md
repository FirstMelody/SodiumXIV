# SodiumXIV

适用于最终幻想 XIV 的 Dalamud 图形插件。支持 DLSS 和 XeSS 超分、FSR FG、XeFG、DLSS FG 和 CUDA XeFG 补帧、窗口化 Flip、Reflex、XeLL、性能浮窗与运行库管理。

## 安装

在 Dalamud 设置的自定义插件仓库中添加以下[共享仓库](https://github.com/FirstMelody/DalamudPlugins)地址。已订阅 LithiumXIV 旧源的用户可继续使用原地址，迁移时替换旧条目即可。

    https://raw.githubusercontent.com/FirstMelody/DalamudPlugins/main/pluginmaster.json

首次加载会提示按需下载运行库。AMD 组件供 Flip 和 FSR FG 使用，Intel 组件包含 XeSS、XeFG 和 XeLL。下载使用固定的官方版本，校验 SHA-256 和厂商签名后安装。可以跳过，稍后在「运行库与状态」页安装。旧版已经安装的组件会保留。RTX 显卡上，若游戏 DLSS 低于 310.9.16，安装提示会默认勾选 DLSS。点击「下载并安装」后会先备份并覆盖游戏目录的 nvngx_dlss.dll。请完全退出并重启游戏，仅重载插件无效。同版本或更新版本会跳过。

停用 FramePerfectCN、Frame Perfect 和 XivDlssFix 后安装 SodiumXIV。使用 `/sodium` 打开设置，也支持旧命令 `/fpcn`。

## 使用

DLSS FG 和 CUDA XeFG 需要 Flip 和额外的运行库。首次启动或升级时会检查缺件，也可在「运行库与状态」补装。RTX 40/50 推荐官方 NVIDIA Streamline。RTX 20/30 的第三方兼容包需手动勾选，上游仅建议离线使用。[运行库与倍率说明](https://github.com/FirstMelody/SodiumXIV/blob/main/Dev/DlssG/README.md)。关闭补帧并保留 Flip 可复用当前输出会话。

在「补帧与 Flip」页选择引擎和 UI 处理方式，点击「应用」。底图计数表示成功取得 UI 绘制前画面的帧数，无法单独证明遮罩正确。

FSR FG 与 Flip 同时开启时，「UI 处理」提供四种选择。

- **自动** 在没有 ReShade 分层且 UI 识别为自动时使用 AMD 双输入，其他情况使用独立合成。
- **AMD 双输入** 将完整画面与同一帧的无 UI 底图交给 AMD 识别界面，不再叠加插件的 UI 图层。缺少底图的帧使用完整插值。
- **独立合成** 先对底图插值，再合成 UI。
- **完整插值** 只提交最终画面，不捕获底图。此选择不改变 XeFG 的 UI 分离设置。

以下「UI 识别」选项用于独立合成或 XeFG 的辅助纹理。

- **自动** 默认比较画面差异。联合开启 Flip 和补帧时，如果 ReShade 分层可用，插件会定期抽查遮罩覆盖率。连续两次超过 75% 时尝试兼容模式，连续五次低于 60% 时切回。
- **兼容模式** 适合使用 AcrylicXIV 等毛玻璃效果时补帧看起来没有变化的情况。需要 Flip 和支持完整插件的 ReShade。重放 UI 绘制会增加开销。缺少绘制事件或无法取得分层画面时，插件会回退到画面差异。
- **原方式** 仅比较画面差异，跳过覆盖率抽查和绘制重放。未安装 ReShade 也可以使用。

### 补帧时的 UI 处理

同时开启补帧和 Flip 时，XeFG 默认对完整画面插值。开启 UI 分离后，插件会在取得游戏 UI 绘制前画面的帧上额外提供同一帧的底图和 UI 纹理。若只捕获到卫月绘制前的画面，XeFG 会继续使用完整画面插值。

FSR FG 选择独立合成时，插件会生成单独的 UI 纹理。加载 AcrylicXIV 时，未使用 ReShade 的差异模式会对细微色差估计透明度。ReShade 原生遮罩可用时，插件按实际绘制覆盖率合成半透明区域。两种处理都不会在生成帧上重新执行 AcrylicXIV 的模糊效果。

## 构建

在 Windows x64 使用 .NET 10、Dalamud API 15、Visual Studio C++ Build Tools 和 PowerShell 7。进入 Dev 目录，依次运行 Xe/Prepare.ps1、FsrCheck/Test-Fsr.ps1、FsrCheck/BuildBridge.cmd 和 Pack.ps1。按本机环境调整脚本中的代理和 SDK 路径。运行 FlipTest/TestSwitches.ps1 检查打包产物。在仓库根目录运行 `dotnet run --project tests/CoreTests.csproj -c Release` 可检查性能统计、回调和日志。

## 自动构建与发布

推送 main、提出 PR 或手动运行 [Build and release](https://github.com/FirstMelody/SodiumXIV/actions/workflows/build-release.yml) 时，工作流会校验 Dalamud 和 SDK 依赖，编译托管插件及两个原生桥接库，运行离线回归，上传 `SodiumXIV.zip` 和候选 `repo.json`。实际 GPU 插帧与游戏内切换仍需本地验证。

## 来源

本项目由 FirstMelody 维护，基于 Lucas 的 [Frame Perfect](https://github.com/ldallacqua/FramePerfect/tree/5e412fb) 分叉开发。AMD 和 Intel 运行库分别附带 AMD-LICENSE.md 和 LICENSE.txt。原生桥接测试说明及 SDK 来源见 Dev/FsrCheck/README.md。

