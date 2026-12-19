# Streamline 补帧

在「补帧」页打开补帧开关，选择 DLSSG 或 XeFG（RTX 上使用 CUDA），点击「应用」。两个引擎会保存选择，没有试用倒计时。命令 /sodium dlssg 和 /sodium dlssgxefg 分别选择对应引擎。只关补帧时保留 Flip。恢复官方 DLSSG 时异步重建输出交换链和队列。切换 DLSS FG 与 CUDA XeFG、更改光流精度或改变窗口尺寸时重建输出交换链。Streamline 和已绑定的 D3D12 设备在进程内复用，关闭 Flip 后仍保留这部分资源。

倍率默认为 ×2。×3 和 ×4 依赖运行库报告的能力。「自适应」按原始帧率和队列拥堵情况在 ×2 到 ×4 之间自动选择，上限仍受运行库报告的能力限制。原始帧优先模式不根据倍率自动限帧。HUD 中的倍率是当前应用值，实际新增帧请看生成与提交计数。光流精度默认中，4K 降档按总像素判断。标题和角色选择界面只提交原始帧。无 UI 底图缺失时跳过插值。

RTX 20/30 安装兼容包后，DLSS FG 和 CUDA XeFG 从首次初始化起共用已校验的 `sm86_backend.dll`，避免先开 DLSS FG 后全进程只能使用 ×2。单独使用 DLSS FG 不需要 XeFG 内核。更改这个启动顺序的版本需要重启游戏后生效。

CUDA XeFG 在首次启动和切换引擎时均启用 `UseHudless=1`。兼容后端 0.4.3-bugfix2 的 `Auto` 会连同姓名牌等 UI 一起插值。严格模式下缺少有效底图可能导致后端终止游戏进程，因此输出线程在补帧前检查底图和 UI 纹理，缺帧或规格不匹配时只显示原帧。更新已加载的常驻宿主后需完整重启游戏一次。

## 运行库

从 0.14.1 起，首次启动或从旧版升级时会按显卡检查插件配置目录，缺件时提示下载。也可以进入「运行库」点击「检查全部」后补装。安装只写入缺失或校验失败的组件，旧文件保留为 .bak。安装完成后请完全重启游戏。

RTX 40 的 DLSS FG 和 CUDA XeFG 均使用 Compatibility/DLSSG 下的第三方兼容包。×2、×3、×4 和自适应共用同一后端，切换倍率不用重启，不回退到官方包。RTX 50 的 DLSS FG 使用官方包，CUDA XeFG 使用第三方兼容包，切换运行库需重启。实际倍率受运行库报告的能力限制。第三方上游仅建议离线使用，尚未在 RTX 40/50 上实机验证。

从固定版本发布包分段获取缺失文件，按解压后的 SHA-256 校验。官方 DLSSG 约 4.8 MiB，兼容版 DLSSG 约 11 MiB。在同一兼容目录中，切换至 XeFG 只需补装约 17 MiB 的 CUDA 内核。直接安装 CUDA XeFG 约 28 MiB。以上数字为下载量，不代表落盘大小。服务器不支持分段时回退到完整压缩包。

RTX 20/30 可手动选择第三方兼容组件。上游仅建议在离线环境使用。下载直接来自对应项目的固定版本，按 SHA-256 校验每个目标文件，不安装代理 DLL。

