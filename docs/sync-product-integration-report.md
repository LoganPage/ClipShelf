# Windows 同步产品接入交付记录（draft-4）

日期：2026-11-11。分支仍为 `codex/sync-transport-v1`。draft-3 接入已完成；用户随后明确授权本地提交和覆盖安装，按本文末尾 draft-4 验收记录执行。不推送、不发布。

## 三个步骤的结果

1. 已本地提交第一阶段传输层，提交为 `bf36a5ddcb56552637beae068ad3e4c714ba9788`（14 个文件）。范围为独立传输库、CLI、测试、规范、报告，以及它所复用的 `tools/SyncProtocolContract/SequenceState.cs` 检查点恢复扩展。原有界面动画修改未混入。报告补记了此前与 Mac 的实机结果：686370 两端一致、TLS 1.3、双向哈希一致、重连收到 sequence 4。
2. 已用附件 draft-3 全文替换 `docs/sync-transport-v1.md`，通过逐字节比对（UTF-8，无 BOM，末尾一个 LF）。未改写规范含义。
3. 已实现以下接入；接入变更与 draft-4 一并本地提交；既有未提交的界面动画修改保持原状，不混入安装包或本次提交。

## 新增文件

| 文件 | 用途 |
|---|---|
| `ClipShelf/Services/SyncService.cs` | 生命周期、独立身份/状态、接收落盘、发现/重连、地址备份、开关、移除和睡眠恢复 |
| `ClipShelf/MainWindow.Sync.cs` | 惰性服务接入、剪贴板钩子装卸、设置目录读取、配对和退出 |
| `ClipShelf/SettingsPanel.Sync.cs` | 同步开关、名称/端口、配对入口、已配对设备和连接状态/移除；控件延后到设置可见时创建 |
| `ClipShelf/SyncDialogs.cs` | 带 pair=1 的发现列表、手动地址；显示数字与对端名称的确认/取消对话框 |
| `ClipShelf/SyncProductTests.cs` | 产品接入的隔离自动化测试和界面截图 |
| `src/ClipShelf.SyncTransport/WindowsDnsSd.cs` | Windows 原生 DNS-SD 发布、浏览、解析、更新 TXT、系统同名改名及撤销 |
| `src/ClipShelf.SyncTransport/TransportCatalog.cs` | 同步关闭时只读配对目录和移除设备，不访问私钥库或网络 |
| `tests/SyncTransport.Tests/Draft3Tests.cs` | draft-3 超时、容量、旧重放、移除、DNS 身份提示绑定及关闭竞争测试 |
| `tests/SyncTransport.Tests/DnsSmoke.cs` | 真实 Windows DNS-SD 普通/同名发布与浏览测试 |
| `tests/run-isolated-windows-tests.py` | 在独立 Windows 窗口站和剪贴板中运行 GUI 测试，避免正式版收录合成文字 |
| `docs/sync-product-integration-report.md` | 本记录 |

## 修改文件

- `ClipShelf/App.xaml.cs`：新增 `--sync-test` 及退出取消；保留原有未提交测试入口。
- `ClipShelf/ClipShelf.csproj`：引用传输类库，无新增第三方运行时包。
- `ClipShelf/MainWindow.xaml`：同步记录显示克制的来源标签；普通记录该控件折叠。
- `ClipShelf/MainWindow.xaml.cs`：启动、设置、剪贴板钩子和退出接入点；保留原有动画改动。
- `ClipShelf/Models/AppSettings.cs`：默认关闭的同步开关、名称、监听端口。
- `ClipShelf/Models/ClipItem.cs`：可选来源名称和事件 ID；缺省字段不写入旧记录。
- `ClipShelf/Services/HistoryStore.cs`：在深拷贝快照中保留新增的设置/来源字段。
- `ClipShelf/Services/WindowsIntegration.cs`：仅系统剪贴板文字成功进入历史后调用发送钩子。
- `ClipShelf/SettingsPanel.cs`：接入同步分区，说明开启同步后的文字行为。
- `src/ClipShelf.SyncTransport/Pairing.cs`：独立的 60 秒交换、60 秒确认期限；配对窗口使用本机单调计时。
- `src/ClipShelf.SyncTransport/StateStore.cs`：64 设备、4096 条元数据、旧重放处理、端点备份、移除队列、关闭保护；事务快照共享不可变事件字节，避免每次变更重新序列化大队列作备份。
- `src/ClipShelf.SyncTransport/TransportNode.cs`：TLS+Hello 共用 15 秒期限、产品导入回调、认证端点、连接状态/取消/移除；IPv4/IPv6 双栈监听；接收先持久化历史再提交水位/ACK。
- `tests/SyncTransport.Tests/Program.cs`：接入新用例及按 draft-3 将容量断言调整为 4096。
- `docs/sync-transport-v1.md`：附件原样 draft-3。

