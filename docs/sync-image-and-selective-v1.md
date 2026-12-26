# ClipShelf 图片同步与选择性同步 v1（draft-1）

本文在 `docs/sync-transport-v1.md`（draft-4）和已冻结的 Sync Protocol v1 之上增加两项功能：

- **图片同步**：剪贴板里复制的图片同步到已配对设备。
- **选择性同步**：用户可以决定哪些内容不发出去（按类型、按来源应用、按疑似敏感内容）。

两端不共享源码，兼容性只由本文和第 6 节的测试向量定义。本文不改变协议 v1 已有消息、传输 v1 已有帧的任何含义；没有声明 `image` 能力的设备（包括旧版本）继续按原样工作。

## 1. 能力协商

- 协议 v1 `hello.body.capabilities` 目前为 `["text"]`。本机的「同步图片」开关开启时，改为 `["text","image"]`；关闭时保持 `["text"]`。
- 能力只在一次同步会话内有效。用户在会话中切换「同步图片」后，本机必须断开现有同步会话并按正常退避重连，使新的 Hello 生效。
- 只有**对端** Hello 含 `image` 时才能向它发送 `imageEvent`。本机未声明 `image` 却收到 `imageEvent` 或 `imageChunk` 时，回 `error`（`unsupported_message_type`）并断开。

## 2. 消息

两种新消息都是协议 v1 信封（`protocolVersion` 为 1，含 `messageType`、`messageId`、`sentAtUtc`、`body`），组帧与协议 v1 相同，单帧最大 1,200,000 字节。信封、UUID、时间戳和未知字段的规则全部沿用协议 v1。

### 2.1 `imageEvent`（事件头）

```json
{
  "protocolVersion": 1,
  "messageType": "imageEvent",
  "messageId": "…",
  "sentAtUtc": "2026-11-20T08:00:00.000Z",
  "body": {
    "eventId": "…",
    "originDeviceId": "…",
    "sequence": 42,
    "capturedAtUtc": "2026-11-20T08:00:00.000Z",
    "contentHash": "sha256:<64 hex>",
    "payload": { "format": "png", "byteLength": 1572869, "chunkCount": 3, "width": 1280, "height": 800 }
  }
}
```

- `eventId`、`originDeviceId`、`sequence`、`capturedAtUtc` 与 `textEvent` 含义完全相同，并且**共用同一条来源序号流**：同一台设备的文字事件和图片事件的 `sequence` 一起严格递增。
- `contentHash = "sha256:" + hex(SHA-256(ASCII("image") || 0x00 || PNG 文件字节))`，小写十六进制。
- `format` 只能是 `"png"`。`byteLength` 为 PNG 文件字节数，1 ≤ `byteLength` ≤ 33,554,432（32 MiB）。
- `chunkCount = ceil(byteLength / 786432)`，不符即无效。
- `width`、`height` 为 1–16384 的整数，只用于显示和预检，接收端以实际解码结果为准；解码出的尺寸与声明不符时视为无效。
- 任一字段非法：回 `error`（`invalid_message`）并断开。

### 2.2 `imageChunk`（数据块）

```json
{
  "protocolVersion": 1,
  "messageType": "imageChunk",
  "messageId": "…",
  "sentAtUtc": "…",
  "body": { "eventId": "…", "index": 0, "data": "<base64>" }
}
```

- `data` 是标准 Base64（RFC 4648 §4，带 `=` 填充，不含换行或空白）。
- 第 `index` 块是 PNG 字节的 `[index × 786432, min((index+1) × 786432, byteLength))` 区间。除最后一块外，每块解码后恰好 786,432 字节（Base64 后 1,048,576 字节）。
- `index` 从 0 开始连续递增到 `chunkCount - 1`，`eventId` 必须等于正在接收的事件头。

### 2.3 发送顺序

- 发送方发出 `imageEvent` 后，必须**紧接着**按顺序发出它的全部 `imageChunk`，期间在这条连接上不发送任何其他帧（包括别的事件、ACK、`sequence-floor`）。
- 接收方在收齐之前收到任何其他帧、顺序错乱、块长度不符、Base64 非法，或 60 秒内没有收到下一块：回 `error`（`invalid_message`）并断开，丢弃已收的部分数据。
- 收齐后：总长度必须等于 `byteLength`，`contentHash` 必须一致（不一致回 `content_hash_mismatch` 并断开），PNG 必须能被本机图像库完整解码且尺寸与声明相符。

### 2.4 接收与确认

- 去重、缺口、冲突和水位规则与 `textEvent` 完全相同，同一个 `eventId` 无论文字还是图片都只导入一次。冲突判断比较的是 `contentHash`。
- 接收方先把图片文件写入本机图片存储、把历史记录落盘、把同步水位持久化，**之后**才回 `ack`。任何一步失败都不得确认。
- 传输 v1 第 6 节的入站最小记录（来源、`sequence`、`eventId`、`contentHash`）同样适用于图片；状态文件里不得保存图片字节。
- 接收过程中的临时数据放在同步目录下的临时位置，断线、失败或应用退出后必须清理。

