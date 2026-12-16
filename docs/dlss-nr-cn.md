# DLSS 5 Neural Rendering 接入评估

## 当前结论

保留实验方向，暂不随插件发布。本项目固定的 Streamline 2.14.16 头文件提供 DLSS、DLSS-D 和 DLSS-G，未找到 NR 的公开调用定义。不能用 Ray Reconstruction 的接口代替 NR。[NVIDIA 开发者介绍](https://developer.nvidia.com/blog/whats-new-for-game-developers-dlss-5-with-3d-guided-neural-rendering-nvidia-ace-updates-and-new-rtx-kit-capabilities)描述了颜色和运动矢量输入及 RTX 50 系列运行场景，不能据此认定 RTX 3070 Laptop 支持。先取得来源和签名可验证的运行库、明确的接口及许可，再用独立进程查询设备支持并验证输出。签名不匹配时不加载。

## 接入位置

- 最小验证范围为游戏原生 DLSS、无补帧、完整输出区域。参考 [D3D11 桥接项目](https://github.com/NIGos/dlss5-bridge)验证外置方案时，保留游戏原始 Evaluate 调用，关闭 Sodium 的 XeSS 替换。外部 NGX 拦截器与内置替换不能同时接管。安装钩子的日志不足以证明 NR 已经执行。
- 内置原型可在 DlssController.EvaluateDetour 的 ReplaceDlss 分支旁互斥选择。在锐化、UI 和补帧之前，每个真实帧只执行一次。先确认运行库需要原始输入还是超分结果，再决定是否保留原生超分。仅在完整输出成功后才允许跳过原调用。
- Dev/XeSuperResolution.cs 的 ReplaceDlss 已能取得场景色、深度、速度、输出、有效尺寸、抖动、运动矢量比例和历史重置标记。按实际 SDK 核对单位、格式、曝光、颜色空间和子区域，缺失必需输入时保留原路径。切场景、分辨率变化、失败后恢复时重置历史。
- 若需要 D3D12，可复用 Dev/Xe/Xe.cpp 的同适配器共享纹理和双向 GPU 围栏设计。输出先落在独立纹理，成功才回写。初始化失败或不支持时保留游戏输出。设备移除或队列卡死不能假定能在进程内安全回退。

## 性能预算与验收

以全分辨率 RGBA16F 输入输出、RG16F 速度、R32F 深度各一张为例，单套纹理每像素 24 字节。2560×1440 约 84.4 MiB，3840×2160 约 189.8 MiB。若四张各完整复制一次，读写流量约为该值两倍。动态分辨率要分别按输入和输出尺寸计算。此估算不含模型、历史、临时缓冲、格式转换和驱动开销，也不代表实际耗时。

先在独立程序确认输出确有变化、静止画面稳定、镜头切换不拖影。再在游戏同场景固定渲染比例和帧率设置，预热后交替测原生、仅跨 API 传输、传输加 NR。分别记录 GPU 时间戳、等待、显存、真实帧 P50/P99 和帧率。60 FPS 的整帧预算为 16.67 ms，新增耗时只能占现有余量。最后再开补帧检查姓名牌、透明 UI、切引擎和窗口缩放，单独记录显示帧率。