未更改 `docs/sync-protocol-v1.md`、`sync-protocol/v1/` 的 Schema、fixtures、manifest。原有 `MotionDriver.cs`、`MotionTokens.cs`、`VisibleRowLayoutTransition.cs`、`TypeFilterTransitionTests.cs` 与开始时逐字节一致；App/MainWindow 去除本次接入点后也与开始时的原有修改一致。

## 关键设计

- 产品身份/状态在 `HistoryStore.DirectoryPath/sync/`。正常使用对应 `%LOCALAPPDATA%\ClipShelf\sync`；与 CLI 的默认目录及此前实机测试目录相互独立。只有开启同步才创建节点/密钥、监听和启动发现。
- 系统剪贴板排除/隐藏标记、暂停以及文件/图片判定仍由原捕获路径处理。仅文字调用新钩子，先等待本地历史成功落盘，再将历史里保存的原文字节加入持久化待发队列。通用历史 Add/Changed、截图监视、同步导入都不触发发送。
- 接收使用独立异步导入回调：经 v1 验证和容量预检后，在 UI 线程合并历史并等待落盘，再原子保存同步元数据/连续水位，最后 ACK。历史保存失败不会 ACK；重连用可选事件 ID 避免重复导入。不使用远端时间排序，不写系统剪贴板。
- 去重窗口外且没有对应记录的旧序号直接忽略并 ACK 当前水位；仍保留的 eventId/sequence 继续完整冲突检查。原 v1 状态机/冻结契约没有改变。
- 新对端的起点在持久化中用等价的“配对时 nextSequence - 1”下限表示，配对前的待发事件不发给它。移除设备会断开并删除信任、地址及其独占待发事件；其他设备仍需要的事件保留。关闭同步保留其余队列和配对记录。
- 入站最多 4096 条最小记录；水位以上缺口不能被淘汰，满容量时在导入/ACK 前拒绝。已知 draft-2 状态中多于 4096 的已连续记录会安全缩减，缺口记录不丢弃。状态文件仍有 1 GiB 硬上限；私钥只在 CNG。
- 原生 DNS-SD 使用服务 `_clipshelf-sync._tcp`、域 `local.`，解析真实 SRV 端口和 TXT v/id/pair。只有 pair=1 的设备进入配对候选。浏览结果只是地址提示，自动拨号只允许已配对 ID，并同时校验实际 TLS 指纹及 Hello 的预期 ID。认证过的地址持久化备用；同时拨号淘汰某条连接时也不会漏记已验证地址。
- 正常退出等待同步停止和历史落盘；睡眠停止网络/发现，唤醒恢复身份、水位、发现及保存地址连接。普通关闭窗口到托盘时同步继续。

## 测试与构建

全部使用源码构建输出，未安装或替换正式版。最终 Release 构建：传输库、CLI、测试工具、产品均 0 警告、0 错误。

```powershell
# 工作目录为 ClipShelf-Windows

dotnet build tools/SyncTransportCli -c Release --nologo
dotnet build tests/SyncTransport.Tests -c Release --nologo
dotnet build ClipShelf/ClipShelf.csproj -c Release --nologo

dotnet run --project tests/SyncTransport.Tests -c Release --no-build
dotnet run --project tests/SyncTransport.Tests -c Release --no-build -- --dns-smoke
dotnet run --project tests/SyncTransport.Tests -c Release --no-build -- --dns-smoke --collision

# 独立窗口站隔离系统剪贴板；不要在正在记录的正式版旁直接跑真实剪贴板测试。
python tests/run-isolated-windows-tests.py "ClipShelf/bin/Release/net8.0-windows10.0.19041.0/ClipShelf.exe" --sync-test "<仓库目录>\artifacts\sync-product-delivery-tests"
```

