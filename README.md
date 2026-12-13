# SodiumXIV

适用于最终幻想 XIV 的 Dalamud 图形插件。支持 DLSS 和 XeSS 超分、FSR FG 和 XeFG 补帧、无边框 Flip、Reflex、XeLL、性能浮窗与运行库管理。

## 安装

在 Dalamud 设置的自定义插件仓库中添加以下[共享仓库](https://github.com/FirstMelody/DalamudPlugins)地址。已订阅 LithiumXIV 旧源的用户可继续使用原地址，迁移时替换旧条目即可。

    https://raw.githubusercontent.com/FirstMelody/DalamudPlugins/main/pluginmaster.json

停用 FramePerfectCN、Frame Perfect 和 XivDlssFix 后安装 SodiumXIV。使用 `/sodium` 打开设置，也支持旧命令 `/fpcn`。旧开发版配置和 DLSS 备份保存在原目录，请在旧版中完成需要的恢复操作。

## 使用

- 超分页调整渲染比例、锐化与低延迟。修改后点击应用。
- 补帧与 Flip 可分别开启。建议使用无边框全屏，先试用 15 秒。XeFG 需要 Flip。输入 `/sodium off` 停止插件输出。
- 自动模式在非 RTX 设备使用 XeSS，在默认设置和有效输入下会尝试启动 FSR FG。补帧仍属实验功能，可能出现卡顿、画面异常或不兼容。
- 运行库页会查询官方 GitHub 发布。安装或恢复 DLSS 会改写游戏目录的 nvngx_dlss.dll，需重启游戏。卸载插件不会自动恢复该文件。其他运行库存放在插件配置目录。
- 已在国服开发环境测试部分功能。其他客户端版本、显卡和显示模式的兼容性尚待验证。

## 构建

在 Windows x64 使用 .NET 10、Dalamud API 15、Visual Studio C++ Build Tools 和 PowerShell 7。进入 Dev 目录，依次运行 Xe/Prepare.ps1、FsrCheck/Test-Fsr.ps1、FsrCheck/BuildBridge.cmd 和 Pack.ps1。按本机环境调整脚本中的代理和 SDK 路径。运行 FlipTest/TestSwitches.ps1 检查打包产物。

## 来源

本项目由 FirstMelody 维护，基于 Lucas 的 [Frame Perfect](https://github.com/ldallacqua/FramePerfect/tree/5e412fb) 分叉开发。保留上游贡献记录。AMD 和 Intel 运行库分别附带 AMD-LICENSE.md 和 LICENSE.txt。原生桥接测试说明及 SDK 来源见 Dev/FsrCheck/README.md。

