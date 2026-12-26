# Windows 同步传输与配对层交付记录（draft-2）

日期：2026-11-11。分支：`codex/sync-transport-v1`。代码留在本地工作区，未提交、推送、合并、发布或安装。产品运行时没有引用新类库，未读写正式 `history.json`、设置、剪贴板或 UI。开始时已有的五个产品源码修改和一个未跟踪测试文件均保留。

## 文件清单

新增：

- `docs/sync-transport-v1.md`：附件规范全文，加上用户明确提供的 draft-2 修订；第 9 节向量不变。
- `src/ClipShelf.SyncTransport/ClipShelf.SyncTransport.csproj`：独立 .NET 8 Windows 类库；源码链接既有 v1 编解码、组帧、哈希和序列校验。
- `src/ClipShelf.SyncTransport/Identity.cs`：永久 UUID、当前用户 CNG 非导出 P-256 密钥、系统证书生成器、自签 DER 证书、SPKI SHA-256 指纹、配对数字。
- `src/ClipShelf.SyncTransport/Pairing.cs`：配对窗口、承诺/随机数揭示、消息顺序检查、双向确认、超时和失败计数。
- `src/ClipShelf.SyncTransport/TransportControl.cs`：在 v1 解码前截获 draft-2 控制帧，限制 4096 字节、版本、类型、规范 UUID 和 uint64。
- `src/ClipShelf.SyncTransport/StateStore.cs`：独占状态目录、落盘前分配序列、原子替换、配对列表、收发水位、有界队列、入站最小元数据、序列下限。
- `src/ClipShelf.SyncTransport/TransportNode.cs`：TCP、双向 TLS、ALPN、指纹固定、Hello 绑定、ACK、补发、实时发送、同时连接裁决和指数退避。
- `tools/SyncTransportCli/SyncTransportCli.csproj`、`Program.cs`：独立终端互通工具。
- `tests/SyncTransport.Tests/SyncTransport.Tests.csproj`、`Program.cs`、`CliSmoke.cs`：无第三方测试包的可执行自动测试，失败以非零退出码退出。
- 本交付记录。

修改：

- `tools/SyncProtocolContract/SequenceState.cs`：只增加最小元数据记录及持久化检查点恢复构造函数，供传输层恢复连续水位、合并 floor 以上后缀；原有无参构造和 `Accept` 规则不变。

没有修改 `docs/sync-protocol-v1.md`、Schema、fixtures、manifest 或旧 `sync-security` 契约。

## 实现与状态边界

默认状态目录是 `%LOCALAPPDATA%\ClipShelf.TransportV1`，与正式产品数据隔离。`--state-dir` 可以指定其他目录；每个目录同时只允许一个进程，避免并发读写。同步状态文件为 `sync-state.json`；`transport.lock` 只是进程互斥文件。写入同目录临时文件，Flush(true) 后 File.Replace；写入失败会回滚内存状态，不会发送未持久化的事件。

私钥由当前 Windows 用户的 Microsoft Software Key Storage Provider 管理，名称为 `ClipShelf.SyncTransport.v1.<deviceId>`，导出策略为 None。状态文件只存设备 ID，不存私钥或 PFX。重启会用同一密钥生成新自签证书，SPKI 指纹不变。已初始化的密钥丢失时拒绝启动，不静默更换身份；复制状态目录本身不能迁移私钥。

入站只持久化 `originDeviceId / sequence / eventId / contentHash` 和水位，不持久化文字。保留最多 8192 条去重元数据；已连续接受的最旧记录可以淘汰，未连续的记录不能静默丢弃；未解决缺口占满容量时断开。状态文件硬上限为 1 GiB，超限写入回滚、超限加载拒绝；这个保守上限容纳 500 个接近最大帧的出站事件及 JSON/base64 开销。它不是预分配文件大小。未确认的出站文字仍会保存，最多 500 条或 7 天。过期时间使用本机入队时刻，不信任远端 capturedAtUtc。

公开发送接口在尚未配对时拒绝入队。每个对端保存配对时的序列起点，后配对的设备不回填之前为其他设备捕获的文字；通过 sequence-floor 告知这段不会发送的序列。

接收事件或 sequence-floor 必须先成功落盘，再回 ACK。过时 floor 不回 ACK。发送端在初始 ACK 后先通知必要的 floor，再重发；运行中记录的丢弃下限也会通知，即使相关事件已经写入连接但尚未被确认。存活会话每 30 秒检查一次过期队列，新文字入队会立即唤醒发送。

