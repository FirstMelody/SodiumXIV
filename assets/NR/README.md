# SodiumNR 独立桥接库

SodiumNR.dll 0.17.1.0 由 [SodiumNR v0.17.1](https://github.com/FirstMelody/SodiumNR/commit/7fc42745bfe282ed4cecda03a3475a66f7b8749c) 构建，使用同仓库的 standalone.rc 版本资源和 /Brepro。运行 standalone.cmd 构建，使用 tests/persistence.py 检查未调用 Stop 的跨进程保存。SHA-256 为 `8FA275F18DE48B7384981679C5173BC9AB8F469E0E41DF53717944F99B950BB1`。

这是可离线替换已知 0.16.2 旧桥接库的基线，仅包含桥接代码。安装包另附 SodiumNR-Notices.txt。模型文件由用户单独安装。

替换内置 DLL 时同步更新 NrInstaller.Shipped 的版本、大小和 SHA-256，并将 runtimes.json 的 FirstMelody/SodiumNR 条目更新到至少该版本。后续独立版可在 SodiumNR 仓库以 v主.次.修订 标签发布同名 DLL，运行库清单会跟踪正式版。
