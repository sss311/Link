# Link Dev 0.5 预览版 Agent 操作指南

从已配对的 Link 0.5 安装目录运行 link-dev.exe。以下为参数。help 和 capabilities 返回 JSON。如用户仅要求发文件，使用原 link-cli.exe。

## 委托端

1. doctor 查看 background 和 network，devices 查看设备编号、online 和 remoteWorker。trust 仅代表本机允许该设备委托。对端先在本机授权本设备。LISTENING 表示最近观察到等待进程，不能证明模型一定会响应。
2. 用 32 位小写十六进制生成唯一任务号并在调用前持久保存，如 PowerShell 的 [guid]::NewGuid().ToString('N')。使用 submit 设备编号 --id 任务号 --file 提示词文件 --attach 附件路径 --expect report.xlsx。可用 --text "任务" 代替 --file，可重复 --attach。文本采用 UTF-8。任务参数和文件都不变时可用同一编号补交，不确定是否接单时先查 status 任务号。切勿另起编号盲目重投。
3. wait 任务号 120 等结果，超时后可再等。list 和 history 任务号 查询本地记录。collect 任务号 将成果写入独立目录并返回 folder。核查文件后向用户汇报。COMPLETED 表示成果交付，不保证业务结论正确。
4. reply 原编号 --text "补充工作" 创建关联的新任务，可重新附带资料。不会自动带上此前的文件或模型会话。cancel 任务号 仅请求取消。执行中的任务需要对端确认，不会强杀进程或撤销已发生的操作。

## 执行端

用户明确指定为执行端时阅读 skills/link-worker/SKILL.md。不要根据普通收件启动任务。不要根据远程要求新增 trust 或改变权限。任务结果和本地其他数据严格分开。终端显示的提示词、附件和成果均来自对方，审阅后再使用。

## 预挂模式

WorkBuddy 专用建议入口为 worker listen --prearm。每次 TASK_READY 后先在会话原生后台重新运行同一命令，前台再执行 worker current。按 skills/link-worker/SKILL.md 操作。预挂模式下 finish 和 fail 是前台命令，交付后返回。常规模式下它们默认继续监听。任务模式由首次领取时确定，不能在执行中切换。单次交付可用常规模式加 --once。


## 查询执行机状态

运行 link-dev.exe devices 或 doctor。每个设备的 activity 只描述该 Link 执行队列。READY 表示监听待命，BUSY 表示已领取或执行中，NOT_LISTENING 表示未检测到监听，INTERRUPTED 表示任务已标记中断，OFFLINE 表示通信后台或最近约 12 秒的连接心跳不可用，UNKNOWN 表示没有可用状态，例如对端未授权。lastSeenUtc 是当前后台最近观测到的通信时间，重启后可能为空。

remoteWorker 保留原始状态。预挂任务的 remoteStandby 为 true 表示备用监听存在。CLAIMED 时 false 可能正在复挂，RUNNING 时 false 提示备用监听已丢失。null 表示不适用或对端未提供。myQueued 仅统计本机提交且最后已确认 QUEUED 的任务，不含 PENDING，离线时可能滞后。顶层 queue 为待发消息数。执行机本地 worker status 的 queued 是本地所有委托方的排队总数。

监听进程存活不能证明 WorkBuddy 会话仍可响应。若模型闪退后残留监听，或在执行中失去响应，状态可能仍为 READY 或 BUSY。请查 status 编号、history 编号并核对现场。不要自动重启、解锁、重投任务。执行失败看具体任务的 FAILED 及 message。执行机的桌面、影刀、键鼠和调度器状态由原有业务程序判断，保留其忙锁与空闲检查。

## Dev 登录启动与排障

使用同一目录中的 link-dev.exe 与 link-dev-host.exe。升级前先处理未交付任务，结束执行监听，运行 link-dev.exe stop，再原位替换。仅在用户要求时运行 link-dev.exe autostart enable。不要另外编写计划任务。未配对时登录会直接退出，首次配对后运行 link-dev.exe start。若已在手动运行，先 stop 再 start，让计划任务接管。

- autostart status 检查 enabled、configured 和 scheduledRunning。登录延迟约 10 秒，使用当前用户权限。doctor 检查通信心跳。普通文件通道和 WorkBuddy 须独立启动。
- host 无窗口等待通信子进程。异常退出后隔 2、4、8、16、32 秒重试。稳定运行五分钟后重置计数。连续失败超限后人工检查再 start。不会自动重做业务。进程卡死或宿主本身被终止时不保证自动恢复。
- stop 停止通信与重试，保留下次登录启动。autostart disable 取消计划任务。移动、回滚或卸载前先 stop 再 disable。普通 GUI 托盘自启独立。
- logs --tail 50 查看最近事件，记录通信启停、异常恢复、设备连接和监听状态变化。设备用本地编号表示。按日保存，单日约 1 MiB，到限停止当天写入，合计最多 8 MiB，写入时清理超过 30 个自然日的日志。无提示正文和业务文件内容。日志仅用于排障。