## Windows 与 Mac 实机互通命令

Windows 需要 .NET 8 SDK 才能使用下面的 `dotnet run` 命令。先进入仓库：

```powershell
Set-Location '<仓库目录>'
```

先在 Mac 端的独立互通工具执行 `listen --port 53127 --pair`（使用 Mac 工具自己的可执行文件名称及独立状态目录）。将下面示例 IP 换成 Mac 的局域网地址，在 5 分钟内于 Windows 执行：

```powershell
dotnet run --project .\tools\SyncTransportCli -c Release -- pair --host 192.0.2.10 --port 53127 --state-dir "$env:LOCALAPPDATA\ClipShelf-Interop-Windows" --name Windows
```

两边终端各显示 6 位数字。分别比对；相同才在两边输入 `y` 并回车，不同输入 `n`。Windows 输出 `PAIRED` 后退出。Mac 保持或重新运行同一身份状态目录的监听器，然后 Windows 执行：

```powershell
dotnet run --project .\tools\SyncTransportCli -c Release -- connect --host 192.0.2.10 --port 53127 --state-dir "$env:LOCALAPPDATA\ClipShelf-Interop-Windows" --name Windows
```

连接后在任一端按行输入文字并回车，就是已建会话上的发送操作；接收端输出 `RECV <originDeviceId> <sequence> <eventId> <contentHash>`，不打印文字。Windows connect 会对网络断线自动退避重连，身份/协议错误不会回退到免校验连接。Ctrl+C 结束。

也支持由 Windows 监听、Mac 发起：

```powershell
dotnet run --project .\tools\SyncTransportCli -c Release -- listen --port 53127 --pair --state-dir "$env:LOCALAPPDATA\ClipShelf-Interop-Windows" --name Windows
```

Mac 对 Windows 的局域网 IP 执行其 `pair`，随后 `connect`。需要双方系统防火墙允许所选端口的局域网 TCP 连接；本次没有修改防火墙或网络配置。

其他命令：

```powershell
# 输出身份；每次实验继续使用相同状态目录。
dotnet run --project .\tools\SyncTransportCli -c Release -- identity --state-dir "$env:LOCALAPPDATA\ClipShelf-Interop-Windows"

# 离线入队：先配对，且相同状态目录没有 listen/connect 进程占用。
# 下次 connect 时发送。正在运行会话时，直接在其标准输入按行发送即可。
dotnet run --project .\tools\SyncTransportCli -c Release -- send --text 'Windows interoperability test' --state-dir "$env:LOCALAPPDATA\ClipShelf-Interop-Windows"
```

`--text` 内容可能进入 shell 历史，敏感文字请使用会话标准输入。工具自己的日志不会包含文字、私钥或随机数。远端名称不直接输出到终端，避免终端控制字符注入；配对提示显示真实指纹及设备 UUID。

## 验证命令与结果

```powershell
dotnet run --project .\tests\SyncTransport.Tests -c Release
dotnet build .\tools\SyncTransportCli -c Release --nologo
dotnet build .\tests\SyncTransport.Tests -c Release --nologo
dotnet build .\ClipShelf\ClipShelf.csproj -c Release --nologo
```

自动测试：101 项通过。包括三组 commitment/digest/code 共 9 个逐项断言；真实回环双向 TLS 配对、文字、持久化 ACK、进程/节点重启后的身份与水位恢复、自动重连补发；队列溢出 floor 越过缺口后继续收新事件；非法来源/版本/type/负数/字符串 floor 断开；ACK 达到 nextSequence 的 sequence_conflict 和断开；承诺不符、未配对指纹、Hello 身份不符；同时拨号的指纹裁决；CNG 实际拒绝私钥导出；证书 UTCTime；原子写入故障回滚；去重、冲突、缺口；8192 元数据上限；空队列的 7 天过期 floor；新对端不补发配对前事件；真实 CLI 子进程配对和双向发送。测试在临时状态目录执行，并只删除本轮测试创建的 CNG 密钥和子进程。

Release 类库、CLI、测试工具与产品构建均成功，0 警告、0 错误。完整传输测试输出保存在被 Git 忽略的 `artifacts/sync-transport-v1-tests.txt`。

