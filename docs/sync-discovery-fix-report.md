# DNS-SD 发布及配对等待修复（1.5.1）

## 复现与原因

- 检查时没有任何遗留 SyncTransport 测试进程，只有正式 ClipShelf。原生 Windows DNS-SD 浏览复现三条重名后的 collision test (1) 实例；它们各自的 id 为 a0b60715-d5f9-4ff6-abfb-f4f6e0beefad、b4ac371f-8f97-497d-ba1b-21ca0eba4605、b305053e-90bc-4f94-b2a3-038cbaf989e6，端口 53130，均有 pair=1。
- 原测试在真实局域网发布配对标志。原生注册在冲突后改名，旧实现注销时仍使用申请名称而非实际注册名称，且不检查注销完成状态；测试只断言对象字段被清空，不能证明注册被撤销。
- 精确按实际重名名称注销三条记录，各自状态 0，后续原生浏览未再发现；另通过真实 WLAN 各发送两次仅含这些实例 PTR/SRV/TXT 的 TTL=0 goodbye，不删除共享主机地址记录。修复命令不会发布正 TTL 测试记录。
- 正式实例在原生本机 API 中实际上能解析，用户 Mac 浏览不到它；独立 mDNS 查询也未得到回复，系统 DNS 服务当时没有 UDP 5353 端点。因而不能把该 API 的成功当作局域网发布成功，也不能将正式实例问题归为没有启动或名称冲突。这次修复替换该原生发布路径；不声称已经查明 Windows 底层服务为何未在局域网上响应。

## 修复

- 使用 Makaretu.Dns.Multicast 0.27.0 / Makaretu.Dns 2.0.1 的标准 RFC 6762/6763 报文与 socket 实现。应用在活动物理以太网/WLAN 接口上自行响应查询，过滤虚拟接口；正式实例名为设备名，TXT 含 v=1、id，配对窗口内才含 pair=1。同名冲突追加保留的 UUID 后缀。
- 不再创建持久系统发布注册。正常停止两次 goodbye；异常退出由 OS 关闭 socket，所有发布记录 TTL 上限 30 秒，每 10 秒刷新。关闭配对使用缓存刷新标志替换 TXT，关闭同步停止 responder。
- 发布/刷新失败保持独立可见警告，普通连接断开和配对状态不会覆盖它；启动失败保留手动配对监听并定期重试。
- 配对窗口在发布操作前显示，提示本机正在等待配对，倒计时取真实的单调时钟五分钟期限。
- 配对窗口内证书逻辑原本就允许未知自签证书，本次没有放宽同步认证。测试明确验证 TLS 1.2、TLS 1.3 收到 pair-nonce，窗口外未知证书被拒绝。

## 隔离与结果

- 自动发现测试全部注入报文传输，不创建系统注册、不打开 multicast socket、不向真实局域网发布 pair=1。覆盖普通发布、配对 TXT、冲突命名、goodbye、取消、发送和清理失败。真实浏览诊断只查询；TTL=0 遗留清理是明确的修复操作，不是正 TTL 发布测试。
- 剪贴板/历史测试仍使用私有窗口站和独立数据目录。仅需要活动桌面的纯输入组件使用独立合成历史、Integration=null，正式应用退出后运行；剪贴板序号未变。
- 回归 41/41（托盘焦点组件一次受环境影响，独立复测 28/28；拖选 49/49），传输 128/128，隔离发现普通/冲突 12+13，最终自包含包同步专项 55/55、基础自测 93/93。未弱化现有断言。
- 从暂存源码导出构建自包含 Release 1.5.1，没有混入工作区已有的动画修改。最终覆盖安装校验 487 个文件一致。
- 最新安装前完整备份：<备份目录>。安装位置：%LOCALAPPDATA%\Programs\ClipShelf。
- 安装前后完整历史 JSON 相同，30 条历史、1 条置顶；既有设置和 HKCU Run 启动项相同。保留用户当前的 SyncEnabled=true、SyncWriteReceivedToClipboard=true；设备 id 保持 <本机设备 id>。未写入测试内容到正式剪贴板或历史。
- 最终进程 53576 正常响应，标题 ClipShelf 1.5.1，TCP 53127；WLAN IPv4/IPv6 UDP 5353。独立 mDNS socket 浏览收到 <电脑名>._clipshelf-sync._tcp.local -> <局域网地址>:53127、上述正式 id、pair=false，未读到旧 collision 实例。本机报文浏览不能代替 Mac 的最终确认。
- 没有更改防火墙、安全策略、DNS、代理或其他系统配置；不推送。正式界面的最后手动配对操作因用户 Esc 中止，功能已由隔离界面测试验证；尚未与 Mac 正式身份完成新一轮六位数字确认。

证据：artifacts/dns-before-fix.txt、dns-legacy-cleanup.txt、dns-after-cleanup.txt、discovery-fix-goodbye.txt、discovery-fix-regression/final-accounting.json、discovery-fix-final-product-tests/sync-product-results.json、discovery-fix-reinstalled-wire-browse.txt。
