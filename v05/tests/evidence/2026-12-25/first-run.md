# 首次压测输出摘录

2026-12-25 从会话中的进程输出和退出状态补存。首轮没有保存逐文件摘要和完整起止时间。普通版拒绝超限文件的错误消息在终端出现乱码，以下保留可读的进度和结果。两轮均在本机回环运行。

## 默认 512 MiB 限制，进程会话 1229，退出码 0

```text
stock limit, bidirectional batch
PASS 1 GiB rejected before queueing {'code': 'VALIDATION', 'error': '��ѡ�񱾵طǿ��ļ������ 512 MiB'}
queued [60, 12] bytes 139200708 seconds 3.05
progress [18, 6] 15.08
progress [36, 12] 30.15
progress [55, 12] 45.23
all receipts after 47.84 seconds
PASS IDs, actual sizes, SHA256, distinct paths, empty queues
```

## 临时 1 GiB 上限，进程会话 44442，退出码 0

```text
1 GiB experimental build
queued [1, 0] bytes 1073741824 seconds 22.37
progress [0, 0] 15.07
progress [0, 0] 30.14
progress [0, 0] 45.2
progress [0, 0] 60.26
all receipts after 67.69 seconds
PASS IDs, actual sizes, SHA256, distinct paths, empty queues
```
