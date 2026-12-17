# Link 0.5 · Dev 0.5.1 · Setup 0.6.1 预览版

Windows x64 局域网双向文件收发。普通版提供 GUI 和 CLI，外部程序可独立领取、确认和转发文件。Dev 版另含受信任设备的任务队列，每台执行端串行接单。执行端沿用本机用户权限，没有独立沙箱。

本次修复了长期监听无法领取新增设备任务的问题。配对后刷新文件和 Dev 通信后台，并由执行端单独授权。0.5.1 监听在领取时核对当前配对和授权，无需因新增委托设备而重新挂起。旧版升级时仍需停止旧进程并从原会话重新启动。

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

安装器生成在仓库根目录。历史发行文件仅保留校验清单。可选的 setup06/test.py 还需自行提供旧版 Link-Dev-Setup-0.6-preview.exe 和 Link-0.3-Dev-0.1-Portable.zip，测试会在当前用户下临时注册安装和登录任务。

[安装说明](setup06/README.md) · [文件收发](v05/使用说明.md) · [自动化](v05/AUTOMATION.md) · [任务通道](Dev05/使用说明.md) · [架构](ARCHITECTURE.md)
