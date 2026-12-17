# SodiumLight DX11 测试版

这是 SodiumXIV 的可选构建。它采用 ReShade 6.8.0 的 DX11、Generic Depth、附加组件和 FX 执行代码，去掉了独立菜单和输入拦截。专用宿主只从磁盘自动加载 Lightwarden.addon64 和指定的 11 个 FX 文件。保留卫月及 SodiumXIV 的回调接口。许可详见 SodiumLight-Notices.txt。

## 使用

1. 将整个插件包解压到独立的卫月开发插件目录，选择其中的 SodiumXIV.dll。请勿同时加载两个版本的 SodiumXIV，也不要把插件包解压进游戏目录。
2. 输入 /sodium lw。已有 ReShade 的环境沿用原有安装。只有未检测到现有代理或配置冲突时，才会显示安装 SodiumLight 的选项。
3. 确认后，插件从作者仓库下载并校验 Lightwarden 1.208.4。选择专用宿主时会在游戏目录新增 dxgi.dll、SodiumLight.ini、SodiumLightPreset.ini 和许可声明。不要同时安装其他 DXGI 代理。
4. 完整退出并重新启动游戏。卫月的 ReShade 处理选 reshade_overlay。启用 Lightwarden，用 /lightwarden 加载作者预设，在 /sodium lw 查看 UI 前特效状态。超分、补帧交给 SodiumXIV，使用 SDR。
5. 首次编译可能暂时卡顿。若有异常，保留游戏目录的 SodiumLight.log，并记录所用补帧引擎、UI 分离设置、分辨率和触发场景。

## 停用与恢复

专用宿主随游戏启动。停用卫月插件不会卸载已经加载的渲染组件。请先关闭游戏，检查游戏目录 dxgi.dll 属性中的产品名称。仅在产品名为 SodiumLight 时，将该文件连同 SodiumLight.ini、SodiumLightPreset.ini、SodiumLight-Notices.txt 和 SodiumLight.log 移至单独的备份文件夹。保留原版 Lightwarden 和其他用户文件。如需恢复，确认游戏已关闭且没有其他代理后将备份放回原位。若产品名不符，请保留文件。

## 构建与验证

使用 PowerShell 7 执行 Dev/Pack.ps1 -WithSodiumLight。需要常规打包环境以及 Git、Python 3.9+、MSVC、Visual Studio CMake、Ninja 和 Windows SDK 的 fxc。首次构建会在 Dev/obj 下获取锁定的上游源码及子模块。普通构建不包含专用宿主。

将环境变量 LW_FIXTURES 设为包含原版 Lightwarden-1.208.4.zip、latest.zip 和 ReShade.fxh 的目录。运行 Dev/SodiumLight/smoke.cmd repeat 在独立进程重建设备三次，再运行 dotnet run --project tests/CoreTests.csproj -c Release -p:WithSodiumLight=true 检查安装和冲突处理。合成测试不覆盖游戏场景识别、视觉效果或真实输入延迟。
