# 给首次接手的 Agent

目标是让这台电脑与用户指定的另一台电脑配对并通过一项无敏感数据的验收。遵循用户明确给出的用途。只要求普通文件收发时跳过 Dev 和任务授权。没有说本机角色时先问用户。不要把验收记录中的 A、B、地址或设备编号当成当前配置。

## 1. 先确认环境

- Windows x64，.NET Framework 4.7.2 以上，Dev 需要系统 winsqlite3.dll，GUI 需要 WebView2。CLI 自身无需另装 Python。程序未签名，请核实来源。从新目录启动前可用 Get-FileHash 与 SHA256.txt 对照。
- 在本地固定可写的独立目录整包解压，如 D:\Tools\Link，或当前用户的 %LOCALAPPDATA%\Programs\LinkDesk。不要用临时、共享或业务项目目录。已有 Link 0.3 时先检查原路径和配对，保留原身份，先按 docs/Link-0.4.md 备份并原位升级。不要覆盖已有配置或其他项目 AGENTS.md。
- 以下 PowerShell 命令都在实际安装目录执行。确认 link-cli.exe 和 link-dev.exe 同级。Link-体验.exe 是离线演示。用 Get-NetIPConfiguration 确认与对方同网段的物理网卡，填写本机实际 IPv4 到 $ip。多个候选无法判断时再询问。不要使用 VPN、虚拟网卡或示例地址。
- 在选定固定目录执行 .\link-cli.exe status，若 code 已有值就沿用，并核对 peers。已配对的设备不要重复添加或重新初始化。不同 Windows 用户和不同目录会生成不同身份。

## 2. 两台新设备的推荐顺序

网络监听方和任务执行方是独立概念。新装时默认委托端监听，执行端主动连接。若现有部署已反过来则沿用原网络角色。两组之间逐对建联。比如 A、B 都监听，C、D、E 都主动连接，每台执行机分别配对 A 和 B，用不同备注，再逐一核对和授权。共五个公开码、六对连接。相同网络角色之间不会直接互联。一个身份只用一种地址模式。每台执行机只开一个执行会话，所有来源共用一条串行队列。Agent 复用会话时可能记住上一项数据，只允许相互信任的委托方共用执行机。新增配对前先让执行会话空闲，结束旧监听，配对后重启通信进程和执行监听。

1. 委托端先执行 .\link-cli.exe init listen $ip dynamic 。把返回的 code 原样单独一行给用户转交。没有对方公开码时停在这一步。不要编造设备身份。
2. 执行端把经用户核对的委托端完整公开码放入 $code，执行 .\link-cli.exe pair $code "委托机" $ip 。未初始化时会自动选择互补角色。将返回的本机 code 原样交给用户转回委托端。device 是本机看到的对方编号。
3. 委托端把执行端回传的公开码放入 $code，执行 .\link-cli.exe pair $code "执行机" $ip 。双方用 .\link-cli.exe devices 核对 peers，记录本机返回的对方 id。设备备注可自定。只转交公开码，不传私钥和身份目录。

## 3. 分别启动所需通道

- 普通文件收发时，双方运行 Link.exe 或保持 link-cli.exe run 在前台运行，二选一。配对变更后重启原程序。文件通道用 TCP 53471。
- Dev 委托时，双方执行 .\link-dev.exe start 及 .\link-dev.exe doctor 。已在运行但配对有变时先 stop 再 start。任务通道用 TCP 53473，不依赖 GUI 常驻。用 .\link-dev.exe devices 查看对方 online。后台运行不等于对端在线。
- 程序不会改防火墙。若被拦截，先说明监听端本机实际网卡、地址、对端来源地址、具体 EXE 和所需 TCP 端口，得到授权后才按最小范围处理。不要关闭防火墙或开放公网。不要变更已有 VPN、代理或网卡设置。

## 4. 授权与验收

- 仅执行端在本机用户明确同意后，用本机 devices 返回并经核对的委托端 id 赋值给 $peer，执行 .\link-dev.exe trust $peer 。不要双向默认授权。任务可使用 Agent 原有本地权限，Dev 不提供项目沙箱。停止授权用 revoke $peer。
- 执行端阅读 skills/link-worker/SKILL.md。先查 worker status，已有任务先核对现场。空闲时使用 Agent 原生后台直接运行 .\link-dev.exe worker listen。WorkBuddy 改用 worker listen --prearm，每次 TASK_READY 先复挂再运行 worker current。挂起后结束当前回复。没有退出唤醒机制时报告限制。不要用普通分离进程代替会话唤醒。
- 委托端确认 remoteWorker 为 LISTENING 后，执行下列测试。将 $peer 设为本机看到的执行端 id，保存 $id 以便补收。
~~~powershell
$id=[guid]::NewGuid().ToString('N')
$id
.\link-dev.exe submit $peer --id $id --text "仅计算 37 加 46，写入 output 下的 answer.txt，在 summary 写简短结论，然后按执行端规范交付。" --expect answer.txt
.\link-dev.exe wait $id 120
.\link-dev.exe collect $id
~~~
- 检查 collect 返回目录下的 answer.txt 内容为 83，并确认执行端恢复监听。超时按原编号 status 或 wait，避免重复投递。普通文件通道如也需验收，用 link-cli.exe send 发送无敏感文本，并以 receipt 和对端核对为准。
- 向用户报告安装目录、角色、配对与授权范围、实际测试结果和未通过项。后续使用见 docs/Agent-CLI.md。Dev 不会自动开机启动。不得把当前用户以外的授权或旧测试记录视为新机验收成功。
