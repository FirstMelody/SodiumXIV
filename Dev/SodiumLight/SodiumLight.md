# SodiumLight DX11 测试版

这是 SodiumXIV 的可选构建。它采用 ReShade 6.8.0 的 DX11、Generic Depth、附加组件和 FX 执行代码，去掉了独立菜单和输入拦截。专用宿主只从磁盘自动加载 Lightwarden.addon64 和指定的 11 个 FX 文件。保留卫月及 SodiumXIV 的回调接口。许可详见 SodiumLight-Notices.txt。

## 使用

1. 将整个插件包解压到独立的卫月开发插件目录，选择其中的 SodiumXIV.dll。请勿同时加载两个版本的 SodiumXIV，也不要把插件包解压进游戏目录。
2. 输入 /sodium lw。已有 ReShade 的环境沿用原有安装。只有未检测到现有代理或配置冲突时，才会显示安装 SodiumLight 的选项。
3. 确认后，插件从作者仓库下载并校验 Lightwarden 1.208.4。选择专用宿主时会在游戏目录新增 dxgi.dll、SodiumLightApi.dll、SodiumLight.ini、SodiumLightPreset.ini 和许可声明。不要同时安装其他 DXGI 代理。
4. 完整退出并重新启动游戏。卫月的 ReShade 处理选 reshade_overlay。启用 Lightwarden，用 /lightwarden 加载作者预设，在 /sodium lw 查看 UI 前特效状态。超分、补帧交给 SodiumXIV，使用 SDR。
5. 首次编译可能暂时卡顿。若有异常，保留游戏目录的 SodiumLight.log，并记录所用补帧引擎、UI 分离设置、分辨率和触发场景。

## 与 ReShade 共存

启动时已加载外部 ReShade，或游戏目录存在 d3d11.dll、ReShade64.dll、GShade64.dll、dinput8.dll、d3d9.dll 等潜在代理时，SodiumLight 仅转发 DXGI。此时不会启动自己的特效实例。若外部代理没有实际加载，特效会保持关闭。仅有 ReShade.ini 不会触发原生让位。若另一个安装器覆盖了同名 dxgi.dll，下一次启动只会加载覆盖后的文件。

宿主选择在首次创建图形设备或工厂时确定。游戏运行中再加载另一个宿主可能失败，换宿主需要重启。插件安装界面和诊断包会标明实际加载的宿主和让位原因。若出现完整版提示，请使用支持 Full Add-On Support 的 ReShade。

旧测试版的 dxgi.dll 不含让位逻辑。更新卫月插件不会替换已有代理。升级前按下文备份旧版专用宿主文件，确认游戏可以正常启动，再从 /sodium lw 安装新版。已有外部 ReShade 时可直接使用原版。

## 停用与恢复

专用宿主随游戏启动。停用卫月插件不会卸载已经加载的渲染组件。请先关闭游戏，检查游戏目录 dxgi.dll 属性中的产品名称。仅在产品名为 SodiumLight 时，将该文件连同 SodiumLightApi.dll、SodiumLight.ini、SodiumLightPreset.ini、SodiumLight-Notices.txt 和 SodiumLight.log 移至单独的备份文件夹。保留原版 Lightwarden 和其他用户文件。如需恢复，确认游戏已关闭且没有其他代理后将备份放回原位。若产品名不符，请保留文件。

## 构建与验证

使用 PowerShell 7 执行 Dev/Pack.ps1 -WithSodiumLight。需要常规打包环境以及 Git、Python 3.9+、MSVC、Visual Studio CMake、Ninja 和 Windows SDK 的 fxc。首次构建会在 Dev/obj 下获取锁定的上游源码及子模块。普通构建不包含专用宿主。

将环境变量 LW_FIXTURES 设为包含原版 Lightwarden-1.208.4.zip、latest.zip 和 ReShade.fxh 的目录。运行 Dev/SodiumLight/smoke.cmd repeat 在独立进程重建设备三次，再运行 dotnet run --project tests/CoreTests.csproj -c Release -p:WithSodiumLight=true 检查安装和冲突处理。额外设置 LW_RESHADE_DLL 指向可信的原版 ReShade 6.8.0 64 位完整附加组件 DLL，可验证双代理启动和原版接管。合成测试不覆盖游戏场景识别、视觉效果或真实输入延迟。