原有协议验证：

```powershell
dotnet run --project .\tools\SyncProtocolContract -c Release -- validate .
```

当前工作区结果是 69/70；唯一失败是原有 fixture 的 CRLF 字节不满足冻结契约的 LF/manifest 要求，具体为 `sync-protocol/v1/fixtures/invalid/capability-duplicate.json`。本次没有改动它。为区分工作区换行与代码回归，对 Git HEAD 原始字节导出目录运行同一当前编译的验证器：

```powershell
git archive --format=zip -o artifacts/sync-transport-v1-head.zip HEAD
# 先将 ZIP 解压到 artifacts/sync-transport-v1-clean-contract，再执行：
dotnet run --project .\tools\SyncProtocolContract -c Release -- validate artifacts/sync-transport-v1-clean-contract artifacts/sync-transport-v1-clean-validation
```

结果 70/70 通过；报告在 `artifacts/sync-transport-v1-clean-validation/`。`git diff --check` 无空白错误，冻结协议资产无 diff。

## 最低版本与已验证范围

实现目标最低为 Windows 10 version 2004（build 19041）及 .NET 8.0；编译需要 .NET 8 SDK。实际运行验证环境为 Windows 11 build 22631、.NET SDK 8.0.425、运行时 8.0.33。Windows 10 尚未实机验证；这里的最低版本指编译目标和 API 要求，不代表微软对旧系统的生命周期支持承诺。

Windows 10 使用 TLS 1.2；Windows 11 / Server 2022 起 Schannel 支持 TLS 1.3。双方均提供 TLS 1.3 时由系统优先协商。参考：[Schannel TLS 版本支持](https://learn.microsoft.com/en-us/windows/win32/secauthn/protocols-in-tls-ssl--schannel-ssp-)。

## 规范问题与平台限制（待两端统一）

1. **Windows 的套件白名单时点。** SslStream 的 CipherSuitesPolicy 在 Windows 不受支持，不能在单个应用内用这个 API 限定 ClientHello/ServerHello 的套件集合。本实现仅启用 TLS 1.2/1.3，并在 TLS 握手完成后、任何应用帧之前检查：TLS 1.2 必须是 ECDHE + GCM/ChaCha20-Poly1305，TLS 1.3 必须是三个标准 AEAD 套件之一；否则立即断开。它保证不在其他套件上承载协议数据，但不能声称不合格套件从未被 Schannel 协商。未改动系统全局 TLS 策略。参考：[Microsoft SslStream TLS 最佳实践](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-best-practices)。
2. **单端口配对期间的校验时点。** Windows SslStream 的证书回调尚不能可靠依赖最终 ALPN。监听方在配对窗口内必须先容许未固定证书完成证书回调，随后检查最终 ALPN；若其实际是 sync 且指纹未配对，立即关闭，不发送 Hello 或其他应用帧。配对窗口关闭时未配对证书直接被证书回调拒绝。若“握手时”严格要求 TLS 握手本身一定失败，此项仍是平台适配限制；没有免校验的同步数据通道。
3. **双向 confirm 不能实现两端落盘的分布式原子性。** 遵循“一方既发送又收到 confirm 即保存”；对端在发送确认后崩溃，仍可能只有一侧成功落盘。没有擅自增加第五条配对消息；此情形应重新显式配对。
4. **draft-2 控制帧没有 capability 协商。** 本实现按要求直接支持 sequence-floor；联调双方都应使用 draft-2，不能把 draft-1 对端对控制帧的断开视作可降级信号。
5. **容量策略由各端自定。** 8192 条入站元数据和 1 GiB 文件硬上限是 Windows 实现选择。超旧 eventId 元数据被淘汰后的主动重放仍按 v1 的“水位以下无匹配记录”为冲突并断开；不为获取通过而放宽重放规则。

队列丢弃造成永久缺口的问题已经由本轮 draft-2 的 sequence-floor 实现解决，不再列作未解决问题。自动发现为可选项，本次未实现。Windows↔Mac 实机互通已于 2026-11-11 通过：配对数字 686370 两端一致，TLS 1.3 / TLS_AES_256_GCM_SHA384，双向三条文字哈希核对无误，保持连接 185 秒；再次连接收到 Mac 离线排队的 sequence 4，水位落盘为 4。测试身份与产品数据隔离，未修改 Windows 防火墙。
