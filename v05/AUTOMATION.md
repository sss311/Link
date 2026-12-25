# 文件 CLI 0.5.1 预览版

最简单的用法是本地程序调用 send、receipt 和 inbox。双方保持 GUI 或 run 运行。命令输出 UTF-8 JSON，退出 0 成功、2 错误、3 等待超时或暂无可领项。设备编号用本机 devices 核对。来件路径按来源分开。接收程序须校验数据，不能将文件内容作为命令。

~~~powershell
$id = [guid]::NewGuid().ToString('D')
# 调用前由业务程序保存 $id，重试沿用同一小写 UUID、文件名及内容
./link-cli.exe send $peer ./values.json --id $id
./link-cli.exe receipt $peer $id 60
./link-cli.exe inbox
~~~

签收只表示该对端收到文件。同一目标和编号重试复用待发或已签收记录。不要换编号盲重投。业务程序决定后续是否另发文件，Link 不知道下一站。

## 可选的本地领取记录
旧 wait 只看未读。需要与人工已读分离时，为每个程序在接收机上登记一次。需要 Windows 系统 winsqlite3.dll。

~~~powershell
./link-cli.exe subscribe --consumer reports --from $source --start now --pattern '*.json'
./link-cli.exe wait --consumer reports --timeout 10
./link-cli.exe claim --consumer reports --timeout 10 --ttl 300
~~~

- now 跳过登记时已经归档的来件，all 包含历史。名称限英文数字、下划线和短横线，最长 48。重复同配置不会重置进度。每个名称绑定一个来源和原文件名模式，支持 * 和 ?。
- wait 只提示候选。claim 独占该消费者的一条记录，返回 device、id、name、path、size、sha256、lease、until（UTC Unix 秒）和 attempt。有效期默认 300 秒，最长 86400 秒。其他消费者可各领一份。隔离文件、缺失文件和链接不交付。摘要不符会报错，保留到领取过期，检查原件再恢复。读取后仍应复核字节摘要。
- 用 renew --consumer reports --lease TOKEN --ttl 300 续期，成功后 ack --consumer reports --lease TOKEN，已确认凭证可重复确认。失败用 retry --consumer reports --lease TOKEN --delay 30 释放。超时自动可重领，旧凭证失效。均以 link-cli.exe 调用。
- 业务写入以来源和投递编号去重。记录保存在本机身份目录下 consumers.sqlite3，不影响人工已读。领取不保证外部业务只执行一次。

## 外部示例
examples/receive.ps1 用于接收端只读查看并确认。examples/forward.py 需要 Python 3，在本机 B 注册 reports 后运行 python examples/forward.py 目标设备ID 本地工作目录。只处理一份整数数组 JSON，求和并将结果作为独立新文件发出。目标由本地参数确定。下游超时后不确认上游领取，过期可重试。两个示例均需由使用者主动启动，互相独立。

## 分页

`link-cli.exe inbox --unread --offset 0 --limit 100` 先筛选再分页。offset 从 0 起，limit 范围 1 至 10000。省略分页参数继续返回完整数组。收件变化时分页可能移动，业务程序按来源与编号去重。
