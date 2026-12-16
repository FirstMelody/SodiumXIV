# SodiumXIV

适用于最终幻想 XIV 的 Dalamud 图形插件。支持 DLSS 和 XeSS 超分、FSR FG、XeFG 和 DLSSG 补帧、窗口化 Flip、Reflex、XeLL、性能浮窗与运行库管理。

## 安装

在 Dalamud 设置的自定义插件仓库中添加以下[共享仓库](https://github.com/FirstMelody/DalamudPlugins)地址。已订阅 LithiumXIV 旧源的用户可继续使用原地址，迁移时替换旧条目即可。

    https://raw.githubusercontent.com/FirstMelody/DalamudPlugins/main/pluginmaster.json

性能浮窗优先显示 NVIDIA 显卡整体占用率，无法读取时显示游戏进程在渲染显卡上最忙的 3D 或计算引擎占用率。每秒采样一次，GPU 持续高占用（连续 5 次达到 96%）且连续两秒补帧总提交帧数不高于原始输入帧数的 1.5 倍时，才建议关闭补帧或降低渲染比例。提示不会自动修改设置。计数器不可用时显示 GPU --。

加载时后台清理配置目录中过期的桥接 DLL 和旧兼容包中已不使用的 SR、RR 组件。仅清理通过校验的文件，保留当前桥接、备份和可选引擎。

安装或更新后，插件根据实际渲染显卡和已选引擎推荐缺失组件。点击「下载并安装」才会联网获取运行库，也可稍后到「运行库与状态」手动安装。插件包只包含托管插件与自有桥接 DLL。厂商组件分开安装，优先复用通过校验的本地缓存。首次安装校验固定版本的 SHA-256 和厂商签名，Streamline 使用固定文件哈希。下载源不支持分段传输时，Streamline 会回退到完整压缩包。

- 默认常驻 Flip 和 FSR FG 共用 AMD 组件。RTX 默认使用游戏 DLSS，选择 XeSS 时才推荐 XeSS 超分组件。非 RTX 默认推荐 XeSS 超分。
- 原生 Intel XeFG 和 XeLL 仅在非 RTX 选择 XeFG 时推荐。升级会分别校验二者，复用未变化的文件。RTX 上的 CUDA XeFG 使用单独的兼容包。
- 游戏 DLSS 低于 310.9.16 时，RTX 用户可自行勾选更新。安装会先备份并替换游戏目录的 nvngx_dlss.dll，之后需完全重启游戏。第三方补帧兼容包同样需要主动勾选。
- 独立 SodiumNR 仍为本地实验组件，发布包不附带该组件或专有模型，未配置的设备不会自动下载。

停用 FramePerfectCN、Frame Perfect 和 XivDlssFix 后安装 SodiumXIV。使用 `/sodium` 打开设置，也支持旧命令 `/fpcn`。

## 遇到问题时导出诊断包

问题出现后输入 `/sodium report`，或在「运行库与状态 → 工作状态」点「导出诊断包」。资源管理器会选中新生成的 ZIP。请检查内容后手动发送给开发者，同时说明发生时间、复现步骤和画面现象。若资源管理器没有打开，可点「复制路径」。

诊断包的 `plugins.txt` 列出当前已加载插件的显示名、内部名和版本号。`modules.txt` 列出游戏进程中可枚举的模块、来源目录类别和磁盘版本，标出 ReShade、图形代理与叠加层候选。同名模块分别保留。加载记录无法证明注入方式、功能是否开启或谁引起冲突。

`report.txt` 包含显示器、渲染显卡与显存预算、驱动、交换链、引擎切换、运行库与桥接校验、进程资源和 Hook 状态。`frames.csv` 保存最近约一秒的原始帧间隔。`timeline.csv` 按秒汇总最近 30 秒内的原帧耗时、GPU 读数、队列和 GPU 保护上限等。无近期 GPU 读数时记为 -1，未设置上限时记为 0。提交倍率是估算值，实际显示间隔仍需呈现跟踪确认。

诊断包还包含画面设置、插件专用日志尾部和筛选后的 SodiumXIV 宿主日志。常见路径、网址、邮箱和凭据字段会被遮盖。不打包 DLL、全量 Dalamud 日志、截图、游戏文件或其他插件配置，不自动上传。文件保存在插件配置目录的 `Diagnostics` 子目录。

## 使用

RTX 显卡直接选择 DLSS 或 XeSS，点击应用后跨重启保存。DLSS 会覆盖游戏的 FSR 选择，通道暂不可用时保留 DLSS 选择并提示原因。非 RTX 使用 XeSS。

窗口和无边框模式下默认常驻 Flip。关闭补帧或使用 `/sodium off` 会保留原始帧输出。需要测试游戏原生呈现时，在「运行库与状态 → 详细诊断与呈现测试」关闭「常驻 Flip」。这会同时停止补帧，并记住关闭选择。返回后可在同一位置恢复 Flip，再按需开启补帧。独占全屏会暂停 Flip，窗口模式恢复后自动重试。

在「补帧」页，RTX 显示 FSR FG、XeFG、DLSSG，选择 XeFG 会使用 CUDA 后端。Radeon 显示 FSR FG 和 XeFG。命令 /sodium xefg 按同样规则选择后端。关闭 Flip 时仅支持 FSR FG。

AMD Radeon 的 XeFG 默认使用 Intel 原版 ×2。选择「补帧 → XeFG → ×3 / ×4 / 自适应」可按需下载实验性多帧模型数据，下载完成后点击应用。需要 Intel 兼容版 XeFG 1.3.1.78、XeLL 1.3.2.10。×2 与多帧输出之间切换会重建输出。自适应按帧时间在 ×2 到 ×4 之间选择倍率，实际可用倍率受运行库能力限制。若模型或版本校验失败，使用原版 ×2，并显示原因。

多帧支持使用 [MFG-Unlocker v1.7.3](https://github.com/dashdogy/MFG-Unlocker/tree/v1.7.3) 的模型适配组件（Michael Robles，MIT）。仅在插件目录的独立 Intel 库副本上进行进程内适配，不安装代理 DLL，不改游戏文件。此路径未经 Intel 官方支持，可能引起崩溃。尚待 Radeon 游戏实测。详见 [构建和验证说明](Dev/XeMfg/README.md)。

RTX 40 的 DLSS FG 和 CUDA XeFG 均使用 Compatibility/DLSSG 下的第三方兼容包。×2、×3、×4 和自适应共用同一后端，切换倍率不用重启，不回退到官方包。RTX 50 的 DLSS FG 使用官方包，CUDA XeFG 使用第三方兼容包，切换运行库需重启。实际倍率受运行库报告的能力限制。第三方上游仅建议离线使用，尚未在 RTX 40/50 上实机验证。

「帧率策略」默认选择「原始帧优先」，保留手动限帧，不按补帧倍率压低游戏帧率。「跟随刷新率」按显示器刷新率和实际提交倍率计算输入上限，例如 144 Hz 下 ×4 约为 36 FPS。「自适应目标」按自定义目标计算。升级时保留自定义目标，原先跟随刷新率的配置默认改为原始帧优先。

DLSS FG 和 CUDA XeFG 需要 Flip 和额外的运行库。首次安装按当前选择推荐组件，切换引擎时可在补帧页或「运行库与状态」补装。RTX 50 的 DLSSG 使用官方 NVIDIA Streamline。RTX 20/30/40 的第三方兼容包需手动勾选，上游仅建议离线使用。[运行库与倍率说明](https://github.com/FirstMelody/SodiumXIV/blob/main/Dev/DlssG/README.md)。关闭补帧时可保留 Flip。再次开启官方 DLSSG 会等待旧输出退出并重建交换链。

在「补帧」页选择引擎和 UI 处理方式，点击「应用」。遇到文字闪烁、窗口边缘扭曲或补帧暂停时，在「运行库与状态」查看捕获路径和 UI 抽样，再点击「复制诊断」。底图计数仅表示取得了底图，不代表所有像素都分离正确。

旧版 CleanWindow 1.0.0.2 的已知构建使用可卸载的抓帧过滤器，只抓取游戏主交换链。其他构建沿用自身的抓帧路径。如果检测到已有补丁或 Dalamud 内置的 MonoMod 接口不兼容，SodiumXIV 会暂停补帧。旧版 Harmony 补丁已留下的引用可能持续到游戏进程退出。

可用 `tests/CleanWindow` 检查抓帧和双向重载。设置 `DALAMUD_HOME` 后运行 `dotnet run --project tests/CleanWindow -c Release -- <原版DLL> <同版本重编译DLL> Dev/bin/Release/SodiumXIV.dll`。测试使用模拟交换链，对新过滤器和宿主的加载上下文执行回收断言，旧版 Harmony 对照组仅报告回收结果。

FSR FG 与 Flip 同时开启时，「UI 处理」提供四种选择。

- **自动** 在没有 ReShade 分层且 UI 识别为自动时优先使用 AMD 双输入，其他情况使用独立合成。底图不可靠时仅显示原始帧。
- **AMD 双输入** 将完整画面与同一帧的无 UI 底图交给 AMD 识别界面，不再叠加插件的 UI 图层。缺少底图的帧使用完整插值。
- **独立合成** 先对底图插值，再合成 UI。
- **完整插值** 只提交最终画面，不捕获底图。此选择不改变 XeFG 的 UI 分离设置。

以下「UI 识别」选项用于独立合成。手动指定 AMD 双输入或完整插值时，按上述方式执行。

- **自动** 默认比较画面差异。启用 Flip 且有 ReShade 特效前后画面时，差异覆盖率连续两次超过 75% 会尝试兼容模式，连续五次低于 60% 时切回。
- **兼容模式** 适合使用 AcrylicXIV 等毛玻璃效果时补帧看起来没有变化的情况。需要 Flip 和支持完整插件的 ReShade。重放 UI 绘制会增加开销。缺少绘制事件或无法取得分层画面时，插件会回退到画面差异。
- **原方式** 仅比较画面差异，跳过覆盖率抽查和绘制重放。未安装 ReShade 也可以使用。

### 补帧时的 UI 处理

**底图从哪里来？** 插件优先在超分结束后、游戏绑定 UI 深度目标前保存后缓冲。这是按游戏渲染命令推断的边界，不是游戏提供的 UI 开始通知。若游戏先画到离屏纹理，则匹配同一帧的颜色和深度资源；顺序改变时，连续三次观测到延后配对才启用该路径。离屏资源在输出线程按需创建。

连续三次未取得底图时，检查 D3D11 实际绑定。Flip 自动识别还可通过支持绘制事件的 ReShade 检查最多 16 次原生绘制，匹配当前后缓冲、交换链深度、视口和混合状态。连续六次失败后可尝试同一帧的 DLSS / XeSS 输出。后两种候选必须通过三轮 GPU 差异验证；不匹配时暂停候选探测 120 个输入帧。连续成功 30 帧后锁定路径，连续丢失三帧后重新探测。不会拿上一帧补底图。

**何时暂时停补帧？** 在保护模式下，缺底图时直接提交原始帧，第八个连续可靠输入恢复补帧。自动识别通常每秒在 64 × 36 个位置取样，延迟至少三个输入帧非阻塞读取 16 字节统计量。验证候选和排查异常时短暂加密采样。独立合成连续两次发现 Alpha 或重建异常会改用不透明遮罩，连续四次或发现交替偏差会仅显示原始帧；五次正常样本后解除保护。独立 FSR 可比较真实中间帧与原帧的 UI 像素，异常时暂停 120 个输入帧后重试。Flip 只检查交给后端的纹理与原帧能否相互重建，不能直接检测厂商交换链内部生成的每一张图。

**谁合成 UI？** 原帧保留游戏的最终颜色，生成帧使用同一输入的底图和 UI 信息。FSR 独立合成使用直通 Alpha；DLSSG、CUDA XeFG 和支持显式合成的 Intel XeFG 使用预乘 Alpha。Intel XeFG 仅在收到配对纹理时请求开启合成，关闭 UI 分离则使用完整画面插值。手动选择 AMD 双输入时不再叠加另一张 UI。

Dalamud 的提交标记放在主视口 ImGui 帧末，覆盖该标记前的背景、窗口及前景绘制，包括走这些列表的 Avarice / Pictomancy 图像。ReShade 在特效前后分别比较同一颜色域的画面，并纳入晚到的 Overlay。AcrylicXIV 等毛玻璃效果使用绘制覆盖率或细微色差估算透明度，不会在每个生成帧重跑模糊。独立于这些阶段的第三方渲染、其他视口和已经写进底图的世界标记无法保证分离。

### 实验性 DLSS NR

已安装 RenoDX DLSS5 和 ReShade 完整插件支持时，NR 接管后直接打开首个「DLSS NR」标签。按中文名称或原始参数名搜索，悬停查看原名和已保存值。底部的「应用修改」同时保存 DLSS 和 NR 设置。运行库另行安装，测试包不包含第三方 NR 模型。RTX 20/30/40 系列使用的 FP16 兼容库是第三方未签名版本。

- 实时参数由当前 RenoDX 控制接口枚举，按「应用修改」后生效。重新读取会放弃未应用修改，重建还原基准。
- 启动参数通过 ReShade 配置缓存写入，重启后请重新读取并检查日志。已验证的 RenoDX 10.8 构建可直接点击 DLSS NR 主开关，即时生效并保存，不参与草稿撤销。其他版本请使用 RenoDX 快捷键。高级原始值未公开有效范围，只使用已知可用值。路径和资源释放策略不开放写入。
- 「性能预设」暂存 75% 工作分辨率、单遍推理并关闭部分诊断。应用后重启，在同一场景比较原始帧时间、NR 耗时、队列忙次数及画面细节。耗时样本取自最近日志，点击重新读取可刷新。

### 自适应倍率

DLSS FG、CUDA XeFG 和 XeMFG 使用约半秒的采样窗口。低于 38 FPS 时回到 ×2，原帧率恢复到 43 FPS 以上且输出不足时才尝试升档。队列持续拒收时降档并延后重试。手动倍率仍受后端能力限制。Flip 联合输出可独立开启队列限速。跟随刷新率和自适应目标在限速持续留有余量时会短暂尝试更高的原帧率，仍遵守手动上限。

## 构建

在 Windows x64 使用 .NET 10、Dalamud API 15、Visual Studio C++ Build Tools 和 PowerShell 7。进入 Dev 目录，依次运行 `Xe/Prepare.ps1`、`FsrCheck/Test-Fsr.ps1`、`DlssG/Test.ps1 -HeadersOnly`、`FsrCheck/BuildBridge.cmd build-only dlssg`、`DlssG/Native/Build.ps1` 和 `Pack.ps1`。按本机环境调整脚本中的代理和 SDK 路径。运行 `FlipTest/TestSwitches.ps1` 检查打包产物和[驻留宿主热重载](Dev/DlssG/README.md#插件热重载)。在仓库根目录运行 `dotnet run --project tests/CoreTests.csproj -c Release` 可检查性能统计、回调和日志。

UI 回归：在仓库根运行 `dotnet run --project tests/ImGui/ImGui.csproj -c Release` 检查帧末提交顺序，使用其他 SDK 目录时指定 `-p:DalamudDir=路径`。准备好原生依赖后运行 `Dev\FsrCheck\TestCombo.cmd ui-state` 检查状态恢复和 Alpha，再进入 `Dev\obj\FsrCheck` 运行 `Combo.exe protect`、`Combo.exe candidate`、`Combo.exe offscreen`，使用 `protect-intel` 和 `offscreen-intel` 检查 Intel 后端。`layers-probe`、`layers-native` 和 `layers-limited` 需要另外配置相应的 ReShade 测试环境。测试程序会主动读回像素做断言，插件运行时不做同步回读。

## 自动构建与发布

推送 main、提出 PR 或手动运行 [Build and release](https://github.com/FirstMelody/SodiumXIV/actions/workflows/build-release.yml) 时，工作流会校验 Dalamud 和 SDK 依赖，编译托管插件、三个原生桥接库和常驻 Streamline 宿主，运行离线回归，上传 `SodiumXIV.zip` 和候选 `repo.json`。实际 GPU 插帧与游戏内切换仍需本地验证。

## 来源

本项目由 FirstMelody 维护，基于 Lucas 的 [Frame Perfect](https://github.com/ldallacqua/FramePerfect/tree/5e412fb) 分叉开发。AMD 和 Intel 运行库分别附带 AMD-LICENSE.md 和 LICENSE.txt。原生桥接测试说明及 SDK 来源见 Dev/FsrCheck/README.md。
