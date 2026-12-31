# SodiumLight DX11

SodiumLight 是 SodiumXIV 内置的可选光照组件。它采用 ReShade 6.8.0 的 DX11、Generic Depth、附加组件和 FX 执行代码，去掉了独立菜单和输入拦截。专用宿主只从磁盘自动加载 Lightwarden.addon64、SodiumLightControl.addon64 和指定的 11 个 FX 文件。保留卫月及 SodiumXIV 的回调接口。许可详见 SodiumLight-Notices.txt。

## 使用

1. 通过卫月安装或更新 SodiumXIV。未选择 Lightwarden 时，插件不会往游戏目录安装光照组件。
2. 输入 /sodium lw。已有 ReShade 的环境沿用原有安装。只有未检测到现有代理或配置冲突时，才会显示安装 SodiumLight 的选项。
3. 确认后，插件按运行库清单下载并校验配套的 Lightwarden 渲染包，安装 SodiumLightControl.addon64。内置模式不需要额外安装 Lightwarden 卫月插件。原版渲染文件已就绪时可选择“补齐内置控制组件”。选择专用宿主时会在游戏目录新增 dxgi.dll、SodiumLightApi.dll、SodiumLight.ini、SodiumLightPreset.ini 和许可声明。不要同时安装其他 DXGI 代理。
4. 完整退出并重新启动游戏。卫月的 ReShade 处理选 reshade_overlay。用 /sodium lw 打开内置光照。若已在卫月中启用原版 Lightwarden，请先停用它，内置调节会自动让位。超分、补帧交给 SodiumXIV，使用 SDR。
5. 首次编译可能暂时卡顿。若有异常，保留游戏目录的 SodiumLight.log，并记录所用补帧引擎、UI 分离设置、分辨率和触发场景。

## 内置控制

未安装的用户首次打开面板时可选择 Lightwarden，忽略后不再提示。默认不勾选。也可以在「运行库与状态」中补装。安装后显示独立的 Lightwarden 标签页。输入 /sodium lw 可直接打开对应页面。原版卫月插件运行时优先由原版接管。多开时暂停内置控制。

内置中文面板基于 Lightwarden 2.2.3。超分和补帧统一在 SodiumXIV 设置。若独立版 Lightwarden 开启补帧，SodiumXIV 会关闭自身补帧并提示。关掉独立版补帧后，可在 SodiumXIV 重新开启。

首次接入时将原版设置和 .lwpreset 文件复制到 SodiumXIV 配置目录下的 Lightwarden 子目录，导入时关闭原版 HDR 接管。原版设置不再随内置控制更新。专用宿主的后期独立保存到游戏目录的 SodiumLightPreset.ini。关闭总开关或对比游戏原画时暂停专用宿主的全部后期绘制，保留预设勾选和参数。游戏版本自检失败的功能会受限。部分动态提示保留英文。

外部 ReShade 完整附加组件版配合新版控制组件也可使用中文面板。已识别的旧版控制组件会在退出游戏后自动更新，下次启动生效。仅重载或更新插件不会替换游戏中已加载的控制组件。

DLSS 超分时，新版控制组件会自动对齐外部 ReShade 的场景深度，保留已有的手动缩放和偏移设置。支持自行声明深度纹理的滤镜（如 iMMERSE MXAO）和 ReShade 的清除前深度备份。

外部模式默认叠加。可选「仅 LW」「仅用户滤镜」「叠加」。切换只影响当前绘制，保留预设勾选。关闭 LW 时保留用户滤镜。手动编辑后期或载入预设时遵循 ReShade 的保存设置。重复提示按效果名称估计。面板打开时采样 DX11 后期 GPU 时间，不含 LW 场景渲染。一个效果批次最多计时 64 项。

