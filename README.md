# Link 0.4 + Dev 0.3.1 preview

Windows x64 局域网文件收发和可选的 Agent 任务队列。支持逐台配对授权、多对多通信、每个执行端串行接单。请仅在相互信任的设备间使用。执行端沿用本机用户权限，没有独立沙箱。

## 从源码构建

使用 PowerShell 7、.NET Framework 4.8 和 WebView2 Runtime。从 Microsoft.Web.WebView2 1.0.3405.78 的 NuGet 包取 lib/net462 下的 Microsoft.Web.WebView2.Core.dll、Microsoft.Web.WebView2.WinForms.dll 以及 build/native/x64/WebView2Loader.dll 放到 v04。保留第三方许可及通知文件。

~~~powershell
./v04/build.ps1
./Dev03/build.ps1
./Dev03/portable.ps1
~~~

使用说明见 [文件收发](v04/使用说明.md)、[任务通道](Dev03/使用说明.md) 和 [首次接入](Dev03/FirstRun.md)。示例均为模拟数据。测试方法见 [验收记录](Dev03/验收记录.md)。
