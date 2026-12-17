# Link Setup 0.6.1

## 人工安装

双击对应安装器。核对目录、版本、配对数和待办计数。多个候选须明确选择。旧便携版不在列表中时，浏览到包含 link-cli.exe 的原目录，不要改名。新装选独立空目录。保持原 Windows 账户和路径，升级前备份程序、收件箱和本用户 LinkDesk-v03 下的对应数据。

请先让待发和分块传输完成，结清委托任务，结束执行监听、停止 Dev 通信，退出托盘程序或 CLI 文件后台。安装器不会强制结束用户程序。安装完成后从原目录启动，核对公开码、设备列表和授权，再恢复服务。Dev 登录任务由 link-dev.exe autostart enable 显式启用。卸载可从 Windows 当前用户的应用列表或安装目录中的 Link-Maintenance.exe 进入。旧 NSIS 卸载器如匹配历史标记会改名为 .disabled 保留。

## 供 Agent 调用

在 PowerShell 中用管道接收 JSON，使 Windows 等待图形程序结束。以下按目的分别调用，替换示例路径。不要批量执行。

~~~powershell
# 只读检测，/Scan 可额外查找一个父目录及其名称含 Link 的直接子目录
& .\Link-Setup-0.6.1-preview.exe /Detect /Json /Scan "D:\Software" | ConvertFrom-Json

# 精确指定某个便携目录核查
& .\Link-Dev-Setup-0.6.1-preview.exe /Detect /Dir "D:\Tools\LinkDesk" | ConvertFrom-Json

# 同版原位升级，目录不存在会拒绝
& .\Link-Setup-0.6.1-preview.exe /S /Upgrade /Dir "D:\Tools\LinkDesk" | ConvertFrom-Json

# 用户明确要求切换时，使用目标版本安装器
& .\Link-Dev-Setup-0.6.1-preview.exe /S /Upgrade /Switch /Dir "D:\Tools\LinkDesk" | ConvertFrom-Json

# 在空目录静默新装
& .\Link-Setup-0.6.1-preview.exe /S /Dir "D:\Tools\LinkDesk" | ConvertFrom-Json
~~~

退出码 0 为成功，1 为取消，2 为拒绝或出错。没有 /Dir 时，静默升级要求唯一候选。优先核对 instances 中的 path、confirmed、edition、identity、running、pending、partial、jobs、outgoing 和 issue。unmatchedProfiles 只统计没有找到程序路径的身份目录，不代表已装设备数。/Portable 供独立便携环境使用，跳过 Windows 安装登记，不要用它更新已登记的安装。静默卸载使用安装器 /S /Uninstall /Dir 原目录。

## 检测与安全边界

检查当前用户的旧安装记录、卸载记录、登录启动项、运行进程、LinkDev 计划任务、桌面和开始菜单的 Link 快捷方式、常见软件目录及固定盘根目录的 Link、LinkDesk。不会全盘查找。旧版身份目录是原路径的摘要，不能反推出任意便携路径。不可读、非标准或自编译的程序可能需要手工定位或另行核验。只按已收录的发行哈希认定版本，不调用候选目录的旧程序。

同版 Dev 更新保留授权。降级或卸载会撤销任务授权并移除匹配的 Dev 登录任务。升回 Dev 不会恢复旧授权。保留本机身份、历史及收件，不跨机复制私钥。覆盖前检查运行状态、待发与未收全文件、任务账本和文件清单。未识别的冲突文件需先备份和核对。

捕获到写入异常时恢复已替换文件、安装记录和受影响的任务设置，SQLite 授权变更在事务内完成。未承诺断电或强杀安装器后自动恢复。发现 .link-update- 开头的残留目录会停止，请保留现场备份。