结果：

- 传输/CLI 自动测试 **123 项通过**（含原向量和全部新增 draft-3 用例）。记录：`artifacts/sync-draft3-final-transport.txt`。
- 原生 DNS-SD **普通 4 项、同名 5 项通过**：双向发布/浏览、v/id/pair、真实端口、去掉 pair TXT、系统自动改名、停止发布/浏览。
- 产品接入 **30 项通过**。记录：`artifacts/sync-product-delivery-tests/sync-product-results.json`。包含实际 Windows 剪贴板文字挂钩、其他来源不发送、排除标记、暂停仍接收、不写剪贴板、不回传、旧历史和来源字段、历史失败不 ACK、重连幂等、模拟睡眠/唤醒地址恢复、设备移除、关闭生命周期、确认框只确认/取消及浅色/深色截图。
- 冻结 v1 当前验证器对 HEAD 原始字节导出契约 **70/70 通过**，记录：`artifacts/sync-draft3-protocol-validation/`。工作区原有 CRLF fixture 的情况没有通过修改冻结文件掩盖。
- `git diff --check` 通过；规范逐字节比对通过；未触碰的原有界面修改通过基线哈希检查。

### 现有回归没有全部通过

已运行 App 启动入口中的 **41 组现有测试/性能探针**，初跑 37/41。修正外观测试的报告参数（它需要文件路径而非目录）后通过；独立复测滚动性能断言也通过，阈值和测试代码未改动。按这些有效复测计为 **39/41**。

余下 `--common-preview-test` / `--file-preview-test` 两个入口实际是同一套用例，失败均为：

```text
Second Escape closes preview after OCR work has been cancelled and released
```

在 `bf36a5d` 的接入前产品代码、加回原有未提交界面改动的隔离基线上，同一断言同样失败。当前版在独立窗口站也复现相同失败。没有修改无关预览逻辑或弱化断言。因此本交付不能声称“现有全部测试通过”。相关记录：

- `artifacts/sync-product-regression/suite.json`
- `artifacts/sync-product-baseline-preview-private/file-preview-results.json`
- `artifacts/sync-product-current-preview-private/file-preview-results.json`
- `artifacts/sync-product-visual-final.json`
- `artifacts/sync-product-smoothness-final.json`

原完整 `--self-test` 在普通桌面初跑 93 项通过、0 跳过。后续在独立窗口站重测，53 项存储/编码检查通过后因全局快捷键注册不可用而失败；接入前基线在同一窗口站同样失败。这是该安全测试环境的限制，未跳过或修改其断言。全局热键/真实桌面相关验证需另外的独立登录会话，或由用户明确安排不运行正式记录器的环境。

## 同步关闭时的性能对比

在独立窗口站中，对接入前后代码加入相同的仅测试探针，交替运行各 3 次；历史/截图捕获关闭，启动项管理关闭，使用独立数据目录。探针不运行正常的产品数据目录选择逻辑。测量从进程启动到窗口及原有集成就绪；静置后采样 2 秒 CPU。

| 中位数 | 接入前 | 当前 |
|---|---:|---:|
| 启动到就绪 | 585.7 ms | 590.4 ms |
| 2 秒空闲 CPU | 0 ms | 0 ms |
| 线程数 | 25 | 25 |
| Private bytes | 90,267,648 | 89,366,528 |

全部当前样本 `serviceAbsent=true`、`noSyncDir=true`。约 4.7 ms / 0.8% 差异落在这次样本波动内；未观察到实质增加，但小样本、私有窗口站测量不能证明所有机器上的零开销。原始记录在 `artifacts/sync-disabled-comparison/`。探针源码只在 artifacts 隔离副本中，不属于产品代码。

## 首次使用

用户首次开启已安装版本的同步功能时：

1. 设置→同步，开启开关并确认本机名称/端口。
2. 若 Windows 系统提示网络访问，仅允许自己信任的专用局域网。是否弹窗由现有系统策略决定；若未提示且入站不可达，需用户自行按系统/组织策略允许应用的局域网入站 TCP。代码不提权、不修改防火墙规则、安全设置、DNS 或代理配置。
3. 两端开启配对模式。选择带 pair=1 的设备，或填写对端局域网主机/端口。
4. 在两端分别比对当前六位数字与设备名，明确点确认。不能把此前 CLI 的 686370 测试配对复制到产品身份，也不能跳过新的数字比对。
5. 后续自动寻找已配对设备并重连。历史中显示来源；暂停本机记录仍接收；关闭同步则停止连接、监听、发布及浏览。