## 3. 对不接收图片的对端：跳过序号

图片事件占用来源序号流中的一个 `sequence`。对端没有声明 `image` 时，它不能收到这条事件，但它的连续水位不能因此卡住。

- 发送方按 `sequence` 顺序处理待发事件。轮到一条图片事件而对端未声明 `image` 时，不发送该事件，改为发送一条传输 v1 §5.1 的 `sequence-floor`，`floor` 取该图片事件的 `sequence`；连续多条图片事件时可以合并成一条，`floor` 取其中最大的 `sequence`。
- 由于同一连接上的帧按序处理、发送方此前已发出所有更小序号的事件，这条下限通知只跳过这些图片事件。接收方按 §5.1 现有规则处理即可，旧版本无需任何改动。
- 发送方据此把该对端的出站已确认水位视为可以越过这些图片事件；这些事件对该对端永久不再发送，即使对端以后开启了「同步图片」。

## 4. 发送端：哪些内容产生事件

传输 v1 §11 的规则继续适用。另加：

### 4.1 图片的来源

- 只有**通过系统剪贴板捕获、并成功进入本机历史的新图片**产生 `imageEvent`。文件夹监视、从同步收到的图片、应用自己写入剪贴板的图片都不产生事件。
- 发送的字节就是本机历史里保存的那份 PNG。本机历史保存的不是 PNG 时，先转成 PNG 再发送。
- 超过 32 MiB 的 PNG、尺寸超过 16384 的图片：照常进入本机历史，但不产生事件。
- 剪贴板里同时有文件引用（复制的是文件）时，按文件处理，不产生图片事件。

### 4.2 选择性同步

以下过滤都发生在**产生事件之前**：被过滤的内容照常进入本机历史，但不分配 `sequence`，也不进入待发队列，因此不需要任何下限通知。

| 设置 | 默认 | 作用 |
|---|---|---|
| 同步文字 | 开 | 关闭后本机不产生文字事件；收到的文字照常接收 |
| 同步图片 | 开 | 关闭后本机不产生图片事件，Hello 不声明 `image`，因此也不会收到图片 |
| 不发送疑似敏感内容 | 开 | 文字命中第 5 节任一规则时不发送 |
| 不发送纯数字验证码 | 关 | 文字去掉首尾空白后是 4–8 位 ASCII 数字时不发送 |
| 不同步来自以下应用的内容 | 见下 | 捕获时前台应用在列表里，则文字和图片都不发送 |

- **来源应用**：捕获剪贴板变化时记录当时的前台应用（macOS 用 bundle identifier，Windows 用前台窗口所属进程的可执行文件名，比较时不区分大小写）。这只是近似值，命中即不发送；拿不到前台应用时视为不在列表中。
- 默认列表（用户可增删）：
  - macOS：`com.1password.1password`、`com.agilebits.onepassword7`、`com.bitwarden.desktop`、`org.keepassxc.keepassxc`、`com.apple.keychainaccess`、`com.apple.Passwords`
  - Windows：`1Password.exe`、`Bitwarden.exe`、`KeePassXC.exe`、`KeePass.exe`
- 系统级敏感标记继续优先：macOS 带 `org.nspasteboard.ConcealedType` 或 `org.nspasteboard.TransientType` 的内容本来就不进入历史；Windows 剪贴板含 `ExcludeClipboardContentFromMonitorProcessing` 格式，或 `CanIncludeInClipboardHistory` / `CanUploadToCloudClipboard` 的值为 0 时，同样既不记录也不发送。
- 过滤规则只影响本机发出的内容，不检查、不拦截对端发来的内容。
- 历史界面可以给「未同步」的记录加一个轻量提示（例如悬停说明「未同步：疑似敏感内容」），形式自定；不得在界面或日志中显示命中的具体片段。

## 5. 疑似敏感内容规则

对将要发送的完整文字逐条检查，任一命中即不发送。正则一律区分大小写，只使用 ASCII 字符类；`(?<!…)`、`(?!…)` 为定长环视，macOS 的 `NSRegularExpression` 和 .NET 的 `Regex` 都支持。下文 `B` 表示 `(?<![A-Za-z0-9_-])`，`E` 表示 `(?![A-Za-z0-9_-])`。

| 名称 | 规则（在文字中任意位置查找） |
|---|---|
| `private-key` | `-----BEGIN [A-Z0-9 ]{0,40}PRIVATE KEY-----` |
| `aws-key` | `B(?:AKIA\|ASIA)[0-9A-Z]{16}E` |
| `github-token` | `B(?:gh[pousr]_[A-Za-z0-9]{36,255}\|github_pat_[A-Za-z0-9_]{22,255})E` |
| `secret-key` | `Bsk-[A-Za-z0-9_-]{20,255}E` |
| `stripe-key` | `B(?:sk\|rk)_live_[A-Za-z0-9]{16,255}E` |
| `slack-token` | `Bxox[abprs]-[A-Za-z0-9-]{10,255}E` |
| `jwt` | `BeyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}E` |
| `card` | 整段文字去掉首尾空白后完整匹配 `[0-9][0-9 -]{11,22}[0-9]`，删去其中的空格和连字符后为 13–19 位数字，且通过 Luhn 校验 |

