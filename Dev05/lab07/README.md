# 多会话实验

本目录仅用于验证 [执行器设计](../CODEX.md)。实验构建同时定义 TEST 和 LAB07，使用单独的 Profile、测试身份和 TCP 53627。不要复制到正式安装目录。需要 Windows、PowerShell 7 和 Python 3.11+，先在仓库根目录执行以下命令。

~~~powershell
./Dev05/build.ps1 -Lab07
python -B ./Dev05/lab07/check.py
~~~

回环测试使用两个临时节点、真实 Dev 通信、独立的预挂监听进程以及单独持有本地文件锁的子进程。测试脚本代写 WorkBuddy 总结，使用确定性函数代替模型，不需要登录。测试期间请勿同时运行其他占用同一测试地址和端口的节点。

## 使用真实 CLI 的双机实验

两台机器分别将 obj/lab07.exe 复制到各自全新的本地目录并命名为 link-dev.exe。以下命令在对应目录执行。A 是执行机，B 是委托端。身份初始化后交换公开配对码，私钥留在各自本机。请使用能正常加载用户配置文件的 Windows 账户。

~~~text
A  link-dev.exe fixture listen <A本机地址>
B  link-dev.exe fixture dial <B本机地址>
A  link-dev.exe fixture pair <B码> Btest
B  link-dev.exe fixture pair <A码> Atest
A  link-dev.exe trust Btest
A  link-dev.exe codex allow Btest
~~~

各开一个终端运行 link-dev.exe run 600。A 在仓库根目录用已登录的本机 CLI 执行以下命令，会产生模型用量。实验按四项任务结束。可另开终端用 link-dev.exe codex status 查看队列。旧版 worker status 仅反映 WorkBuddy。

~~~text
python -B Dev05/lab07/pilot.py <实验目录/link-dev.exe> <本地codex.exe路径> --count 4
~~~

B 依次发出以下请求。最后对每个编号分别执行 link-dev.exe wait <编号> 300，核对 COMPLETED 和 message。A 输出本机单调时钟的起止秒数和线程 ID 的摘要。两个会话的执行区间应重叠，每个会话的两条记录应先后执行、摘要相同，不同会话摘要应不同。

~~~text
link-dev.exe submit Atest --worker codex --session blue --text "remember BLUE7729"
link-dev.exe submit Atest --worker codex --session amber --text "remember AMBER8423"
link-dev.exe reply <blue任务编号> --text recall
link-dev.exe reply <amber任务编号> --text recall
~~~

## 限制

- 默认提交仍走 WorkBuddy。Codex 只接受固定记忆题，既不接收附件也不接收远端工作路径、命令或线程 ID。首次省略会话名时使用任务编号。按设备、配对授权版本和区分大小写的会话名映射到本地线程。执行机使用只读 CLI 和独立工作目录。模型会话仍由本机 CLI 保存。
- 每个实验接收端最多同时领取三项。外部程序可通过 pilot.acquire(接收端所在目录, 资源名) 参与本地互斥，drain 的 resources 参数由本机配置，将设备编号加冒号和会话名映射到同一资源名。未指定时按设备和会话单独加锁。协作锁无法检测未参与协议的程序。共享目录只用于实验协调。
- 本地 SQLite 事务只用于领取和交付等短操作。CLI 异常保留 INTERRUPTED，调度进程崩溃可能留下 RUNNING。两者均保守占槽，需人工核对。运行中取消不会强杀 CLI，交付时检查取消。未实现自动租约回收、限流退避、通用任务授权、桌面互斥或多项目管理。实验完成后停止调度，在 A 执行 link-dev.exe revoke Btest，待限时进程退出后按需清理实验目录。

## 2026-12-25 验证记录

两台 Windows 机器使用独立身份和 Link Dev 实验通道。B 预先排入两条记忆题和两条跟进，A 运行 Codex CLI 0.180.0。B 用 wait 逐项检查，四次退出码均为 0。下表按 A 的首次启动时刻归零，计时包括 CLI 启动和退出。

| 会话 | 首次调用（秒） | 恢复调用（秒） | 两次回传 | 线程核对 |
|---|---:|---:|---|---|
| blue | 0.00–56.07 | 56.45–71.70 | BLUE7729 | 两次一致 |
| amber | 2.03–51.66 | 52.20–80.00 | AMBER8423 | 两次一致，与 blue 不同 |

首次调用重叠约 49.63 秒，恢复调用重叠约 15.25 秒。B 收到第四条结果立即退出时，A 有一条 DELIVERING。B 使用同一测试身份重连，未重发任务，A 四条均为 COMPLETED、待发队列为零。复测时请留出回执时间。实验后已撤销 A 端临时授权。

本机回环另测了锁住队首资源后其他会话继续、并行领取上限、排队取消和 WorkBuddy 预挂流程。没有让 WorkBuddy 模型和 Codex 同时操作桌面，也没有模拟真实共享盘挂死。双机实验使用首次构建，后续修复了首次并发创建 label.txt 时的冲突，并在本机用八个并发查询和文件传输回归验证。