## 规范问题与验证范围

- **DNS-SD 实例名长度。** deviceName 允许 128 个 Unicode 标量，但一个 DNS 实例标签最多 63 UTF-8 字节。Windows 发布时按完整标量截断为可编码标签，转义点/反斜杠；TLS 配对和确认框仍保留完整名称，认证不依赖名字。此为保守适配，需两端统一长名称展示规则，没有改写规范。
- **Windows TLS 套件/ALPN 校验时点限制仍存在。** Windows 不支持 SslStream CipherSuitesPolicy，本实现检查最终套件，保证不在不合格套件上传应用数据，但不能保证 Schannel 从未协商过该套件。配对窗口内未知证书可能完成 TLS 后才因 sync ALPN/未配对而关闭，不发 Hello。未放宽到免校验同步。参考：[Microsoft TLS 最佳实践](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-best-practices)。
- **配对两端落盘并非分布式原子。** 严格按既有双 confirm 契约，确认后对端崩溃可能需要重新显式配对；未自行增加线上消息。
- **历史与同步状态为两个文件。** 用“历史先成功落盘、事件 ID 幂等、同步状态后提交、最后 ACK”的顺序保证接收端安全重试；没有修改正式历史为跨文件事务格式。已测试历史写入失败和重连。
- **API 外部失败。** 服务发现启动失败会明确提示并保留手动配对；关闭时即使发现撤销报告错误也先取消所有 TCP 工作并显示错误，不宣称外部 DNS 服务故障已修复。原生系统正常路径的撤销已实际通过。
- **尚未实机验证**：真正让 Windows 睡眠/唤醒；产品 UI 使用新身份与 Mac 应用的端到端配对/历史导入；Windows 10（本机为 Windows 11）。已通过代码路径的模拟电源事件测试，未让用户电脑实际睡眠。此前 CLI 的 Mac 实机验收仍成立，但不替代本阶段产品 UI 验收。

## 测试对正式历史的意外影响

最初的真实剪贴板测试只隔离了数据目录，没有先隔离 Windows 窗口站。正在运行的正式版本启用了记录，因此收录了测试文字。只读审计确认至少 5 条固定测试标记仍在正式历史中，当前历史数量为 30，配置上限也是 30，不能排除较早记录已被测试内容挤出。

后续已改为独立窗口站运行。一次前后检查确认交互剪贴板序列和正式历史最后写入时间都未改变（`artifacts/sync-isolated-test-safety.json`）；之后的产品测试也使用同一隔离工具。

未擅自删除、清理或恢复正式历史。已将现有 `history.json`、`history.json.bak`、`settings.json`、`settings.json.bak` 复制到 `artifacts/sync-test-recovery-snapshot/`，并确认该目录被 Git 忽略。这是**测试后的快照**，不是测试前恢复点，不能保证恢复到测试前；目录含私人数据，不应提交、发布或打包。


## draft-4：剪贴板可选写入与隔离测试

- 规范标题更新为 draft-4，第 11 节采用用户提供的两条接收规则，线上消息不变。
- 设置→同步新增默认关闭的「收到后自动写入剪贴板」，并说明会替换原有剪贴板内容。该选项独立于同步总开关，只影响本机。
- 先导入并成功 Flush 历史，再通过 WindowsIntegration.CopyReceivedTextAsync 走原有串行剪贴板写入路径。写入时设置 `_writingClipboard`，记录剪贴板序号，并通过剪贴板所有者 HWND 排除自身写入，不产生捕获记录或发送事件。
- 传输层去重拦截重发；历史中已落盘的 SyncEventId 还覆盖历史已落盘、传输检查点尚未提交的崩溃间隙。两种重放都不会再次写剪贴板或覆盖后续用户复制的内容。
- 配对确认按钮不再是默认按钮；即使焦点在确认按钮，窗口也拦截 Enter 和其 Space 激活。必须主动点击确认。
- 所有本次剪贴板测试使用独立 Windows 窗口站、桌面及临时数据目录，正式应用无法观察测试剪贴板。两个纯输入组件测试需要活动桌面的鼠标捕获和焦点，私有窗口站中不能取得；它们在正式应用已正常退出后，使用独立合成历史、demo 模式且 Integration=null 复测，不访问系统剪贴板、不注入全局输入，检查前后剪贴板序号保持 548。全量 self-test 的全局热键检查通过只接收注册/注销参数的同用户命名管道代理执行真实 Win32 注册；代理不访问剪贴板或历史，原有断言没有放宽。
- 回归发现原有预览 Cleanup 在退出动画开始后仍是 CompletedTask，调用方可能过早继续。现等待 Closed 和实际资源释放，两个预览回归保留原断言并通过。
- 安装包从 Git 暂存内容单独导出源码构建，不包含工作区原有未提交的动画实验。