（表格中的 `\|` 是正则里的 `|`，只为 Markdown 转义。）

## 6. 测试向量

### 6.1 图片哈希与分块

向量 1：1×1 红色不透明 PNG，70 字节。

```text
bytes(hex) = 89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000d4944415478da63f8cfc0f01f00050001ff56c72f0d0000000049454e44ae426082
base64     = iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP4z8DwHwAFAAH/VscvDQAAAABJRU5ErkJggg==
contentHash= sha256:255fa6d2c647329ca9745ba2260e135e7896452ef83cc6423e419118e6344d91
byteLength = 70, chunkCount = 1, width = 1, height = 1
```

向量 2：分块边界。字节序列 `b[i] = i mod 251`，`i` 从 0 到 1,572,868（共 1,572,869 字节；不是合法 PNG，只用于验证哈希和分块，不走解码）。

```text
contentHash = sha256:373556e7611444c23612012ee9ed3fe4e0e02396240546569228e0fd714d65de
chunkCount  = 3
块 0：786432 字节，Base64 长度 1048576
块 1：786432 字节，Base64 长度 1048576
块 2：5 字节，Base64 长度 8
```

必须拒绝的情况（各写一条测试）：`chunkCount` 与 `byteLength` 不符；`format` 不是 `png`；`byteLength` 为 0 或大于 33,554,432；块 `index` 跳号或重复；非最后一块长度不是 786,432；块之间夹了其他帧；收齐后哈希不符；未声明 `image` 却收到 `imageEvent`。

### 6.2 疑似敏感内容

| 输入 | 结果 |
|---|---|
| `-----BEGIN OPENSSH PRIVATE KEY-----`（换行）`b3BlbnNzaC1rZXk=`（换行）`-----END OPENSSH PRIVATE KEY-----` | `private-key` |
| `-----BEGIN PRIVATE KEY-----` | `private-key` |
| `-----BEGIN PUBLIC KEY-----` | 不命中 |
| `aws_access_key_id = AKIAIOSFODNN7EXAMPLE` | `aws-key` |
| `AKIAIOSFODNN7EXAMPLEX` | 不命中（多一位） |
| `token: ghp_` + 36 个 `a` | `github-token` |
| `ghp_` + 35 个 `a` | 不命中 |
| `github_pat_11ABCDEFG0123456789_abcdefghijklmnop` | `github-token` |
| `sk-ant-api03-` + 30 个 `x` | `secret-key` |
| `my-sk-` + 30 个 `x` | 不命中（前面紧挨着 `-`） |
| `task-` + 30 个 `x` | 不命中 |
| `sk_live_` + 24 个 `x` | `stripe-key` |
| `xoxb-123456789012-abcdefghij` | `slack-token` |
| `eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U` | `jwt` |
| `4111 1111 1111 1111` | `card` |
| `4111-1111-1111-1112` | 不命中（Luhn 不通过） |
| `订单号 4111111111111111` | 不命中（`card` 要求整段都是卡号） |
| `13800138000` | 不命中 |
| `123456` | 不命中；开启「不发送纯数字验证码」时命中 |
| `https://example.com/sk-short` | 不命中 |

## 7. 产品接入

- 设置界面：在现有「跨设备同步」区域内增加第 4.2 节的开关和应用列表。应用列表支持删除条目和从正在运行的应用里添加；不要求手动输入标识符。
- 收到的图片进入本机历史，标注来源设备，按本机现有图片记录显示。
- 「收到后自动写入剪贴板」开启时，同样适用于图片：历史落盘后把图片写入剪贴板（macOS 写 PNG；Windows 至少写 PNG 和 DIB 两种格式）。这次写入不得被本机捕获为新记录，不得产生事件，重复送达的事件不得再次写入。
- 待发图片：待发队列里的图片事件不得把字节存进状态文件。字节存放在同步目录下的待发区，以 `eventId` 命名，事件被所有对端确认或被丢弃后删除。待发图片总量上限 256 MiB，超过时按传输 v1 §6 的规则丢弃最旧的事件（文字和图片同一规则），并按 §5.1 发送下限通知。
- 发送大图片期间，文字事件排在其后按序发送；不要求插队。
- 日志不得包含图片字节、Base64 或文件内容；可以记录 `eventId`、`sequence`、字节数和耗时。

## 8. 交付要求

- 实现第 1–7 节，并为第 6 节每个向量和每个「必须拒绝」写自动化测试。
- 测试使用隔离的状态目录和隔离的历史数据，不得写入用户真实历史、不得修改真实配对记录。
- 用两端的命令行互通工具（或等效的测试程序）验证：A 端发送向量 1 的 PNG、一张大于 2 MiB 的截图、一条文字，B 端按顺序收到且哈希一致；B 端关闭「同步图片」后重连，A 端发送的图片被跳过、后续文字照常送达、B 端水位连续。
- 覆盖安装正式应用并在本地提交，不推送。