[单独下载 NVIDIA Streamline 2.14.16 SDK](https://github.com/NVIDIA-RTX/Streamline/releases/download/v2.14.16/streamline-sdk-v2.14.16.zip)。完全退出游戏后，从 `bin/x64` 选取下列六个生产版文件，放入 `%APPDATA%\XIVLauncherCN\pluginConfigs\SodiumXIV\DLSSG`。其他客户端请使用对应的插件配置目录。

[第三方兼容后端的适用范围与限制](https://github.com/sdli1995/dlssg_for_sm86#readme)。官方 SDK 不含第三方兼容后端。

插件包不包含 NVIDIA 或第三方补帧运行库。官方 Streamline 2.14.16 生产版文件为 sl.interposer.dll、sl.common.dll、sl.reflex.dll、sl.pcl.dll、sl.dlss_g.dll、nvngx_dlssg.dll。使用插件配置目录中的 DLSSG 文件夹。RTX 50 与旧兼容版共存时，将这六个官方文件单独放在 DLSSG/official。设备支持状态由 SDK 按渲染设备 LUID 检查。

GeForce RTX 20/30 的现有兼容目录需要匹配已固定版本的文件摘要。CUDA XeFG 依赖独立的光流内核包。第三方后端会改变进程内的 NVAPI 行为，上游仅建议离线使用。更换运行库请完全退出游戏。不要混合不同版本。首次启用仍需等待 SDK 初始化。初始化或设备绑定失败时请改用 Intel XeFG 或 FSR FG，重启游戏后再尝试 Streamline。

## 倍率切换回归

使用已校验的完整兼容包（含 `SodiumDlssg.dll` 和 XeFG 内核），分别在两个新进程运行 `ProbeSm86Frame.exe <DLSSG绝对路径> 45 --mfg-switch` 和 `ProbeSm86Frame.exe <DLSSG绝对路径> 45 --cuda-first`，不设置 `SODIUM_XEFG`。保持测试窗口在前台。两种顺序各交替启动六次，每轮按 ×2、×3、×4 请求；×3 和 ×4 各至少三次获得对应的实际提交数才通过。退出码 51 表示上限不足，52 表示请求被拒绝，53 表示实际提交次数不足。原来的隐藏窗口 `--repeat` 只验证会话生命周期。

## 插件热重载

旧版渲染桥已经绑定 Streamline 的游戏进程需要先重启一次。此后，`Streamline/bridge.sha256` 选择常驻宿主，`FSR/bridge.sha256` 选择可更新的渲染桥。宿主首次启用时加载，持有 SDK、回调、D3D12 设备、工厂代理和会话占用状态。渲染桥负责 UI、调度、输出队列和交换链。热重载不会卸载 NVIDIA SDK，也不承诺全程插帧。

重载时旧工作线程持有自己的渲染模块引用，独立收尾。新插件在框架更新时以零超时轮询线程句柄，窗口保持原生输出。旧会话退出且前台窗口检查通过后，插件按保存的设置自动恢复补帧。旧线程超过 15 秒仍未退出时取消本次 Streamline 恢复，保留线程及资源。若宿主文件更新但接口兼容，本次仍使用已加载的宿主；若接口不兼容、设备或 SDK 路径变更、资源释放失败，请重启游戏。

`HostApi.h` 是两个 DLL 的 v2 接口。只传固定布局的数据、原生指针和 COM 接口；不跨 DLL 传递 SDK 结构或 C++ 容器。更改字段顺序、签名或所有权时必须升级 `HostVersion`。`open` 返回带引用的设备或空指针，`create` 按实际后缓冲的 DXGI 格式创建并交出交换链，`retire` 消耗交换链并在未释放时交回，`present` 返回的输入围栏由 SDK 持有。

打包后运行 `pwsh -NoProfile -File .\DlssG\TestReload.ps1` 检查宿主接口、并发占用与渲染桥卸载。可加 `-PreviousPackage <上次解压目录>` 检查两份不同哈希的、支持独立宿主的渲染桥。该测试不启动 GPU 插帧。实机验收时，开启补帧并确认有新增帧，更新渲染桥后在 `startup.log` 检查“复用常驻宿主”和“复用设备”，同时核对额外提交帧数持续增加、原生窗口可操作且没有重叠输出。

## 诊断

原生桥在完整关闭时依次等待队列、停用补帧、释放交换链、清理保留的资源、完成退出。释放超时会停止复用异常会话，需重启游戏。4K 诊断中的 Present 包括提交和读取 SDK 状态，等待时间指工作线程等待输入可复用的时长。SDK 围栏计数为零时仍使用完整提交围栏。后台合成测试不能代表前台实际插帧率。

## 构建

在 Dev 目录执行 .\DlssG\Test.ps1 -HeadersOnly、.\FsrCheck\BuildBridge.cmd build-only dlssg、.\DlssG\Native\Build.ps1 和 .\Pack.ps1。省略 -HeadersOnly 可在单独的 official-probe 目录检查官方 SDK。早期 Reflex 等待只在可安全取得帧令牌时启用，其他帧回到输出线程。

## SM86 离线卷积测试

运行 .\DlssG\CudaSmoke.ps1。脚本使用工作区内的 CUDA 13.2 工具链和固定提交的 [MFG-Unlocker CUDA 源文件](https://github.com/dashdogy/MFG-Unlocker/tree/753953773d4925bece82f92f191d0747b9973105/source/native/xess/cuda)，只在 obj 中生成测试文件。它检查一层合成输入的 INT8 卷积，覆盖边缘填充、正负输入和 16 个通道。没有加载 Intel 权重、第三方代理或游戏进程。该结果不能用于估算整帧耗时或证明完整模型可用。