本次完整备份（包括旧程序）：`<备份目录>`。备份时正式历史 30 条、置顶 1 条，文件逐项校验 SHA-256。正式历史中的旧测试文字保持原样。


## 最终覆盖安装与验收

- 用已暂存源码导出构建 Release 1.5.0，未混入原有未提交的动画实验。先通过全部代码回归，再通过项目现有 install.ps1 覆盖原位置。
- 首次框架依赖发布与原安装目录遗留的自包含运行库不兼容，出现 .NET 启动提示；没有安装系统运行库或调整系统设置，改为项目已有的 win-x64 自包含发布方式。最终包的同步 50 项和基础自测 93 项均在私有窗口站通过；477 个安装文件逐项 SHA-256 一致。失败的 apphost 启动进程已关闭，最终应用进程 PID 56460。
- 安装位置：`%LOCALAPPDATA%\Programs\ClipShelf`。已通过 Computer Use 读取真实已安装界面标题「ClipShelf 1.5.0」及设置页；显示「同步已关闭」、新剪贴板开关和覆盖提示，配对按钮禁用。未开启同步或操作正式剪贴板。
- 最终进程响应正常，无 TCP 监听、无 UDP 端点、dnsapi.dll 未加载，同步状态目录不存在。结合设置关闭和原生 DNS-SD API 未加载，确认没有本应用的同步服务发布。
- 安装前后完整历史 JSON 内容相同，30 条历史、1 条置顶保持不变；原有设置逐项相同，HKCU Run 的 ClipShelf 值和类型保持不变。未删除旧测试文字或其他历史。
- 全部 41 个回归入口最终通过（39 个私有窗口站入口，两个纯输入组件在独立合成历史中复测）；产品同步专项 50 项，基础自测 93 项，传输层 123 项，原生 DNS-SD 普通/重名 9 项，冻结 v1 原始 LF 导出的协议验证 70 项。工作区既有 CRLF fixture 造成的清单差异未通过修改冻结协议资产来掩盖。
- 命令与结果：`python artifacts/run-draft4-regressions.py`，两项输入限制由 `python artifacts/run-draft4-input-components.py` 补验；最终汇总 `artifacts/draft4-regression/final-accounting.json`。`dotnet run --project tests/SyncTransport.Tests -c Release`（123）；追加 `-- --dns-smoke` 与 `-- --dns-smoke --collision`（4+5）。`dotnet run --project tools/SyncProtocolContract -c Release -- validate artifacts/sync-transport-v1-clean-contract artifacts/sync-draft4-protocol-validation`（70/70）。最终自包含包通过 `python tests/run-isolated-windows-tests.py artifacts/release-1.5.0-selfcontained/ClipShelf.exe --sync-test artifacts/draft4-selfcontained-sync` 及 `--self-test --test-report artifacts/draft4-selfcontained-self-test.json`。
- 仅本地提交到 codex/sync-transport-v1，不推送。没有修改防火墙、安全设置、DNS 或代理配置。首次开启同步可能出现 Windows 网络访问提示；仅允许用户信任的专用局域网，不勾选公用网络。是否出现提示取决于已有系统策略。
- 尚未实测的跨平台产品新身份配对、真实睡眠唤醒及 Windows 10 范围仍如前述，不将 CLI 互通结果冒充产品 UI 互通结果。本次要求的本机安装与默认关闭验收已完成。
