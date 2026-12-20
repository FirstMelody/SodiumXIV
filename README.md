# SodiumXIV

适用于最终幻想 XIV 的 Dalamud 图形插件。支持 DLSS 和 XeSS 超分、FSR FG 、DLSSG 和 XeFG 补帧。额外增加了对RTX显卡的DLSS5(DLSSNR)的支持。

## 安装

在 Dalamud 设置的自定义插件仓库中添加以下[共享仓库](https://github.com/FirstMelody/DalamudPlugins)地址。已订阅 LithiumXIV 旧源的用户可继续使用原地址，迁移时替换旧条目即可。

    https://raw.githubusercontent.com/FirstMelody/DalamudPlugins/main/pluginmaster.json

首次加载会提示按需下载运行库，也可以跳过，稍后在「运行库」页安装。AMD 组件供 Flip 和 FSR FG 使用，Intel 组件包含 XeSS、XeFG 和 XeLL。插件会校验这些组件的 SHA-256 和厂商签名。旧版已经安装的组件会保留。

RTX 显卡上，若游戏 DLSS 低于 310.9.16，可手动勾选更新。确认下载后，插件会先备份再替换游戏目录的 nvngx_dlss.dll。更新后请完全退出并重启游戏，仅重载插件无效。同版本或更新版本会跳过。

停用 FramePerfectCN、Frame Perfect 和 XivDlssFix 后安装 SodiumXIV。使用 `/sodium` 打开设置，也支持旧命令 `/fpcn`。

## 使用

输入 `/sodium preset` 查看本机推荐。插件读取游戏实际使用的显卡、专用显存、输出分辨率和刷新率，预览模型、渲染尺寸和补帧参数。默认选中「均衡」。点击「应用预设」或输入 `/sodium preset 均衡` 生效。更换显卡或分辨率后，可重新预览并应用。

### 帧率与后台运行

- 在「补帧 → 帧率限制」开启「限制后台原始帧率」并点击「应用」。默认关闭，初始上限为 30 FPS，可调范围为 5–120 FPS。无需开启补帧，切回游戏后恢复前台设置。
- 使用 Flip 时，切到其他应用会隐藏独立输出窗口。切回游戏并稳定保持前台 0.5 秒后，插件会等到新的原始帧再恢复显示。
- 服务器信息栏默认显示「原始 60 · 实际 120 · GPU 45%」。在「运行库 → 工作状态」切换「服务器信息栏」，也可以输入 `/sodium dtr`。该开关与性能浮窗相互独立。
- 「原始」是游戏原始帧率，「实际」按输出提交帧数统计，包含补帧，无法反映显示器最终显示了多少帧。GPU 占用优先读取 NVIDIA 整卡数据，无法读取时使用游戏进程的 GPU 占用。缺少有效采样时显示 `--`。

### 显卡与模型

| 游戏渲染显卡 | 超分 | 推荐补帧引擎 |
| --- | --- | --- |
| GeForce RTX 20 / 30 系 | DLSS · Preset K | CUDA XeFG |
| GeForce RTX 40 系 | DLSS · Preset M 或 L | CUDA XeFG |
| GeForce RTX 50 系 | DLSS · Preset M 或 L | NVIDIA 官方 DLSSG |
| 非 RTX 显卡 | XeSS | XeFG + XeLL |

RTX 40 / 50 系在 4K 及以上使用 33.3% 渲染时选 L，其余比例选 M。模型取舍参考 [NVIDIA 的说明](https://www.nvidia.com/en-us/geforce/news/dlss-4-5-super-resolution-available-now/)。在质量档和 DLAA 下选 M 是 SodiumXIV 的偏好。未匹配到上述系列的 RTX 由 DLSS 运行库选模型，保留原帧。

### 常用输出分辨率与渲染比例

| 游戏输出 | 画质优先 | 均衡 | 流畅优先 | 低延迟 |
| --- | --- | --- | --- | --- |
| 1920 × 1080 | 100% | 76.9% | 66.7% | 66.7% |
| 2560 × 1440、3440 × 1440 | 76.9% | 66.7% | 约 58% | 约 58% |
| 3840 × 2160 | 66.7% | 50% | RTX 40 / 50 系用 33.3%，其余用 43.5% | 50% |
| 5120 × 2880 及以上 | 50% | RTX 40 / 50 系用 33.3%，其余用 43.5% | 同均衡 | 同均衡 |

比例按宽高分别计算。例如 4K 输出时，RTX 4080 的均衡档为 M、约 1920 × 1080 输入，流畅档为 L、约 1280 × 720 输入。实际尺寸由游戏和超分运行库决定。

「画质优先」和「低延迟」关闭补帧，低延迟同时取消插件原帧限制。「均衡」从 100 Hz 起启用 ×2，「流畅优先」从 90 Hz 起启用 ×2，160 Hz 起在支持的 Streamline 后端使用自适应倍率。专用显存不足 7 GiB 时固定 ×2，CUDA 光流改用粗精度。手动关闭常驻 Flip 时保留原帧。开启补帧时按实际提交倍率跟随刷新率。

CUDA XeFG 和兼容版 DLSS FG 使用第三方兼容包，仅建议离线使用。需要 NVIDIA R580 或更新驱动（CUDA 驱动接口 13.0+），无需安装 CUDA Toolkit。暂时无法更新驱动时可选 FSR FG。

缺少运行库时，预设会提示需要安装的组件，保留当前输出。可以点「仅应用超分」切换引擎、模型和渲染比例，补帧、限帧和低延迟设置保持不变。内置方案不会自动安装运行库或开启实验性 XeMFG。

「保存当前」可将已应用的超分、低延迟、补帧和限帧设置存为个人预设。NR、光照、运行库与常驻 Flip 诊断开关独立管理。切换时可以取消，开启补帧的方案会等到实际生成帧再保存。应用成功后可点「恢复切换前设置」撤销。

### HDR 与高精度输出

已用 RenoDX 等组件输出 HDR10 时，保持 Windows HDR 开启，在「补帧」页查看画面格式。SodiumXIV 读取游戏实际后缓冲，保留原始位深。它不会开启系统 HDR，也不会把 8 位 SDR 转为 HDR。

10 位输入默认优先读取 RenoDX 等组件写入的交换链色彩空间。没有有效标记时跟随游戏所在显示器。若 Windows 开了 HDR，但游戏实际输出 10 位 SDR，可将「10 位输入」改为「SDR」并应用。已确认来源为 PQ / BT.2020 时也可手动选「HDR10」。详细诊断会分别列出交换链声明和实际后缓冲格式。

FP16 scRGB 建议用常驻 Flip 或 FSR FG。XeFG、CUDA XeFG 和兼容版 DLSSG 请使用 HDR10。选择这些引擎时，若检测到 FP16 scRGB 且已安装 FSR 运行库，正常启动会临时改用 FSR FG + Flip，保留已保存的引擎设置。限时测试不会自动切换。高精度输出使用不透明 UI 遮罩。更新前若已使用过 Streamline 补帧，请完整重启一次游戏以加载新宿主。

### NVIDIA 游戏滤镜

若 Alt+F3 能打开但画面没变化或闪烁，可在「补帧」页开启「原窗口输出（NVIDIA 滤镜兼容）」并应用。常驻 Flip 会在独立窗口显示画面，附着在游戏原窗口的滤镜可能无法作用于它。单独关闭补帧仍会保留当前输出窗口。

1. 输入 `/sodium filters` 暂停补帧并切回游戏原窗口，保留现有超分设置。测试一次明显的颜色变化。
2. 滤镜生效后，若需要补帧，输入 `/sodium on` 尝试原窗口的 FSR FG ×2。可用 `/sodium off` 再次关闭补帧。
3. 输入 `/sodium filters off` 恢复常驻 Flip，再按需开启 XeFG 或 DLSSG。输出窗口的选择在重载后保留。

若提示游戏不受支持或滤镜列表为空，先检查 [NVIDIA App 的游戏滤镜和照片模式开关](https://www.nvidia.com/en-us/software/nvidia-app/release-highlights/)。原窗口输出无法更改 NVIDIA 对游戏的识别。若仍有问题，请记录具体症状、滤镜名称和两种输出的测试结果，用 `/sodium report` 导出本地诊断包。

### 运行库与铭牌

「检查全部」使用共用的运行库清单，缓存 6 小时。独立版 DLSS NR 的桥接库、NVIDIA 原版和 FP16 版模型分别检查版本。Lightwarden 的渲染包与卫月插件按同一版本配对。离线时优先保留已缓存的新版，再用随包清单。玩家的 NR 或 Lightwarden 版本更高时保留本地文件，跳过降级和修复提示。版本号只用来阻止降级，加载和接管仍须通过校验。

已安装官方 0.16.2 版 NR 桥接库的玩家，首次加载前会自动备份并更换桥接库，避免游戏直接退出时丢失设置。若文件缺失或校验不符，展开「DLSS NR · 神经渲染」，确认后可备份并修复。插件保留 INI 和校准数据，将被替换的文件放入 SodiumNR 下的 `backup-*` 目录。已加载的组件需要先停用并重启游戏。

CUDA XeFG 如果持续丢失大量原帧且队列卡住，插件会先排空队列并重新设置倍率。若仍不恢复，会尝试重建，最后回到原帧。手动重新开启时不会复用已判定异常的补帧会话。

使用 CUDA XeFG 时，「铭牌平滑」默认开启，支持 8 位 SDR、10 位 SDR 和 HDR10。已手动关闭的设置会保留。可在「补帧」页单独开关并应用。

插件会连续核对铭牌位置，保留文字边缘的原始颜色。铭牌交叉、被遮挡、与固定 UI 冲突或历史画面不足时，相关区域会保留原有 UI 显示方式。显存紧张时会暂停处理。

## 构建

在 Windows x64 使用 .NET 10、Dalamud API 15、Visual Studio C++ Build Tools 和 PowerShell 7。进入 Dev 目录，依次运行 Xe/Prepare.ps1、FsrCheck/Test-Fsr.ps1、FsrCheck/BuildBridge.cmd 和 Pack.ps1。按本机环境调整脚本中的代理和 SDK 路径。运行 FlipTest/TestSwitches.ps1 检查打包产物。在仓库根目录运行 `dotnet run --project tests/CoreTests.csproj -c Release` 可检查性能统计、回调和日志。

## 自动构建与发布

推送 main、提出 PR 或手动运行 [Build and release](https://github.com/FirstMelody/SodiumXIV/actions/workflows/build-release.yml) 时，工作流会校验 Dalamud 和 SDK 依赖，编译托管插件及两个原生桥接库，运行离线回归，上传 `SodiumXIV.zip` 和候选 `repo.json`。实际 GPU 插帧与游戏内切换仍需本地验证。

## 来源

本项目由 FirstMelody 维护，基于 Lucas 的 [Frame Perfect](https://github.com/ldallacqua/FramePerfect/tree/5e412fb) 分叉开发。AMD 和 Intel 运行库分别附带 AMD-LICENSE.md 和 LICENSE.txt。原生桥接测试说明及 SDK 来源见 Dev/FsrCheck/README.md。

