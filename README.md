# Link 0.5.1 · Dev 0.5.2 · Setup 0.6.2 预览版

Windows x64 局域网双向文件收发。普通版提供 GUI 和 CLI，外部程序可独立领取、确认和转发文件。Dev 版另含受信任设备的任务队列，每台执行端串行接单。执行端沿用本机用户权限，没有独立沙箱。

本版修复异常续传误签收、历史记录损坏阻塞收件、同名归档冲突、大列表序列化和重新配对备注问题。单文件仍限 512 MiB。1 GiB 实验仅在临时测试构建上运行。详见[验收记录](v05/验收记录.md)和[压测日志](v05/tests/evidence/2026-12-25/)。

[Codex 接入设计草案](Dev05/CODEX.md) 说明现有 CLI 的能力、可选执行器和会话恢复方案。0.6.2 尚未内置自动调用 Codex 的功能。

## 从源码构建

使用 PowerShell 7、.NET Framework 4.8 和 WebView2 Runtime。从 Microsoft.Web.WebView2 1.0.3405.78 的 NuGet 包取 lib/net462 下的 Microsoft.Web.WebView2.Core.dll、Microsoft.Web.WebView2.WinForms.dll 和 build/native/x64/WebView2Loader.dll 放到 v05。保留第三方许可及通知文件。

~~~powershell
./v05/build.ps1 -Test
./Dev05/build.ps1 -Test
./v05/package.ps1
./setup06/build.ps1 -Test
python ./Dev05/multi.py
python ./v05/delivery_test.py
~~~

安装器生成在仓库根目录。历史发行文件仅保留校验清单。可选的 setup06/test.py 还需自行提供普通版和 Dev 的 0.6.1 安装器、旧版  Link-Dev-Setup-0.6-preview.exe 和 Link-0.3-Dev-0.1-Portable.zip，测试会在当前用户下临时注册安装和登录任务。

[安装说明](setup06/README.md) · [文件收发](v05/使用说明.md) · [自动化](v05/AUTOMATION.md) · [任务通道](Dev05/使用说明.md) · [架构](ARCHITECTURE.md)
