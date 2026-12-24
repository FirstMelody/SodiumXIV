# SodiumXIV

最终幻想 XIV 的 Dalamud 图形插件：支持 **DLSS / XeSS / FSR 超分**、**FSR FG / XeFG / DLSSG / CUDA XeFG 补帧**、**无边框 Flip**、**RTX DLSS NR** 与 **Lightwarden 光照**。

## 安装

在 Dalamud 设置 → 实验性 → 自定义插件仓库中添加[共享仓库](https://github.com/FirstMelody/DalamudPlugins)：

```text
https://raw.githubusercontent.com/FirstMelody/DalamudPlugins/main/pluginmaster.json
```

- 安装前请停用 `FramePerfectCN`、`Frame Perfect` 与 `XivDlssFix`。
- 输入 `/sodium` 打开设置（兼容旧命令 `/fpcn`）。
- 所需运行库（AMD / Intel / Streamline / DLSS NR / Lightwarden）可在面板提示或「运行库」页按需下载。RTX 显卡也可在「运行库」页备份并更新游戏目录的 `nvngx_dlss.dll`（需重启游戏）。

## 快速上手

首次安装或从「跟随游戏」升级时会按显卡和游戏输出分辨率设置渲染比例，可在「超分」页调整。

输入 `/sodium preset` 打开本机推荐预设（默认选中「均衡」），点击「应用预设」或输入 `/sodium preset 均衡` 即可生效。

### 推荐引擎

| 显卡 | 超分 | 推荐补帧 |
| --- | --- | --- |
| GeForce RTX 20 / 30 系 | DLSS · Preset K | CUDA XeFG |
| GeForce RTX 40 系 | DLSS · Preset M / L | CUDA XeFG |
| GeForce RTX 50 系 | DLSS · Preset M / L | CUDA XeFG |
| 非 RTX 显卡 | XeSS / FSR | XeFG + XeLL |

> CUDA XeFG 与兼容版 DLSSG 需要 **NVIDIA R580+** 驱动（无需安装 CUDA Toolkit）；驱动版本不足时可选 FSR FG。

### 常用命令

| 命令 | 说明 |
| --- | --- |
| `/sodium` | 打开设置窗口 |
| `/sodium preset [名称]` | 打开预设页或直接应用指定预设 |
| `/sodium on` / `off` | 开启 / 暂停补帧 |
| `/sodium compat` / `compat off` | 切换原窗口 FSR FG 兼容模式（适合滤镜 / 录屏） |
| `/sodium hud` / `dtr` | 切换性能浮窗 / 服务器信息栏 |
| `/sodium lw` | 打开 Lightwarden 光照面板 |
| `/sodium report` | 导出诊断包 |

## 功能要点

- **前后台独立限帧**：在「补帧 → 帧率限制」中单独限制前台或后台原始帧率，无需开启补帧。
- **FSR 超分**：在「超分 → 引擎」选择，RX 6000 及以上为 FSR 4.1，其余显卡为 3.1。
- **HDR / 10 位输入**：保留游戏原始位深与 RenoDX 等输出的 HDR10；若开启了系统 HDR 但游戏输出 10 位 SDR，可在「补帧 → 10 位输入」手动指定。FP16 scRGB 下自动回退 FSR FG + Flip。
- **铭牌平滑**：使用 CUDA XeFG 时默认开启，支持 SDR 与 HDR10，可在「补帧」页开关。
- **个人预设**：在「预设」页保存当前画质与补帧配置（可选包含 NR / Lightwarden），切换后支持一键恢复。
- **集体动作（GPose）**：进入时自动弹出折叠的预设页，退出时自动收起。

## 构建

需要 Windows x64、.NET 10、Dalamud API 15、Visual Studio C++ Build Tools 与 PowerShell 7。

在 `Dev` 目录依次运行 `Xe/Prepare.ps1`、`FsrCheck/Test-Fsr.ps1`、`FsrCheck/BuildBridge.cmd`、`Pack.ps1`；仓库根目录运行 `dotnet run --project tests/CoreTests.csproj -c Release` 执行离线测试。

## 来源

由 FirstMelody 维护，基于 Lucas 的 [Frame Perfect](https://github.com/ldallacqua/FramePerfect/tree/5e412fb) 分叉开发。第三方运行库许可见 `Dev/AMD-LICENSE.md` 与对应目录。