中文控制程序集的对应源码和许可随 Light 包提供，见 SodiumLightPanel-source.zip。构建时通过 tools/SodiumLightPanel/build.py 获取固定提交，或将 LW_SOURCE 指向已有上游仓库。运行 dotnet run --project tests/LightPanel -c Release -- Dev/bin/Release/SodiumXIV-Light/SodiumXIV.dll 可检查分组翻译和预设迁移。

## 与 ReShade 共存

启动时已加载外部 ReShade，或游戏目录存在 d3d11.dll、ReShade64.dll、GShade64.dll、dinput8.dll、d3d9.dll 等潜在代理时，SodiumLight 仅转发 DXGI。此时不会启动自己的特效实例。若外部代理没有实际加载，特效会保持关闭。仅有 ReShade.ini 不会触发原生让位。若另一个安装器覆盖了同名 dxgi.dll，下一次启动只会加载覆盖后的文件。

宿主选择在首次创建图形设备或工厂时确定。游戏运行中再加载另一个宿主可能失败，换宿主需要重启。插件安装界面和诊断包会标明实际加载的宿主和让位原因。若出现完整版提示，请使用支持 Full Add-On Support 的 ReShade。

旧测试版的 dxgi.dll 不含让位逻辑。更新卫月插件不会替换已有代理。升级前按下文备份旧版专用宿主文件，确认游戏可以正常启动，再从 /sodium lw 安装新版。已有外部 ReShade 时可直接使用原版。

## 停用与恢复

在「运行库与状态」的光照组件中可接管已有文件。旧版专用宿主请先选择「迁移旧版 SodiumLight」。卸载前点击「卸载并解除管理」并确认，再完整退出游戏。助手会撤销有记录的改动，保留玩家已有或修改过的文件。已由插件停用的 RenoDX 会一并恢复。仅需暂时关闭时，在光照页关闭总开关即可。

如需移除内置控制组件，请先在面板关闭内置光照，退出游戏后将 SodiumLightControl.addon64 移出游戏目录。专用宿主随游戏启动。停用卫月插件不会卸载已经加载的渲染组件。请先关闭游戏，检查游戏目录 dxgi.dll 属性中的产品名称。仅在产品名为 SodiumLight 时，将该文件连同 SodiumLightApi.dll、SodiumLight.ini、SodiumLightPreset.ini、SodiumLight-Notices.txt 和 SodiumLight.log 移至单独的备份文件夹。保留原版 Lightwarden 和其他用户文件。如需恢复，确认游戏已关闭且没有其他代理后将备份放回原位。若产品名不符，请保留文件。

## 构建与验证

使用 PowerShell 7 执行 Dev/Pack.ps1 -WithSodiumLight。需要常规打包环境以及 Git、Python 3.9+、MSVC、Visual Studio CMake、Ninja 和 Windows SDK 的 fxc。首次构建会在 Dev/obj 下获取锁定的上游源码。普通构建只使用其 SDK 头文件编译控制组件，不包含专用宿主。Light 包另需构建宿主依赖的子模块。

构建控制组件后，设置下文的 LW_RESHADE_DLL 和 LW_FIXTURES，运行 Dev/SodiumLight/smoke.cmd depth 可在独立 DX11 窗口复测深度错位与校正。此项只需 ReShade.fxh 和外部 ReShade DLL。额外设置 LW_IMMERSE 指向 iMMERSE 仓库目录时，会用真实 MXAO 复测。

将环境变量 LW_FIXTURES 设为包含与 runtimes.json 版本一致的原版 Lightwarden 渲染包、latest.zip 和 ReShade.fxh 的目录。运行 Dev/SodiumLight/smoke.cmd repeat 在独立进程重建设备三次，再运行 dotnet run --project tests/CoreTests.csproj -c Release -p:WithSodiumLight=true 检查安装和冲突处理。额外设置 LW_RESHADE_DLL 指向可信的原版 ReShade 6.8.0 64 位完整附加组件 DLL，可验证双代理启动和原版接管。合成测试不覆盖游戏场景识别、视觉效果或真实输入延迟。
