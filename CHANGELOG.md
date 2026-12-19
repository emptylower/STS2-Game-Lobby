# Changelog

本项目从 v0.5.0 起在此记录客户端 MOD 与 lobby-service 的公开版本变更。

## [Unreleased]

## [0.6.5-alpha.2] - 2026-12-19

客户端预览版（GitHub Pre-release），在 `0.6.5-alpha.1` 基础上继续修复社区反馈与独立复验发现的问题；正式稳定版与 Steam 创意工坊仍为 `0.6.4`，`lobby-service` 保持 `0.6.3`。详细说明见 [`docs/RELEASE_NOTES_V0.6.5_ALPHA2_ZH.md`](docs/RELEASE_NOTES_V0.6.5_ALPHA2_ZH.md)。

### Fixed

- 修复 301（`tail_v1`）新开局路径中准备房成员离队重连后的玩家顺序错位：房主在 `StartRunLobby.BeginRunForAllPlayers` 发出开局消息与本地初始化前按权威槽位顺序规范化玩家列表，避免 `RunRngSet seed should not change during the run!` 异常（#46）。
- 适配游戏 `0.114` `CardModel.UpgradeInternal(bool)` 与 `0.115` 五参 `RunHistoryUtilities.CreateRunHistoryEntry(..., int dreadStreak, PlatformType)`（保留旧版兼容），修复聊天卡牌引用预览降级与安全放弃异常；并加固安全放弃存档保护，增加备份可恢复性/SHA-256 校验、主档为空时自动回退 `.backup`、前置反射缺失/抛错中止、删档失败重试幂等检查点与 `RemoveSaveRoomBinding` 异常隔离（#53）。
- 隔离换票重连期间的新待切换流与旧活跃流，防止中途广播（如 `PlayerJoined`）提前消耗新流 `seq=1`；旧连接延迟断开时不再清除新流状态或踢人绑定，并新增 30 秒离线挂起流清理；同步修正 `v0.6.5-alpha.1` 发布说明中的 writer reset 日志检索词与 `processedPeers` 说明（#48）。
- 补充桌面端聊天浮层展开/淡出/折叠三态下 `RoomChatToggleWrap` 中心区域点击穿透回归测试（#49）。

## [0.6.5-alpha.1] - 2026-11-24

客户端预览版（GitHub Pre-release），正式稳定版与 Steam 创意工坊仍为 `0.6.4`，`lobby-service` 保持 `0.6.3`。详细说明见 [`docs/RELEASE_NOTES_V0.6.5_ALPHA1_ZH.md`](docs/RELEASE_NOTES_V0.6.5_ALPHA1_ZH.md)。

### Fixed

- 修复多人续局／房管重开时的逆序加入 `ModMismatch`（`LoadJoin` 发送副本按存档槽位排序，经 3 人同档 `v0.6.4` vs 候选实机对照确认）。
- 修复准备房同成员离开重进后开局与快速重连流替换、细化挂起扩展帧清理诊断（#48）；补齐准备房原生离开通知与减员开局处理（#46）及游戏 0.113 五参容量构造兼容（#44）。
- 修复游戏控件聚焦与游戏原生弹窗（`NModalContainer`）打开时按 `Enter` 误开房间聊天（#32），收敛聊天透明容器命中过滤避免遮挡右上角设置齿轮并修复触摸长按拖动初始化（#49）。
- 补齐自定义模式建房页与续局页的邀请按钮挂接（#40），并同步刷新带长度计数输入框的程序赋值显示。

### Added

- 选择服务器弹窗新增玩家昵称输入与敏感词拦截原地重试流程。
- 新建房间默认优先选择「新协议」（301），不可用时自动回退「兼容旧版 Mod」（300），双不可用时明确说明原因并禁用建房；续局存档与加入房间继续严格遵守原冻结协议（#51）。

## [0.6.4] - 2026-11-15

客户端兼容修复版，汇总三轮本地兼容修复与验证期间的改动。lobby-service 保持 `0.6.3`，本次不更新服务端。说明见 [`docs/RELEASE_NOTES_V0.6.4_ZH.md`](docs/RELEASE_NOTES_V0.6.4_ZH.md)。

### Fixed

- 适配游戏 `0.113.0` 移除或调整的加入消息字段、进阶解锁字段、网络主机断开／成员列表 API、放弃本局保存 API 与难度缩放模型位置；旧版按运行时形状使用兼容路径。
- 加入极速／恐惧房间时进入对应原生准备页；桌面房主的手写加入响应按 0.113 补齐 `gameMode`、`isCustom`，避免后续字段解码错位。0.113 宝物室跳过投票沿用游戏原生实现。
- 修复大厅、服务器选择页、房间聊天及独立对话框中文缺字。
- 修正手机端聊天卡牌引用的触摸释放激活、模拟鼠标去重与固定预览保留；预览创建失败显示可关闭提示，并记录有上限的链路诊断。用户在 `compat.3` 后复测确认正常。

### Added

- 大厅及 LAN 建房可选择游戏已解锁的极速／恐惧模式，房间卡片与详情显示模式标签；不强制解锁，不修改进度。

### Compatibility and validation

- 建议同房玩家统一更新客户端 `0.6.4` 并完全重启，游戏版本必须一致；本次不提供跨游戏版本联机。
- 线上协议版本与 `minimumClientVersion` 不变；lobby-service `0.6.2` 及以上可继续使用。
- 旧版真实程序集检查覆盖 `0.111.0`；本机未验证真实 `0.107`。手机与中文显示通过用户复测确认，不能扩展为全部 Android 设备或所有联机场景验收。
- 发布 [GitHub 正式 Release v0.6.4](https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.6.4)（非预发布），仅附客户端包，并更新远程源码与仓库 `releases/`；lobby-service 保持 `0.6.3`。GitHub 发布后，同日补推 Steam 创意工坊 `0.6.4` 客户端内容与简介。
- 此前记录的严重丢包断线、候选切换误报 `ModMismatch` 等网络问题仍未在本次修复。

## [0.6.3] - 2026-09-23

`0.6.3` 正式版，汇总 `0.6.3-alpha.1`～`alpha.3` 的客户端修复。发布说明见 `docs/RELEASE_NOTES_V0.6.3_ZH.md`。通过 GitHub Release（2026-09-23）与 Steam 创意工坊「游戏大厅」（2026-09-24 补推）分发。

### Fixed

- SL、保存退出后读档与延迟保存保留原房间冻结的协议。绑定缺失、不完整或校验失败时在建房前停止并提示恢复配置，避免新协议存档静默降级到兼容协议；真实旧版 schema 0/1 兼容记录仍可恢复。
- 配置写入采用同目录临时文件替换，保留有效备份，主配置损坏时恢复备份；两份都不可用时进入只读保护，防止空配置覆盖续局绑定。
- 修复 `0.6.2` 加入兼容协议房间错误要求新协议消息 ID，以及桌面房主开局消息被 JIT 内联绕过位宽补丁造成客机解码错误、房主等待的问题。
- 修复新协议房主昵称同步竞态；MOD 预检弹窗跟随大厅主题，并去除重复的取消按钮。

### Compatibility

- 同房玩家统一更新客户端 `0.6.3` 并完整重启游戏；wire 协议不变，tail 房间 `minimumClientVersion` 保持 `0.6.2-alpha.1`。
- lobby-service 相对 `0.6.2` 仅版本号同步，已有 `0.6.2` 服务端无需为本次存档修复升级；正式 Release 可能被已启用自动更新的节点采纳。
- 不能自动恢复已被旧版本覆盖且没有备份的原协议记录。更新前请备份游戏存档与联机配置。

### Validation and known issues

- `0.6.3-alpha.3` 在 Mac Steam + Android AVD、游戏 `0.111.0`、魔仙堡测试服完成两种协议的首怪、SL 后下一房间及保存退出后读档；新协议携带 RitsuLib `0.5.13`，未出现协议降级。本正式版保持该候选的行为实现。
- 实测出现两次严重丢包后断线，具体网络根因尚未确定；另有候选连接切换时误报 `ModMismatch`，自动重试后成功。握手绑定生命周期是日志与代码分析推测的原因，尚未经故障注入验证。本版未修复这些问题，核心回归通过不代表整体验收全程无异常。

## [0.6.3-alpha.3] - 2026-09-23

`0.6.3-alpha.3` 本地候选版，尚未公开发布。客户端与 lobby-service 版本号同步；修复均在客户端，服务端仅版本号变化，不改 wire 协议，tail 房间 `minimumClientVersion` 仍为 `0.6.2-alpha.1`。

### Fixed

- 多人续局恢复时严格读取原房间冻结的协议选择。原生载入按钮与快速载入入口在游戏建房前校验绑定；绑定缺失、字段不完整或协议校验失败时停止建房并提示恢复配置，避免把新协议存档静默变成“兼容旧版 Mod”房间；确实由旧版 schema 0/1 创建的房间继续按旧协议恢复。
- 存档事件、房间关闭后的延迟保存和“重开一局”写入使用原房间冻结的协议，并按存档键或当前网络会话校验归属，避免在保存时写入推测出的旧协议。
- 配置文件改为先写同目录临时文件、保留上一份有效备份；主文件损坏时恢复备份并保存损坏副本。主文件与备份都不可用时进入只读保护并阻止联机，仍可打开大厅导出诊断，不会用空配置覆盖续局绑定。

## [0.6.3-alpha.2] - 2026-09-19

`0.6.3-alpha.2` 预发布（仅 GitHub pre-release，不更新 Steam 创意工坊；当前正式版仍为 `0.6.2`）：客户端与 lobby-service 版本号同步为 `0.6.3-alpha.2`。修复在客户端，lobby-service 仅版本号变化，不改 wire 协议，tail 房间 `minimumClientVersion` 保持 `0.6.2-alpha.1`。

### Fixed

- 修复 `0.6.1` 起桌面端（Windows/macOS）作房主、协议选「兼容旧版 Mod」（compat_4_5_v1）时开局后客机解码乱码、房主永久等待的回归：`native_bus_v1` 桌面 seam 把 `NetMessageBus.SerializeMessage<T>` 闭合实例化替换为全优化 DynamicMethod，RyuJIT 会把 `LobbyBeginRunMessage.Serialize` 等小结构体方法按原始 IL 内联进去，绕过挂在具体方法上的 compat 位宽 transpiler，导致房主按原版位宽（3 bit 玩家列表 / 2 bit slotId）写 begin-run，而客机按 compat 位宽（5 bit / 4 bit）读取。现桌面端在 compat 活动时于消息总线边界重新挂回强制 prefix（0.6.0 的既有机制），由 prefix 显式按 `GetActiveLobbyListBitWidth()` 写出 begin-run 与 join-response（后者同为 seam 目标且携带 `playersInLobby`，一并处理），线上字节不再依赖 JIT 内联决策；tail_v1 与无活动 profile 时 prefix 直接放行走原路径（字节逐位不变），Android 路径不受影响（gshared 不挂闭合泛型，状态如实记为 `skipped_android`），补丁失败时明确 Warn 且 `beginRunMessageBusBoundary=` / `joinResponseMessageBusBoundary=` 诊断字段如实反映 applied / failed / skipped 状态。compat 强制路径命中时日志保留 `lobby begin-run forced at message-bus boundary players=…, lobbyListBits=…, bodyBytes=…`（join-response 同构一行）供实机核对。

## [0.6.3-alpha.1] - 2026-09-19

`0.6.3-alpha.1` 预发布（仅 GitHub pre-release，不更新 Steam 创意工坊；当前正式版仍为 `0.6.2`）：客户端与 lobby-service 版本号同步为 `0.6.3-alpha.1`。修复均在客户端，lobby-service 仅版本号变化，不改 wire 协议，tail 房间 `minimumClientVersion` 保持 `0.6.2-alpha.1`。

### Fixed

- 修复 `0.6.2` 客户端 100% 无法加入「兼容旧版 Mod」（compat_4_5_v1）房间：加入流程曾无条件校验 join 响应的 `hostNativeBusTypeId`，而服务端对旧协议房间的既定合同从不携带该字段，导致加入后立即以 `lan_type_id_mismatch` 终止。现改为按 profile 校验：仅新协议（tail_v1）房间缺失/越界该字段才拒绝，旧协议房间不再要求；`protocolFlowNonce` 两种 profile 仍都必填（服务端对所有房间下发），tail_v1 的严格性不变。
- 修复新协议（tail_v1）房间里部分加入方看到房主名字显示为原版回退名 “Test Host” 的竞态：控制通道在 attach 之前预先连好时，房主广播的 `player_name_snapshot` 在加入方挂上处理程序之前到达而被静默丢弃，且此后不再有事件触发重播。现 attach 预连接控制通道后补发一次 `player_name_sync`（房主 upsert 后重播权威 snapshot），同时用 join 响应自带的房主名字先行播种本地名字目录（房主 ENet netId 恒为 1），两条路径互为兜底；随后到达的权威 snapshot 仍会整体覆盖播种值。
- 加入前 MOD 预检弹窗现在跟随大厅主题：此前切换到「午夜玻璃」或「SaaS 简洁」后，该弹窗及其列表行仍以街机配色与方角硬阴影弹出。街机主题保持原有外观不变；其他主题下弹窗改用不透明底色以保证小字可读，复选框改为随调色板着色（引擎默认的深灰图标在深色主题下几乎不可见），主按钮图标改用主按钮前景色。
- 预检弹窗在只剩「取消」一个可执行动作时不再并排显示两个相同的「取消」按钮。

### Added

- `scripts/publish-steam-workshop.sh`：创意工坊发布脚本。steamcmd 在独立的 `~/.steamcmd-home` 下运行，登录令牌不再被 Steam 桌面客户端重写 `config.vdf` 时清空；内容包与描述分两次推送，推送前拦截英文双引号、超过 1300 字节的字段与未包含当前版本号的描述，推送后经公开接口核对线上 manifest。

## [0.6.2] - 2026-09-19

`0.6.2` 正式版：客户端与 lobby-service 同步定为 `0.6.2`，收敛 `0.6.2-alpha.1`、`0.6.2-alpha.2` 两个测试候选，以及其后的续局恢复修复、公共节点发现修复与大厅主题系统。发布说明见 `docs/RELEASE_NOTES_V0.6.2_ZH.md`。本版通过 GitHub Release（非 pre-release，已开启自动更新的 lobby-service 节点会自动升级到 `0.6.2`）与 Steam 创意工坊「游戏大厅」条目同步分发。相对 `0.6.1` 的核心变化是 `native_bus_v1` 的 `typeId` 改为**按对端寻址**，从架构上消除「两端消息注册表必须完全相同」这条隐含要求，跨端（PC ↔ 安卓）与「一端多装一个第三方 MOD」不再阻断加入；此外重做了选服列表排序、修复了续局恢复与公共节点发现，并新增大厅主题系统。

### Added

- 协议链路新增 `nativeBusTypeId`（0-255，整数）：建房 offer / join 请求 / join 响应（`hostNativeBusTypeId`）/ 控制通道 envelope（`peerNativeBusTypeId`）四段透传，轨道与 `protocolFlowNonce` 完全一致；`peerNativeBusTypeId` / `nativeBusTypeId` 列入控制通道中继保留字段，客户端不可伪造。
- 客户端 `NativeFlow` 记录每对端的 `PeerNativeBusTypeId`，发送时按对端寻址；取不到有效对端 ID 一律结构化失败 `lan_type_id_mismatch`，绝不静默回退本机 ID。
- 服务端公开接口新增版本号字段：`/probe` 的 `capabilities.serviceVersion` 与 `/peers/metrics` 的 `serviceVersion`（值为 lobby-service 版本，读不到输出 `unknown`）；未升级的旧服务端靠 `/probe` 能力字段推断版本档（`0.6.x（推断）` / `0.5.x（推断）` / `0.4.x 或更早（推断）`），metrics 报告的合法版本永远优先于推断。
- 选服行新增「服务端版本过旧」红色徽章与 tooltip 说明：版本档低于 0.6 的服务器明确标注「该服务器的 lobby-service 低于 0.6.0，当前客户端无法在此创建或加入房间。」（不禁止点击。）选服列表另新增结构化日志（`refresh:` / `render:` / `order:` / `closed:`，带窗口与轮次标识）供 E2E 自动核对。
- **大厅主题系统**：设置齿轮旁新增调色盘按钮，可在「街机复古」（默认，即原有像素风）、「午夜玻璃」（深色圆角毛玻璃面板，带亮边、内折射带与外发光环，夜空背景）与「SaaS 简洁」（浅色扁平，房间标签按语义配色）三套主题间切换，选择持久化为 `LobbyThemeId`。主题覆盖大厅总览、公告轮播、选服窗口、选择对话框、房间管理面板与大厅风格聊天；局内 HUD 有意保持原样。
- 启动自检得出终局裁决后补打一次 `native_bus: ready local_type_id=… registry_fingerprint=…` 诊断行（同一裁决只打印一次），修复该行此前从不出现的问题。

### Changed

- **发送语义**：`typeId` 是接收方本地消息表的下标而非全局身份——发送端线头字节与帧内 `localTypeId` 改写**对端声明的 id**；外层帧版本 `ver` 由 `1` 升为 `2`（`ver != 2` ⇒ `lan_native_frame_invalid` 结构化拒绝）。接收路径校验不变（线头字节 == 帧内 localTypeId == 本机 id）。
- **撤除 registry fingerprint 主门禁**：`lan_registry_fingerprint_mismatch` 不再拒绝加入，指纹降级为诊断值；指纹仍必须携带且格式合法（`lan_registry_fingerprint_required` 保留），`/mod-preflight` 不再据此快速失败。tail_v1 创建与加入新增必填 `nativeBusTypeId`，缺失 / 越界复用 `lan_registry_fingerprint_required`（文案区分）。
- `native_bus_v1` 的 `minimumClientVersion` 升至 `0.6.2-alpha.1`：`0.6.1` 及更早客户端加入新协议房间得到明确的 426 `lan_client_version_too_old` 升级提示。
- **选服列表排序规则重做**：置顶 → 可达性 → 服务端大版本档（降序，未知最低）→ 真实延迟（升序，精确毫秒，每次探测取两次采样较小值）→ 地址。删除从未在生产写入的 `LastSuccessConnect` 排序条件与延迟容差档。
- **列表刷新不再跳动**：一轮刷新中每批探测结果只更新行内数据（保持当前顺序、新条目追加末尾），全部任务（含 Cloudflare 发现与全部探测）结束后只做一次最终重排；异常分支同样等待全部任务结束。
- 移除 tail 握手中遗留的 RitsuLib 安装状态相等校验（`offer.RitsuLibPresent != selection.RitsuLibPresent`），使 `0.6.1` 起宣称的「新协议房间不关心 RitsuLib」策略在冻结选择的校验路径上真正生效。
- 房间卡片在所有主题下新增悬停反馈。

### Fixed

- 修复 `0.6.1` 跨端（PC ↔ 安卓等）无法互相加入新协议房间（HTTP 409 `lan_registry_fingerprint_mismatch`）：根因是任何一端多装一个注册 `INetMessage` 的第三方 MOD（如 `Map Enhance Mod`）即触发全表指纹不一致，而该类 MOD 不影响 gameplay、对既有三项 MOD 检查完全隐形。按对端寻址后两表无需任何关系。
- 修复多人存档恢复房间后取消、再次点击「恢复大厅房间」无效并必须重启游戏的问题：载入页面每次关闭时清理本轮发布状态，快速取消重进时旧请求结束后会重新尝试当前这次恢复。
- 已取消的提示框结果不再写入存档绑定：对话框在其所属载入页面关闭之后才确认时，该结果直接丢弃，不会覆盖新打开的提示，也不会污染下一次恢复。
- 迟到的建房响应不再挂载已断开的主机：注册完成后若本地连接已断开，立即删除刚注册的房间并以「续局已取消，请重新恢复房间。」结束，不再让旧会话冻结在新会话之上。
- 修复点击房间卡片后要等到下一次自动刷新才高亮的问题：点击先抢到焦点、在 `gui_input` 之前就改掉了选中 id，导致 `SelectRoom` 跳过重建。
- 修复公共节点发现列表长期停更：Cloudflare Worker 的聚合器不再把 IP 直连地址选为采样对象（Workers 的 `fetch()` 到裸 IP 源站被 Cloudflare 自身以 1003 拒绝），采样池扩大为全部种子与全部历史条目中的域名节点；IP 直连大厅仍可经域名节点的 `/peers` 转述进入列表。

### Compatibility

- 同一房间所有成员必须统一使用客户端 `0.6.2`；安装或更新后必须完整重启游戏。
- tail 房间 `minimumClientVersion` 保持 `0.6.2-alpha.1`：`0.6.2-alpha.1` / `0.6.2-alpha.2` 客户端仍可加入 `0.6.2` 新协议房间；`0.6.1` 及更早客户端会被服务端以 426 `lan_client_version_too_old` 拒绝并提示升级，`0.6.1` 帧误达 `0.6.2` 客户端按 `lan_native_frame_invalid` 结构化拒绝。
- lobby-service `0.6.2` 与 `0.6.1` 不等价（新增 `nativeBusTypeId` 透传与 `serviceVersion` 字段），自建大厅需升级；本 Release 为非 pre-release，已开启自动更新的节点会自动升级。旧客户端忽略新增 `serviceVersion` 字段，行为不变。
- 兼容模式 `compat_4_5_v1` 房间完全不受影响，历史客户端互通规则不变。

## [0.6.2-alpha.2] - 2026-09-13

`0.6.2-alpha.2`：选服列表排序重做（版本优先 + 真实延迟）的预发布候选（GitHub-only pre-release，不更新创意工坊；真机 E2E 已通过）。发布说明见 `docs/RELEASE_NOTES_V0.6.2_ALPHA2_ZH.md`。客户端与 lobby-service 同步 `0.6.2-alpha.2`；本版不改 wire 协议，tail 房间 `minimumClientVersion` 保持 `0.6.2-alpha.1`，正式版仍为 `0.6.1`。

### Added

- 服务端公开接口新增版本号字段：`/probe` 的 `capabilities.serviceVersion` 与 `/peers/metrics` 的 `serviceVersion`（值为 lobby-service 版本，读不到输出 `unknown`）；未升级的旧服务端靠 `/probe` 能力字段推断版本档（`0.6.x（推断）` / `0.5.x（推断）` / `0.4.x 或更早（推断）`），metrics 报告的合法版本永远优先于推断。
- 选服列表新增结构化日志（`refresh:` / `render:` / `order:` / `closed:`，带 `dialog` 窗口与 `generation` 轮次标识），供 E2E 自动核对最终排序与不跳动断言。
- 选服行新增「服务端版本过旧」红色徽章与 tooltip 说明：版本档低于 0.6 的服务器明确标注「该服务器的 lobby-service 低于 0.6.0，当前客户端无法在此创建或加入房间。」（不禁止点击。）

### Changed

- **选服列表排序规则重做**：置顶 → 可达性 → 服务端大版本档（降序，未知最低）→ 真实延迟（升序，精确毫秒，每次探测取两次采样较小值）→ 地址。删除从未在生产写入的 `LastSuccessConnect` 排序条件与延迟容差档。
- **列表刷新不再跳动**：一轮刷新中每批探测结果只更新行内数据（保持当前顺序、新条目追加末尾），全部任务（含 Cloudflare 发现与全部探测）结束后只做一次最终重排；异常分支同样等待全部任务结束。
- 延迟探测改为每台服务器每次两级各最多两次采样取较小值；调用方取消后立即停止后续采样与回退请求。

### Compatibility

- 旧客户端忽略新增 `serviceVersion` 字段，行为不变；0.6.2-alpha.2 客户端与 0.6.0～0.6.2-alpha.1 服务端正常互通（推断为 0.6 档），与 0.5.x / 0.4.x 服务端排序靠后并标注「服务端版本过旧」。
- 不改任何 wire 协议、`protocolSelection`、`minimumClientVersion`、`tailV1MinimumClientVersion`；Cloudflare Worker、KV、节点网络均不变。

## [0.6.2-alpha.1] - 2026-09-08

`0.6.2-alpha.1`：native_bus 消息 ID 改为**按对端寻址**的预发布修复候选（GitHub-only pre-release，真机双实例 E2E 验收前不更新创意工坊）。发布说明见 `docs/RELEASE_NOTES_V0.6.2_ALPHA1_ZH.md`。客户端与 lobby-service 同步 `0.6.2-alpha.1`；tail 房间 `minimumClientVersion` 同升 `0.6.2-alpha.1`。正式版仍为 `0.6.1`。

### Added

- 协议链路新增 `nativeBusTypeId`（0-255，整数）：建房 offer / join 请求 / join 响应（`hostNativeBusTypeId`）/ 控制通道 envelope（`peerNativeBusTypeId`）四段透传，轨道与 `protocolFlowNonce` 完全一致；`peerNativeBusTypeId` / `nativeBusTypeId` 列入控制通道中继保留字段，客户端不可伪造。
- 客户端 `NativeFlow` 记录每对端的 `PeerNativeBusTypeId`，发送时按对端寻址；取不到有效对端 ID 一律结构化失败 `lan_type_id_mismatch`，绝不静默回退本机 ID。
- 启动自检得出终局裁决后补打一次 `native_bus: ready local_type_id=… registry_fingerprint=…` 诊断行（同一裁决只打印一次），修复该行此前从不出现的问题。

### Changed

- **发送语义**：`typeId` 是接收方本地消息表的下标而非全局身份——发送端线头字节与帧内 `localTypeId` 改写**对端声明的 id**；外层帧版本 `ver` 由 `1` 升为 `2`（`ver != 2` ⇒ `lan_native_frame_invalid` 结构化拒绝）。接收路径校验不变（线头字节 == 帧内 localTypeId == 本机 id）。
- **撤除 registry fingerprint 主门禁**：`lan_registry_fingerprint_mismatch` 不再拒绝加入，指纹降级为诊断值（双方值随工单 / 绑定记录）；指纹仍必须携带且格式合法（`lan_registry_fingerprint_required` 保留），`/mod-preflight` 不再据此快速失败。
- tail_v1 创建与加入新增必填 `nativeBusTypeId`（整数 0-255），缺失 / 越界复用 `lan_registry_fingerprint_required`（文案区分）；`native_bus_v1` 的 `minimumClientVersion` 升至 `0.6.2-alpha.1`，`0.6.1` 客户端加入新协议房间得到明确的 426 升级提示。
- capability digest 输入不包含 `nativeBusTypeId`（与 `registryFingerprint` 同为 selection 独立字段，不制造额外不兼容）。

### Fixed

- 修复 0.6.1 跨端（PC ↔ 安卓等）无法互相加入新协议房间（HTTP 409 `lan_registry_fingerprint_mismatch`）：根因是任何一端多装一个注册 `INetMessage` 的第三方 MOD（如 `Map Enhance Mod`）即触发全表指纹不一致，而该类 MOD 不影响 gameplay、对既有三项 MOD 检查完全隐形。按对端寻址后两表无需任何关系，第三方注册行为与本协议彻底解耦。

### Compatibility

- `0.6.2-alpha.1` ↔ `0.6.2-alpha.1` MOD 集合不同（含跨平台）可正常联机（本候选的目标）。
- `0.6.1` 客户端加入 `0.6.2-alpha.1` 房间：服务端 `minimumClientVersion` 拒绝（426 `lan_client_version_too_old`），提示升级；`0.6.1` 帧误达 `0.6.2` 客户端按 `lan_native_frame_invalid` 结构化拒绝。`0.6.2` 客户端 ↔ `0.6.1` 服务端行为与 0.6.1 相同（不回归）。compat_4_5_v1 房间完全不受影响。

## [0.6.1] - 2026-09-08

`0.6.1` 正式版：客户端与 lobby-service 同步定为 `0.6.1`，收敛 `0.6.1-alpha.1`~`alpha.5` 全部五个测试候选的改动。发布说明见 `docs/RELEASE_NOTES_V0.6.1_ZH.md`。相对 `0.6.0` 的核心变化是新协议房间的载体从「要求全员 RitsuLib presence 一致的 typed-sidecar」换成 **`native_bus_v1`**（游戏官方 MOD 消息注册通道），与是否安装 RitsuLib 完全无关；并修复了该切换过程中暴露的一系列联机与存档问题。

### Added

- `native_bus_v1` 载体：注册自定义 `INetMessage`（游戏官方 mod 消息机制，BaseLib 同用），协议容器经原版 ch0 FIFO 投递，零依赖 RitsuLib 运行时。
- registry fingerprint（`sha256:v1`）主门禁，置于 wire-cache 预检查之前；服务端与运行时补齐 `0.6.1` 全部错误码（`lan_legacy_carrier_unsupported`、`lan_registry_fingerprint_required/mismatch`、`lan_client_version_too_old`、`lan_native_frame_invalid`、`lan_type_id_mismatch`、`lan_extension_missing`），tail 拒绝码表与运行时失败不再退化为原版"模组不匹配"。
- 启动自检（消息注册表 ≤256、byte 映射唯一、BaseLib 128/129 冲突检测）与 `native_bus` 就绪诊断行；第三方 MOD 提前初始化消息注册表时自检挂起并延后重跑，不再误判为终局失败并把整个会话打入联机降级模式。
- `tail:` 诊断日志覆盖矩阵消息扣住 / 扩展帧到达 / 待发登记 / 扩展帧发送 / native flow 绑定·激活·延迟，以及存档持久化失败的 `save_binding: persist failed` 告警。
- `scripts/check-native-bus-migration.sh` 零引用门禁与 `scripts/abi-compare-sts2.sh` 双版本 ABI 对比。

### Changed

- **tail_v1 房间不再要求加入者与房主的 RitsuLib 安装状态一致**：`ritsulib_presence_mismatch` 门禁整条删除，`0.5.18` 事故状态（RitsuLib 已装但不可用）照常建房 / 加入。兼容模式 `compat_4_5_v1` 继续禁止 RitsuLib。
- 联机协议前端措辞收敛为「兼容旧版 Mod」/「新协议」；新协议房间不再展示 RitsuLib 相关标签，加入门禁提示改为版本要求。
- `minimumClientVersion` 升至 `0.6.1-alpha.1`；旧 `0.6.0` 客户端加入新协议房间会被 `lan_registry_fingerprint_required` 拒绝并提示升级，新客户端加入旧载体房间被 `lan_legacy_carrier_unsupported` 拒绝。
- 传输层待发扩展帧改为按内容前缀匹配（容忍第三方在发送前给包加 trailer）；配对屏障超时改为定时触发。

### Fixed

- **根因**：`0.6.0` 的 `tail_v1` 仍依赖 RitsuLib 的公开 typed-sidecar API，与 RitsuLib 0.5.18 共存时因 Harmony 优化编译内联小结构体 `Serialize` 方法，本 MOD 的容器生产钩子被绕过，扩展帧从未产生，表现为"进不去新协议房间"（握手后静默、10 秒被踢、或黑屏）。`native_bus_v1` 从架构上消除了这层依赖；桌面端序列化钩子改挂 `NetMessageBus.SerializeMessage<T>` 闭合实例化本身，不再受调用方内联影响。
- 修复新协议房间房主每次存档抛 `Unknown protocol carrier enum value 3`（`native_bus_v1` 载体在 `ToWireValue` 缺少 wire 值映射）：房间绑定从未写入，续局时误判为兼容房被 RitsuLib 门禁拒绝，QuickSL 等第三方存档后置 MOD 的重载流程被同一异常打断而断线。存档事件处理器新增异常兜底（`LanConnectSaveEventGuard`），MOD 内部持久化失败只记录告警，不再把异常抛进原版存档管线。
- 修复 0.111.0 上 roster slot 投影静默失效（玩家载荷改 struct 后按值写入器不可见）。
- `LobbyJoinTimeout` 列入可重试原因，中继候选失败后继续尝试直连候选。

### Compatibility

- 同一房间所有成员必须统一使用客户端 `0.6.1` 及以上；安装或更新后必须完整重启游戏。
- 新协议（`tail_v1` / `native_bus_v1`）房间与 `0.6.0` 及更早客户端不互通：`0.6.0` 客户端加入 `0.6.1` 新协议房间会被 `lan_registry_fingerprint_required` 拒绝并提示升级。兼容模式 `compat_4_5_v1` 房间不受影响，历史客户端互通规则不变。

## [0.6.1-alpha.5] - 2026-09-07

`0.6.1-alpha.5`：alpha.4 反馈修复——新协议房间房主每次存档抛 `Unknown protocol carrier enum value 3`，导致"中途保存退出后无法恢复进度开房"、续局被 RitsuLib 门禁拒绝，以及 QuickSL 多人快速 SL（其重载会触发存档）被同一异常打断。发布说明见 `docs/RELEASE_NOTES_V0.6.1_ALPHA5_ZH.md`。客户端与 lobby-service 同步 `0.6.1-alpha.5`（服务端代码与 alpha.2 相同，仅对齐版本号）；tail 房间 `minimumClientVersion` 仍为 `0.6.1-alpha.1`。

### Fixed

- 修复新协议房间房主每次存档抛 `Unknown protocol carrier enum value 3`（`native_bus_v1` 载体在 `ToWireValue` 缺少 wire 值映射），导致房间绑定从未写入、续局时误判为兼容房并被 RitsuLib 门禁拒绝（`ritsulib_not_allowed_in_compat_mode`）；存档事件处理器增加异常兜底（`LanConnectSaveEventGuard`），MOD 内部持久化失败只记录 `sts2_lan_connect save_binding: persist failed` 告警，不再把异常抛进原版存档管线。

## [0.6.1-alpha.4] - 2026-09-05

`0.6.1-alpha.4`：与 RitsuLib 0.5.18 共存时新协议房间无法加入（alpha.1 起全部“进不去房间”反馈）的根因修复，本机双实例（两端均装 RitsuLib）验证加入成功。发布说明见 `docs/RELEASE_NOTES_V0.6.1_ALPHA4_ZH.md`。客户端与 lobby-service 同步 `0.6.1-alpha.4`（服务端代码与 alpha.2 相同，仅对齐版本号）；tail 房间 `minimumClientVersion` 仍为 `0.6.1-alpha.1`。

### Fixed

- **根因**：RitsuLib 给 `NetMessageBus.SerializeMessage<InitialGameInfoMessage|LobbyBeginRunMessage|StateDivergenceMessage>` 打补丁后，Harmony 生成的优化编译体会把小结构体 `T.Serialize` 内联进去，本 MOD 挂在 `T.Serialize` 上的容器生产钩子被绕过，扩展帧从未产生（alpha.1 兼容房黑屏同机制）。桌面平台 9 个 tail 序列化钩子改挂 `NetMessageBus.SerializeMessage<T>` 闭合实例化（0.107.1 / 0.111.0 签名相同），安卓因 gshared 限制保持 `T.Serialize`；RitsuLib 先于本 MOD 加载并已占用该方法时，对 InitialGameInfo / LobbyBeginRun 逐类型回退旧钩子并告警（建议把 STS2 LAN Connect 排在 RitsuLib 之前）。
- 传输层待发扩展帧改为按内容前缀匹配（RitsuLib 的 NativeTrailer 发送前缀会把原版包换成加长 36 字节的新数组，旧的数组引用 + 精确长度匹配会失配）。
- 配对屏障超时改为定时触发，扩展帧缺失在 2 秒内以 `lan_extension_missing` 明确报错，不再沉默到房主 10 秒踢人。
- 新增 `tail:` 诊断日志（矩阵消息扣住 / 扩展帧到达 / 待发登记 / 扩展帧发送 / native flow 绑定·激活·延迟），便于反馈定位。

## [0.6.1-alpha.3] - 2026-09-05

`0.6.1-alpha.3`：两处 alpha.2 反馈修复——第三方 Mod 提前初始化消息注册表时启动误入联机降级模式；tail 拒绝码表补齐 0.6.1 七个错误码。发布说明见 `docs/RELEASE_NOTES_V0.6.1_ALPHA3_ZH.md`。客户端与 lobby-service 同步 `0.6.1-alpha.3`（服务端代码与 alpha.2 相同，仅对齐版本号）；tail 房间 `minimumClientVersion` 仍为 `0.6.1-alpha.1`。

### Fixed

- 修复 `0.6.1-alpha.2` 启动自检在第三方 Mod 提前初始化消息注册表（此时 `AssemblyInfo` 尚未就绪）时误判为终局失败、导致整个会话误入联机降级模式的问题：该场景下自检改为挂起并延后至首次联机会话补跑。`AssemblyInfo` 改经反射适配器访问，保证 0.107.1（无该类型）上 mod 仍可加载；新增 MemberRef 黑名单契约测试。
- tail 拒绝码表补齐 0.6.1 七个错误码（`lan_legacy_carrier_unsupported` 等 11..17，含 `lan_type_id_mismatch` / `lan_extension_missing`），运行时失败不再退化为原版“模组不匹配”；旧客户端收到 11..17 会解码为 `unknown_tail_rejection_N` 的通用协议失败，不会崩溃。

## [0.6.1-alpha.2] - 2026-09-02

`0.6.1-alpha.2`：协议措辞收敛为「兼容旧版 Mod」/「新协议」，并放开新协议房间的 RitsuLib 安装状态一致性门禁（GitHub-only pre-release，不更新创意工坊）。发布说明见 `docs/RELEASE_NOTES_V0.6.1_ALPHA2_ZH.md`。客户端与 lobby-service 同步 `0.6.1-alpha.2`；tail 房间 `minimumClientVersion` 仍为 `0.6.1-alpha.1`。**服务端需手动升级**（自动更新不接受 pre-release）。

### Changed

- 联机协议前端措辞重构：建房只区分「兼容旧版 Mod」与「新协议」；新协议描述为“通过官方 Mod 消息注册通道传输，需 0.6.1 及以上客户端；与是否安装 RitsuLib 无关”。房间卡片/详情改为「兼容旧版 Mod / 旧版协议 / 不支持 RitsuLib」与「新协议 / 官方通道」，新协议房间不再显示 RitsuLib 标签；加入门禁提示改为“需要游戏测试分支（0.111+）”。线上标识 `compat_4_5_v1` / `tail_v1` 不变。
- `LanConnectProtocolUiMessages` 补齐 0.6.1 新错误码的中文提示（`lan_legacy_carrier_unsupported`、`lan_registry_fingerprint_required/mismatch`、`lan_client_version_too_old`、`lan_native_frame_invalid`、`lan_type_id_mismatch`、`lan_extension_missing`）。

### Fixed

- 新协议（`tail_v1` / `native_bus_v1`）房间不再要求加入者与房主的 RitsuLib 安装状态一致：lobby-service `assertJoinerCompatible` 与客户端 `LanConnectProtocolSelection.Validate` 删除 `ritsulib_presence_mismatch` 门禁（兼容房继续禁止 RitsuLib；selection 与 capability digest 字段不变）。

## [0.6.1-alpha.1] - 2026-09-01

`0.6.1-alpha.1`：协议载体切换为 `native_bus_v1` 的首个测试候选（GitHub-only pre-release，真机 E2E 矩阵验收前不更新创意工坊）。发布说明见 `docs/RELEASE_NOTES_V0.6.1_ALPHA1_ZH.md`。客户端与 lobby-service 同步 `0.6.1-alpha.1`（tail 房间 `minimumClientVersion` 同值）。双版本 ABI 对比见 `docs/abi-reports/2026-09-01-native-bus/REPORT.md`。

### Added

- `native_bus_v1` 载体：注册自定义 `INetMessage`（游戏官方 mod 消息机制，BaseLib 同用），协议容器经原版 ch0 FIFO 投递；发送链三级（Serialize prefix 容器生产 → transport prefix/postfix 广播批次 → 专用发送出口），接收链按传输层 sender 配对屏障（2000ms 超时、引用身份旁挂表、缓冲释放上下文恢复）。
- registry fingerprint（`sha256:v1`）主门禁：创建侧房间分配前必填，加入侧挂工单签发路径；门禁链 presence → carrier → fingerprint → minimumClientVersion 置于 wire-cache 预检查之前。`/mod-preflight` 降为只读 UX 投影。
- 服务端五步门禁新错误码：`lan_legacy_carrier_unsupported`、`lan_registry_fingerprint_required`、`lan_registry_fingerprint_mismatch`、`lan_client_version_too_old`；运行时 `lan_native_frame_invalid`、`lan_type_id_mismatch`、`lan_extension_missing`。
- 启动自检（注册表 ≤256、byte 映射唯一、BaseLib 128/129 冲突检测）与 `native_bus` 就绪诊断行。
- `scripts/check-native-bus-migration.sh` 零引用门禁与 `scripts/abi-compare-sts2.sh` 双版本 ABI 对比（显式 fixture/SHA-256/工具版本参数）。

### Changed

- tail_v1 房间一律 native 载体，**完全忽略 Ritsu presence 与 sidecar 可用性**（0.5.18 事故状态照常建房/加入）；与 RitsuLib 共存改为零交叠，运行时依赖归零。
- `minimumClientVersion` 升至 `0.6.1-alpha.1`；旧 0.6 客户端加入新 tail 房间被 `lan_registry_fingerprint_required` 拒绝并提示升级；新客户端加入旧载体房间被 `lan_legacy_carrier_unsupported` 拒绝。compat 房间沿用旧合同。
- 桌面泛型补丁计划及其回滚入口删除；全平台统一 16 步非泛型计划（新增 dispatch barrier），禁止 `SetBufferMessages` 补丁目标。

### Fixed

- 修复 0.111.0 上 roster slot 投影静默失效的预存缺陷（玩家载荷改 struct 后按值写入器不可见；slot 写入器改为 byref）。
- `LobbyJoinTimeout` 列入可重试原因：中继候选失败后继续尝试直连候选（0.5.18 事故中 3 个直连候选从未被尝试）。


## [0.6.0] - 2026-08-25

`0.6.0` 正式版：客户端与 lobby-service 同步定为 `0.6.0`，收敛 `0.5.6-rc1`~`rc4` 与 `0.6.0-alpha.1`~`alpha.9` 全部测试候选。发布说明见 `docs/RELEASE_NOTES_V0.6.0_ZH.md`。客户端与服务端产物通过 GitHub Release 分发，Steam 创意工坊条目「游戏大厅」（`3749766330`）同步更新到 `0.6.0`（此前停留在 `0.5.5`）。

### Added

- 双协议房间：建房显式选择 `compat_4_5_v1` 或 `tail_v1`，并冻结 carrier、RitsuLib presence 与 capability digest。
- `WireCacheSignatureV1` 加入前线上编码校验：比较四张 ModelId net-id 表与四个编码位宽，真实不一致在 ticket 与 join request 两道关卡拒绝，签名缺失时 fail-open。
- 与存档槽位分离的安装级 credential 与绑定到当前占用者的 kick handle。
- 启动诊断：初始化阶段、稳定 patch ID、`mod_load_order` 事件、程序集指纹与回滚结果写入私有 JSONL、原子哨兵与普通游戏 / logcat 日志。

### Changed

- Tail 补丁全平台默认使用 15 步 `non_generic_v2` 非泛型计划；`desktop_generic_v1` 保留为紧急回滚分支（`STS2_LAN_CONNECT_TAIL_PLAN=desktop_generic_v1`）。线上字节格式不变。
- 发布默认兼容配置为 `strict`；relaxed 仅作为显式选项，不能跳过真实线上编码或游戏版本不一致。
- lobby-service 版本从 `0.6.0-alpha.6` 对齐为 `0.6.0`，**代码无功能差异**；本 Release 附带 `sts2_lobby_service.zip`，已开启自动更新的节点会自动从 `0.5.4` 升级到 `0.6.0`。

### Fixed

- 修复自 alpha.1 起存在的 MOD 加载顺序竞态导致「安装/更新后大厅不显示」：RitsuLib 先初始化时其泛型声明补丁毒化闭合泛型目标，本 MOD 协议补丁抛 `InvalidProgramException` 并中止初始化。旧版「关 RitsuLib 再开」的绕过办法不再需要。
- 协议补丁失败改为降级模式：大厅可见可浏览，建房 / 加入 / 续局发布被拒绝，并通过原生弹窗告知 `protocol_patch_conflict` 原因与恢复方法。
- 修复房主端把客机昵称显示为数字平台 ID；大厅认证身份会刷新原生等待页与局内玩家列表。
- 修复自动 SL 后「重开一局」时旧网络服务与协议租约导致客机无法返回；双方清理已断开的 `RunManager.NetService`，客机按原槽位自动加入。
- 修复 SL/读档绑定持久化丢失 profile、carrier、RitsuLib presence、WireCache 签名与 capability digest 导致协议协商错误的问题。
- 修复 lobby-service 改变区分大小写的 Base64URL WireCache 签名导致 `capability_digest_mismatch` 的问题。
- 修复 Android 开局加载超过房间心跳窗口时，服务端误删仍有活跃房主的中继并断开客机的问题。
- 修复 Tail 房主控制通道缺少客户端版本与 capability digest 导致房间消息与控制绑定无法建立的问题。
- 修复「放弃多人存档」确认弹窗按钮被裁切成一条红线的问题。
- 修复槽位接管后踢出误封原槽位主人，以及 stale 操作跟随槽位落到新占用者的问题。

### Removed

- 删除 `0.5.6-rc4` 对 RitsuLib 私有 Harmony postfix 的卸载、直接调用与恢复桥；不再访问 RitsuLib 私有 patch state。

### Compatibility

- 同一房间所有成员必须统一使用客户端 `0.6.0`；安装或更新后必须完整重启游戏。
- macOS 与 Android 的 RitsuLib 路径要求官方 v0.5.13 及以上；混合 RitsuLib presence 在 ticket 与 transport 前拒绝。
- direct-IP 只支持兼容模式；历史 `0.3.x`-`0.5.x` 客户端互通不在发布门禁范围内。

### Verification

- 维护者真机验收全部通过：桌面 Windows、桌面 macOS、Android，以及含官方 RitsuLib 的联机（任意加载顺序）。
- `RITSULIB_ASSEMBLY=<官方 RitsuLib dll> ./scripts/verify-release.sh` 全绿：lobby-service 检查与测试、ProtocolPlanTests、客户端 xUnit 主套件、GdUnit 运行时套件（真实 `sts2.dll` 与官方 RitsuLib 程序集）。
- golden vector 在 `non_generic_v2` 与 `desktop_generic_v1` 两套计划下逐字节一致，6 项位宽 transpiler 同时应用时同样一致。

## [0.6.0-alpha.9] - 2026-08-23

客户端 `0.6.0-alpha.9` 修复「安装/更新后大厅不显示」；lobby-service 继续使用 `0.6.0-alpha.6`。

### Fixed

- 修复自 alpha.1 起存在的 MOD 加载顺序竞态：RitsuLib 先初始化时其泛型声明补丁会毒化闭合泛型目标，本 MOD 协议补丁随之抛 `InvalidProgramException`，初始化中止、大厅 UI 从未安装。
- Tail 补丁全平台默认改用 `non_generic_v2` 非泛型计划（15 步，无闭合泛型目标）；线上字节格式不变，golden vector 在两套计划下逐字节一致。
- begin-run 的 message-bus boundary 前缀仅在旧 `desktop_generic_v1` 计划下启用，修复桌面无 RitsuLib 时开局消息丢失 Tail 容器的问题。
- 协议补丁失败改为降级模式：大厅 UI 照常安装可浏览，建房 / 加入 / 续局发布被拒绝，并通过游戏原生弹窗告知 `protocol_patch_conflict` 原因与恢复方法。

### Diagnostics

- 新增 `mod_load_order` 启动事件，记录 RitsuLib 等外部 MOD 是否先于本 MOD 打补丁；补丁失败事件附带目标的外部 owner 列表。

## [0.6.0-alpha.8] - 2026-08-20

客户端 `0.6.0-alpha.8` Android gshared 非泛型补丁与启动诊断候选；lobby-service 继续使用 `0.6.0-alpha.6`。

### Fixed

- Android Tail 出站链路改用固定 15 项 `android_non_generic_v2` 补丁计划，9 个具体消息 serializer 与所有 hook 均在应用前验证为非泛型，避免向 gshared 注册闭合泛型 Harmony 目标。
- concrete serializer 在已绑定 writer 上复用既有 Tail 投影与字节格式；writer/header 不匹配、sidecar 重复消费和 transport 失败均 fail closed，并终止整个活动 binding，避免不同 peer 进入分裂协议状态。
- RitsuLib v0.5.13 sidecar 按真实 peer 与 vanilla 包交错发送并保持 sidecar-before-vanilla；定向发送不再可能退化为向全部已绑定 peer 广播。
- 补丁 dispatcher 在失败时只回滚本 MOD owner，并始终通过原始异常堆栈重抛首因，即使回滚自身失败也不会覆盖产品错误。

### Diagnostics

- `Entry.Init` 的 10 个阶段以及每个稳定 patch ID 都同步记录到私有 JSONL、原子 sentinel 与普通游戏/logcat 日志，包含耗时、目标/钩子签名、程序集指纹和脱敏异常指纹。
- 初始化期间临时启用 Harmony DEBUG、私有 `harmony.log` 与 `DMDDumpTo`，结束后恢复原有全局状态；不设置 `DMDType` 或 `DMDDebug`。
- 完成启动后保留最近 3 个诊断 session，并按 64 MiB 总量清理旧证据；诊断写盘、hash 或清理失败不会改变补丁结果。

### Compatibility

- 非 Android 环境继续使用既有 30 项 `desktop_generic_v1`，协议字节、standalone Tail 与官方 RitsuLib v0.5.13 typed-sidecar 行为不变。
- 同一房间所有成员必须统一安装客户端 `0.6.0-alpha.8`；lobby-service 继续使用 `0.6.0-alpha.6`，Steam Workshop 继续停留在 alpha.7。
- 本版仅作为 GitHub Pre-release 诊断候选。原失败 Android 设备尚未完成连续冷启动复测，因此修复状态保持 `PENDING`，不宣称已解决。

### Verification

- 发布门禁通过 lobby-service 607 项、独立 patch-plan xUnit 7 项、客户端主 xUnit 1123 项（另有 1 项既有原型测试跳过）和真实 `sts2.dll`/官方 RitsuLib v0.5.13 的 GdUnit 371 项。
- Android standalone 的 9 类完整消息与既有 golden vector 逐字节一致；Ritsu transport 覆盖三人广播、定向发送、Reset、重入、错配、重复 peer 及 sidecar/vanilla 失败后的全 binding 断开。

## [0.6.0-alpha.7] - 2026-08-18

客户端 `0.6.0-alpha.7` 玩家昵称与 RitsuLib 自动 SL 重开返回修复测试版；lobby-service 继续使用 `0.6.0-alpha.6`。

### Fixed

- 房主端在原生多人等待页和局内玩家列表中会立即应用大厅认证的玩家昵称，不再把客机显示为数字平台 ID。
- 玩家控制绑定与 ENet 连接无论先后到达，都只会在两者均就绪后激活 RitsuLib sidecar，避免首包竞态和旧会话状态误用。
- 房主重开时保留当前续局的协议租约，并在返回主菜单后清理 `RunManager.NetService` 中已断开的旧房主服务，避免重新发布时短暂退回兼容协议。
- 客机收到 `restart_prepare` 后同样清理旧客户端服务，随后按原存档槽位自动发现并加入房主新发布的房间。
- 房主在线玩家集合的读取改为一致快照，避免控制通道、断线回调与心跳并发时观察到不完整名单。

### Compatibility

- 本版只更新客户端，不改变 lobby-service API、房间协议或 Relay；自建服务端已经运行 `0.6.0-alpha.6` 时无需再次部署。
- 同一房间所有玩家必须统一安装客户端 `0.6.0-alpha.7` 并完整重启游戏；Ritsu 模式统一使用官方 RitsuLib v0.5.13。

### Verification

- 最终客户端候选在 Android Studio 管理的 Android 15 ARM64 AVD 与以 `--force-steam=off` 启动的 macOS 客户端上完成官方 RitsuLib v0.5.13 端到端验收。
- 房主端确认客机昵称“鬼神易”在原生载入页正确显示；双方进入同一存档后，从房间管理执行“重开一局”，客机自动返回并加入新房间，双方再次载入同一第 2 层战斗。
- 发布门禁通过 lobby-service 607 项、客户端 xUnit 1116 项（另有 1 项既有原型测试跳过）和 GdUnit 357 项；精确 alpha.7 发布字节将在上传前再次执行同一双端门禁。

## [0.6.0-alpha.6] - 2026-08-18

客户端与 lobby-service `0.6.0-alpha.6` Android 启动、存档确认弹窗和活跃中继生命周期修复测试版。

### Fixed

- Android gshared 环境不再安装 `NetMessageBus.SerializeMessage<LobbyBeginRunMessage>` 的闭合泛型 Harmony wrapper。该边界补丁只用于桌面端保护 RitsuLib 尾部；Android 保留 6 个必需线上位宽补丁，避免兼容初始化中止后主页缺少“联机大厅”。
- Tail 出站消息不再把闭合后的泛型 `SerializePrefix<T>` 注册为 Harmony 前缀，而是为 9 种真实消息注册非泛型具体方法；RitsuLib v0.5.13 在 Android 执行 3 个动态补丁时不再触发 Mono `method-to-ir` 原生断言。
- “放弃多人存档”确认弹窗为选项滚动区保留最小可视高度，横屏与竖屏下的“删除存档”危险操作按钮不再被裁切成一条红线。
- 必需序列化补丁安装失败时，日志会保留回滚前的成功数与失败数，不再误报 `applied=0` / `failed=0`。
- lobby-service 清理心跳超时房间时会保留仍有已认证活跃房主的中继会话，避免 Android 开局加载超过心跳窗口后误删房间、释放中继并断开已进入游戏的客机。中继自身的空闲超时仍负责最终回收。
- Tail 房主控制通道现在携带建房时冻结的客户端版本与 capability digest，不再被服务端以 `capability_digest_mismatch` 拒绝；房间聊天、玩家控制绑定和相关平台消息可正常建立。

### Investigation

- 用户 macOS 日志中的首次建房请求与第二次成功请求使用相同的 `tail_v1`、客户端版本和 WireCache capability。首次失败为 HTTP 响应提前结束，第二次相同请求返回 `201`；公告请求也正常返回 `200`。没有证据表明这是协议摘要不一致，因此本版不加入可能重复建房的盲目 POST 重试。
- 在 Android 启动器明确显示 RitsuLib v0.5.13 与 LAN Connect `2/2 Enabled` 的复现中，Ritsu 的 3 个动态补丁会重新编译 LAN Connect 已注册的 `SerializePrefix<T>`，随后 Mono 在 `method-to-ir.c:7969` 触发原生断言。改为具体前缀后，日志已出现 `Shared framework initialization complete`、Ritsu 初始化完成、LAN Connect runtime ready，并正常显示“游戏大厅”。

### Compatibility

- 所有同房玩家应统一使用客户端 `0.6.0-alpha.6` 并完整重启游戏。
- lobby-service 必须同步升级到 `0.6.0-alpha.6` 并重启，旧服务端仍可能在移动端开局加载期间误删活跃中继。

### Verification

- 最终候选客户端与服务端包在 Android Studio 管理的 Android 15 ARM64 设备和以 `--force-steam=off` 启动的 macOS 客户端上完成官方 RitsuLib v0.5.13 全流程互联：建房、加入、ready、begin-run、进入地图、约 2 分钟持续中继、SL 冷启动、原槽位重连和再次进入地图。
- 发布门禁通过 lobby-service 607 项、客户端 xUnit 1107 项（另有 1 项既有原型测试跳过）和 GdUnit 356 项；确定性打包验证通过。

## [0.6.0-alpha.5] - 2026-08-17

客户端与 lobby-service `0.6.0-alpha.5` WireCache capability digest 修复测试版。

### Fixed

- 修复 alpha.4 服务端虽保留 `wireCacheSignature` 原始大小写、却仍在计算 capability digest 时将签名转为小写的问题。真实 Base64URL 签名包含大写字符时，建房响应会因此自相矛盾并被客户端拒绝。
- alpha.5 客户端接受 alpha.4 服务端产生的旧式小写签名摘要，避免服务端滚动升级期间继续出现 `capability_digest_mismatch`；其他摘要不一致仍然拒绝。
- 新增包含真实混合大小写 WireCache 签名的跨运行时 digest fixture，防止仅用全小写测试值再次漏检。

### Verification

- macOS 使用 `--force-steam=off` 启动 alpha.5 客户端，对本地 alpha.5 完整 lobby-service 分别完成 `compat_4_5_v1` 与 `tail_v1` 普通建房；服务端返回原始混合大小写签名及对应 canonical digest。
- 同一客户端从真实多人存档执行 SL/读档，成功按冻结协议重新发布房间，未再出现“联机协议不支持”。
- macOS 官方 RitsuLib v0.5.12 复现启动后黑屏；升级到官方 v0.5.13 后完整启动并成功创建 `tail_v1` 房间，服务端使用 `ritsulib_sidecar_v1`，客户端绑定为 `Host, netId=1`。Android v0.5.13 尚未完成实机验证。
- 正式发布包仅在本地完整服务端端到端验证和全部自动化门禁通过后生成；生产服务器不作为发布前测试环境。

## [0.6.0-alpha.4] - 2026-08-16

客户端与 lobby-service `0.6.0-alpha.4` SL 协议身份修复测试版。

### Fixed

- 修复保存房间绑定时只保留基础字段、静默丢失 profile、carrier、RitsuLib presence、WireCache 签名与 capability digest，导致 SL/读档重新发布时协商成错误协议的问题。
- 续局重新发布会优先复用存档冻结的协议选择；无已保存选择时按当前 RitsuLib presence 选择安全的兼容或 Tail fallback。
- lobby-service 不再把区分大小写的 Base64URL WireCache 签名转为小写；客户端比较旧服务返回值时保持兼容，避免对已部署服务产生 `capability_digest_mismatch`。

### Verification

- 新增协议绑定完整持久化与续局发布选择回归测试。
- macOS 使用 `--force-steam=off` 真实读取先前失败的多人存档并重新发布，Android 无 Ritsu 客户端成功以原槽位加入，服务端显示 2 个已连接存档槽位。
- macOS 官方 RitsuLib v0.5.12 完成 415/415 核心补丁与 3/3 动态补丁并成功创建 `tail_v1` 房间，sidecar 绑定为 `Host, netId=1`。
- Android 官方 RitsuLib v0.5.12 仍在自身 `ApplySerializePatches` 初始化阶段失败；本版不宣称 Android Ritsu 可用。

## [0.6.0-alpha.3] - 2026-08-16

客户端 `0.6.0-alpha.3` RitsuLib 联机时序修复测试版；lobby-service 继续使用 `0.6.0-alpha.1`。

### Fixed

- RitsuLib 客户端会话不再于 ENet 连接前以 `netId=0` 完成首次绑定。客户端现在先准备 LAN sidecar 流，待 `ConnectToHost` 成功并分配真实玩家 ID 后再激活 RitsuLib 会话和主机可达状态。
- SL/房主重开时，加入者返回主菜单后即使复用的是已经创建过的多人子菜单，也会显式启动自动重连，不再因缓存节点不重复触发 `_Ready` 而静默停在主菜单。

### Verification

- 新增连接初始化顺序回归测试，约束 RitsuLib 会话激活必须发生在 ENet 连接成功之后。
- 新增缓存多人子菜单的重连导航回归测试。
- 现场 `0.6.0-alpha.2` 日志已确认大厅 API、票据、Relay、ENet 和原版握手均成功，剩余阻塞点为 RitsuLib `Session bound ... netId=0`。

## [0.6.0-alpha.2] - 2026-08-16

客户端 `0.6.0-alpha.2` 联机修复测试版；lobby-service 继续使用 `0.6.0-alpha.1`，本次不改变服务端 API、中继或房间协议。

### Fixed

- RitsuLib sidecar 连接改用 ticket 分配的真实玩家 ID，不再在 ENet 连接建立前把本地 ID 绑定为 `0`。
- 房主首个游戏信息早于控制通道绑定时先暂存 sidecar，并在可信绑定到达后补发，避免加入者长期停在“等待初始游戏信息”。
- SL/读档续局重新发布房间时复用存档冻结的游戏版本与 WireCache 签名，包括合法的空签名，避免创建成功后因 `capability_digest_mismatch` 自行删除房间。

### Changed

- LAN 调试建房模式选择器和大厅建房协议选择改为更大的触控友好弹窗，并为未解锁模式显示明确提示。

### Verification

- 客户端 xUnit：1086 通过，1 个既有原型测试跳过。
- Godot/GdUnit（含真实 RitsuLib 程序集）：354 通过。
- lobby-service：TypeScript 检查通过，604 项测试通过。

## [0.6.0-alpha.1] - 2026-08-16

客户端与 lobby-service `0.6.0-alpha.1` 双协议测试候选同步准备。

### Added

- 客户端与 lobby-service 同步新增 `compat_4_5_v1` / `tail_v1` profile、不可变 protocol selection、capability digest 和结构化协议错误。
- `tail_v1` 在无 RitsuLib 房间使用 standalone carrier，在全员 RitsuLib 房间使用公开 typed-sidecar carrier。
- RitsuLib presence 必须同质；两个 mismatch 方向与 sidecar readiness 失败都在 ticket/transport 前 fail closed。

### Changed

- 兼容模式固定使用 `4/5-bit`，新协议保持原版 `2/3-bit` 主体并以 LAN protocol v1 携带完整 roster。
- direct-IP 在 alpha.1 中仅支持兼容模式。
- 历史客户端真实互通、抓包与 fixture 不属于本 alpha 的验收门禁。

### Removed

- 删除 RC4 对 RitsuLib 私有 Harmony postfix 的卸载、调用与恢复桥；不再访问 RitsuLib 私有 patch state。

### Verification

- Android/macOS 无 Ritsu `tail_v1` 已在游戏 v0.111.0 完成真实建房、加入、准备、开局与首个 Neow 同步状态。
- 官方 RitsuLib v0.5.12 在 Android 初始化自身 `ApplySerializePatches` 时失败并黑屏；全 Ritsu Android 路径在本测试版明确为 NO-GO，LAN Connect 保持 fail-closed 且不维护 RitsuLib 分支。

## [0.5.6-rc4] - 2026-08-12

客户端 `0.5.6-rc4` 测试候选发布；lobby-service 继续使用 `0.5.6-rc1`，本次不改变服务端 API、中继或控制协议。

### Fixed

- （客户端）修复 RC3 在安装 RitsuLib 时启动失败的问题。现场日志确认 LAN Connect 在同一个闭合泛型 `NetMessageBus.SerializeMessage<LobbyBeginRunMessage>` 上叠加 Harmony prefix 时触发 `InvalidProgramException`，导致 7 个必需线协议补丁只安装 6 个后全部回滚，客户端从未进入大厅联机流程。
- （客户端）安装 LAN begin-run prefix 前精确卸载 RitsuLib 的对应 postfix，并在 LAN 按 5-bit 玩家列表完成消息体后直接调用已验证的 RitsuLib 尾数据写入函数。这样保留运行数据尾部，同时避免 Harmony 重新组合两个闭合泛型补丁。
- （客户端）兼容初始化失败时恢复 RitsuLib 原 postfix 及其 owner、优先级和排序约束，避免客户端停留在半补丁状态。

### Verification

- 新增真实 Harmony 闭合泛型补丁组合、精确卸载、无关 postfix 保留与回滚恢复测试。
- 使用实际 RitsuLib `SerializePatch<LobbyBeginRunMessage>.Postfix` 验证跨程序集私有方法可绑定到兼容桥。
- 正常启动日志应包含 `patches applied=7, failed=0` 和 `ritsuTailBridge=True`；开局发送时应包含 `ritsuTail=True`，且不再出现 `InvalidProgramException`。

### Compatibility

- 所有同房玩家应统一使用客户端 `0.5.6-rc4` 并完整重启游戏。lobby-service 继续使用 `0.5.6-rc1`，无需重复部署。

## [0.5.6-rc3] - 2026-08-11

客户端 `0.5.6-rc3` 测试候选发布；lobby-service 继续使用 `0.5.6-rc1`，本次不改变服务端 API、中继或控制协议。

### Fixed

- （客户端）RC2 已让 RitsuLib opcode `16/17` sidecar 握手完整交换，但现场日志仍显示房主开始运行后等待战斗同步、客机继续停留在大厅。根因是 RitsuLib 先补丁并编译了闭合泛型 `NetMessageBus.SerializeMessage<LobbyBeginRunMessage>`，使开始游戏消息继续使用原版 3-bit 玩家列表，而扩容后的接收端按 5-bit 解码。
- （客户端）在消息总线边界按当前协议位宽序列化 `LobbyBeginRunMessage`，同时保留 RitsuLib postfix 追加的运行数据尾部，避免一方黑屏、另一方停在等待页。

### Compatibility

- 开始游戏消息兼容补丁只在运行时结构与预期 schema 完全一致时启用；结构变化时会拒绝安装补丁并记录错误，避免静默发送损坏的数据。
- 所有同房玩家应统一使用客户端 `0.5.6-rc3`。lobby-service 继续使用 `0.5.6-rc1`，无需重复部署。

## [0.5.6-rc2] - 2026-08-11

客户端 `0.5.6-rc2` 测试候选发布；lobby-service 继续使用 `0.5.6-rc1`，本次不改变服务端 API、中继或控制协议。

### Fixed

- （客户端）修复 RitsuLib sidecar 在 LAN 大厅阶段使用尚未绑定的 `RunManager.NetService` 发送握手回执，导致回执实际未发出、房主开局黑屏而客机停在等待页的问题。
- （客户端）在托管加入与大厅运行期间持续驱动 RitsuLib 握手协商，使双方在准备和场景切换前完成 capability 交换；失败的加入流程会释放跟踪的网络服务。

### Compatibility

- 兼容桥通过反射按需启用，不新增对 RitsuLib 的编译或打包依赖；未安装 RitsuLib 时保持原行为。
- 已核对 RitsuLib `0.5.8` 的实际故障版本及当前 `0.5.10` 的相关方法结构。所有同房玩家应统一使用客户端 `0.5.6-rc2`。

## [0.5.6-rc1] - 2026-08-08

客户端与 lobby-service `0.5.6-rc1` 测试候选同步发布准备；两端版本特意对齐，便于玩家和服主核对 WireCache 签名与 binding-aware kick 支持。本版本不是正式版。

### Added

- （客户端）新增 `WireCacheSignatureV1`，对四张 ModelId net-id 表与四个编码位宽生成指纹；签名、位宽、表条目数及每个 MOD 的 `affects_gameplay` 标记写入调试报告和 `godot.log`。
- （服务端）建房方与加入方都提供有效签名时，在签发 join ticket 前拒绝真实线上编码不一致；签名缺失、格式非法或诊断失败一律 fail-open。
- （客户端）游戏握手在 join request 发出前再次检查签名；真实不一致即使在 relaxed 配置下也不能跳过，缺失或不可读仍允许加入。
- （客户端）续局来源改为 `lan` / `lobby` / 未知三态；未知来源显示一次性选择并持久化，旧 schema 中被错误写成 LAN 的存档会重新询问。
- （客户端/服务端）大厅新增与存档槽位分离的安装级 credential，以及绑定到当前控制占用者的 opaque kick handle。

### Changed

- （客户端）发布默认兼容配置由 `test_relaxed` 改为 `strict`，恢复原版 gameplay MOD / ID 数据库不一致检查；relaxed 只作为显式测试选项保留。
- （客户端/服务端）客户端与 lobby-service 版本同步为 `0.5.6-rc1`。客户端的新签名门禁和 binding-aware kick 需要配套服务支持。
- （客户端）旧 lobby-service 无法证明支持 binding-aware kick 时，不再发送可能误封存档槽位的服务端踢出请求；本地移出后明确告知房主目标未被封禁。

### Fixed

- 修复 `affects_gameplay: false` MOD 不进入原版 `idDatabaseHash`、却改变 ModelId net-id 表和位宽时，双方通过握手后黑屏或卡在等待页的问题。线上编码不同现在会在加入前明确拒绝。
- 修复 safe-load 给缺失绑定隐式写入 `hostChannel=lan`，以及存档修复删除绑定，导致续局回主菜单后无法发布房间的问题。
- 修复房主重开后队友看不到房间；该问题与续局绑定被误写/删除共用同一根因。
- 修复槽位接管后踢出当前占用者会永久拉黑原槽位主人，以及踢出通知可能按槽位路由到错误连接的问题。
- 修复列表绘制后发生槽位接管时，旧的踢出动作会跟随槽位落到新占用者的问题；服务端现在拒绝 stale binding handle，且不会改变封禁或连接状态。

### Known Limitations

- 旧版房主客户端仍可能在踢出后的 1.5 秒内短暂断开替代占用者；房主控制 WebSocket 丢失后该房间会禁用踢出。
- 踢出会使另一位玩家针对同一槽位的在途 ticket 失效；新建存档开始游戏后的局中重连仍不可用。

## [0.5.5] - 2026-07-31

客户端 `0.5.5` 正式版完成玩家验证并发布；lobby-service 协议没有变化，继续使用 `0.5.4`。

### Client Compatibility

- （客户端）同一 DLL 现在可在旧版平铺握手结构与 `v0.110.x` 的 `PeerVersionInfo` 握手结构间运行时选择，普通加入、读档加入和运行中重连都会按当前游戏 ABI 填充请求。
- （客户端）扩容序列化补丁从实际 `playersInLobby` 元素类型解析旧 `LobbyPlayer` 或新 `StartRunLobbyPlayer`；六个线协议补丁必须完整生效，否则整组回滚并终止 MOD 初始化。
- 游戏版本仍要求房主与加入方完全一致；多版本兼容表示同一 MOD 包可分别运行在各游戏版本上，不允许不同游戏协议版本互联。

## [0.5.4] - 2026-07-28

客户端与 lobby-service `0.5.4` 正式版同步发布，新增 AI 语义审核及对应客户端交互。

### Added

- （服务端）新增三协议 AI 语义审核：OpenAI Responses、OpenAI Chat Completions 与 Anthropic Messages；支持严格 JSON Schema 和显式启用的提示词 JSON 回退。
- （服务端）AI 放行后立即写入 30 天精确消息缓存和 7 天限定语境缓存；永久白名单必须人工批准，人工拒绝会生成立即生效的永久黑名单。
- （服务端）房间名、玩家名、续局角色名与聊天消息统一进入语义审核；同一认证用户在同一频道 30 秒内拆分发送的最多 10 条短消息会组合分析，命中后撤回相关上下文。
- （服务端）管理面板新增 AI 配置、健康状态、人工复审、永久白名单和独立的永久黑名单管理入口。
- （客户端）新增“在审核中”投递状态、违禁词游戏原生弹窗，以及公共频道/房间频道跨消息撤回帧处理。

### Changed

- AI 不可用时，普通单条聊天继续安全降级为确定性打码；主动拆字规避路径保守拒绝，避免利用模型故障绕过过滤。
- 永久黑名单优先于永久白名单和安全缓存；撤销规则后立即恢复缓存/AI 审核决策链。
- 客户端与 lobby-service 构建版本同步为 `0.5.4`，不改变旧版 `room_chat` 的兼容行为。

### Security and Compatibility

- API Key 使用 `AI_MODERATION_CREDENTIAL_KEY` 提供的主密钥进行 AES-256-GCM 加密；管理 API 不返回明文 Key，日志不记录认证头或完整聊天原文。
- 新增待审与撤回帧均为向后兼容扩展；旧客户端可忽略未知帧并继续接收最终 ACK/错误，但无法撤回已经显示的跨消息上下文，建议与 `0.5.4` 服务端配套升级。

## [0.5.3] - 2026-07-27

服务端与客户端同步正式版，标签为 [`v0.5.3`](https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.5.3)：lobby-service 发布说明见 [`docs/RELEASE_NOTES_V0.5.3_ZH.md`](./docs/RELEASE_NOTES_V0.5.3_ZH.md)，客户端 `0.5.3` 发布说明见 [`docs/RELEASE_NOTES_V0.5.3_CLIENT_ZH.md`](./docs/RELEASE_NOTES_V0.5.3_CLIENT_ZH.md)。聊天与加入线协议不变，客户端与服务端各历史版本可交叉互通。

### Added

- （服务端）大厅敏感词过滤：词库快照自 [konsheng/Sensitive-lexicon](https://github.com/konsheng/Sensitive-lexicon)（MIT，49,172 词随包分发）。聊天消息命中时等量 `*` 打码（大厅与房间，广播/历史统一打码版）；房间名、玩家昵称、续局槽位名、MOD 预检名等名称类字段命中时拒绝（`400` +「包含敏感词内容，请修改后重试」）。匹配带归一化（全半角/大小写/符号剔除/重复压缩）与间隙感知 ASCII 词边界，防插空格/符号绕过且不误伤 `have`/`standard` 等正常英文。
- （服务端）管理面板新增「敏感词过滤」开关（默认开，热切换并持久化）与状态展示（词数/打码数/拒绝数）；词库加载失败 fail-open 不阻断启动。
- （服务端）新环境变量 `SENSITIVE_FILTER_ENABLED`、`SENSITIVE_LEXICON_DIR`（仅首次启动种子值）。
- （客户端）LAN 与大厅续局通道拆分（issue #40）：多人存档本地绑定新增持久化 `HostChannel`（`lan` / `lobby`）。纯 LAN 创建的存档续局时不再自动发布到公共大厅（日志 `decision=skip_lan_origin`），大厅创建的存档保持自动恢复房间行为；缺失/空值/未知通道一律按 `lobby` 处理，旧存档行为不变。
- （客户端）LAN 续局身份码：房主在续局等待页点击「续局身份码」，把与角色/玩家名一一对应的单条 `STS2LANRESUME:` 码发给队友，队友在手动 LAN/IP 加入页粘贴即可回到自己的槽位；一次粘贴多条会被拒绝。新游戏与普通直连使用安装级 LAN 身份，超时以同一身份重试一次。
- （客户端）「永久放弃多人存档」前自动把 `current_run_mp.save` 备份到 `user://sts2_lan_connect/save-backups/`，备份失败则拒绝删除，并同步清理对应房间绑定。
- （客户端）局内聊天 HUD 化改造：扁平半透明外壳与细控制条、单行富文本消息、按参与者稳定配色、44px 触达目标、指针模式自适应（触屏保留气泡入口与发送按钮）、收到新消息自动浮现。

### Changed

- （客户端）续局通道判断前移到大厅端点预检之前，LAN 存档续局不再发起 `POST /rooms`、不建中继/控制通道；诊断日志新增 `bindingHostChannel` / `effectiveHostChannel` / 续局 `decision`。
- （客户端）进入大厅时剪贴板含 `STS2LANRESUME:` 码会显示使用指引而非静默忽略。

### Fixed

- （服务端）Dockerfile 补充打包 `lexicon/`（此前 Docker 镜像缺词库会 fail-open 不过滤）。
- （客户端）修复安装 BaseLib（及依赖它的角色/观战 MOD）后多人存档必现损坏的问题：MOD 加载顺序把本 MOD 排在 BaseLib 之前时，原有的 BaseLib 存档守卫从未生效，BaseLib 用 Steam 身份校验 LAN 存档失败后会把 `current_run_mp.save` 改名为 `.corrupt`。守卫现在会在 BaseLib 程序集加载时自动补挂（issue #40）。
- （客户端）新增游戏侧兜底防护：`RunSaveManager.RenameBrokenMultiplayerRunSave` 被拦截，只要存档能用任一 LAN 身份正常 canonicalize 就拒绝改名毁档，防止任何探测路径误毁有效的多人存档。
- （客户端）修复安卓（无 Steam 平台）打开“加入好友”页面时，游戏本体自动向 `127.0.0.1:33771` 发起调试直连、必须等满 ENet 超时报错才能操作的问题；现在仅在显式传入 `fastmp` 命令行参数时才保留该开发者行为（issue #40）。
- （客户端）修复 LAN safe load 误把大厅存档绑定迁移为 `lan` 通道，导致大厅续局不再发布房间、一键重开失效的问题。
- （客户端）修复局内聊天打开/切频道/收消息时视图停在最早消息、不贴底的问题，「N 条新消息」按钮恢复工作；恢复受邀频道聊天与表情选择器；回车发送优先于竞争输入钩子；发送失败态触屏可见可点。
- （客户端）存档完整性与加入页守卫补丁不再因检测到 RMP MOD 而被跳过。
- （客户端）修复存档诊断日志里 `mpSaveUpdatedAt` 因 `user://` 虚拟路径始终显示 `<missing>` 的问题，并让诊断不再触碰被 BaseLib 补丁过的 `HasMultiplayerRunSave` getter。

### Security and Compatibility

- 客户端 `0.5.3` 与服务端 `0.5.1` / `0.5.2` / `0.5.3` 均兼容；`HostChannel` 仅存于客户端本地配置，不改变服务端 API、中继/控制/心跳协议；聊天与加入线格式不变，与 v0.5.1+ 客户端互通不受影响。
- 客户端以游戏 `0.107.1`、`0.109.0`、`0.109.1` 为加载兼容目标；`0.108.0` 不在适配范围内。

## [0.5.2] - 2026-07-22

正式客户端标签为 [`v0.5.2`](https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.5.2)，并在 GitHub Release 完成后同步更新 Steam Workshop。lobby-service 继续使用 `0.5.1`。

### Added

- 新增统一的一次性引用模式：Android 点击聊天输入区旁的“引用”按钮，桌面按 `Alt+R` 进入或取消；成功捕获一个卡牌、遗物、药水、状态或玩家后自动退出并把焦点交回真实文本输入位置。
- Android 可点击消息中的引用打开固定原生说明预览，并通过点击外部、`Esc` 或关闭按钮退出。

### Changed

- 原有 `Alt+左键` 直接引用继续保留，并与按钮和 `Alt+R` 共用同一状态机、目标能力矩阵和一次性捕获链路。
- 混合文字、Emoji 与引用改为单一行内富文本控件自然换行；引用使用仅本地可解析的 opaque meta，不向聊天协议暴露模型 ID。
- 卡牌、遗物、药水和 Power 使用游戏原生 hover-tip 体系；Power 说明注入实际层数、玩家和动态变量，不再固定裁成四行。
- 客户端升级到 `0.5.2`；lobby-service 与聊天线协议继续使用 `0.5.1`，无需升级服务端。

### Fixed

- 修复引用实体造成的桌面异常空隙、独立块换行和位置偏移。
- 修复空草稿插入引用后焦点落在 Button，导致中文组合输入或 Android 键盘输入无法继续的问题。
- 修复 Android 没有触屏引用入口和消息说明只能依赖桌面悬停的问题。

### Security and Compatibility

- 不改变 v0.5.1 feature intersection、限额、generation、legacy fallback、MOD 同步或加入流程；v0.5.2 客户端可与 v0.5.1 服务端和客户端安全互通。
- 不启用 monster target reference，不从远端下载预览资源，不让引用执行游戏动作，不泄漏内部 model ID。
- 同一客户端包以游戏 `0.107.1` 与 `0.109.0` 为加载兼容目标；`0.108.0` 不在本次发布适配范围内。

## [0.5.1] - 2026-07-18

### Added

- 加入前 gameplay MOD 私有预检：只比较 `affects_gameplay=true` 的 MOD 及必要 dependency，不公开房主清单，也不提前签发 join ticket。
- Steam 桌面客户端可在用户确认后订阅缺失的 Workshop 项，显示真实条目元数据、下载进度、取消和重试状态。
- MOD 改动后的重启恢复：15 分钟内恢复服务器、房间和续局槽位；密码房重新询问密码，pending join 不保存密码或 token。

### Changed

- 客户端 MOD 与 lobby-service 同步升级到 `0.5.1`；v0.5.0 对端缺少预检能力时安全回退原加入流程。
- 多余 gameplay MOD 默认不选择禁用，只有用户选择并二次确认后才修改本机启用状态。
- Android、非 Steam 与 SteamAPI 不可用环境只显示手动处理项，不尝试自动下载。
- 服务器选择列表固定将测试节点 `101.35.217.99:8788` 排在第一位；声明 MOD 同步能力的节点显示“支持 0.5.1+ MOD 同步”。
- Steam 创意工坊条目改名为“游戏大厅”，说明改为面向玩家的分段功能介绍。

### Fixed

- 兼容已发布但 `/peers/metrics` 尚未携带 MOD 字段的协议 1 节点：客户端只在字段缺失时从 `/probe` 补充能力标识。
- 修复 MOD inventory 的 nullable dependency 与跨游戏版本 Workshop metadata 字段差异。
- 修复聊天 delivery timeout 的取消和释放竞态。

### Security and Compatibility

- 游戏版本不同始终硬拦截，不能通过 MOD 同步或 relaxed 继续绕过；普通非联机 MOD 不提示、不禁用、不影响加入。
- 自动获取仅使用 Steam Workshop；客户端和服务端都不会从房主或任意 URL 下载、托管或传输 DLL、PCK、ZIP。
- 原生 Steam provider 独立提供全部核心能力，不依赖 AutoModSubscriber，也不注册或覆盖其外部 UI handler。
- 同一客户端包继续兼容游戏 `0.107.1`、`0.108.0` 与 `0.109.0`。

## [0.5.0] - 2026-07-17

### Added

- 大厅服务器频道：节点级 ticket、WebSocket 网关、有界历史快照、限流和慢客户端保护。
- 房间富聊天：Emoji、卡牌 / 遗物 / 药水引用，以及 power / player 战斗引用。
- 房间 generation 隔离与能力协商；旧客户端自动接收有界 legacy 文本。
- `/server-admin` 六项聊天治理开关及 `SERVER_ADMIN_STATE_FILE` 持久化。
- 客户端大厅频道浅色侧栏、Emoji 面板、富文本草稿编辑器与物品选择交互。

### Changed

- 客户端 MOD 与 lobby-service 同步升级到 `0.5.0`，完整聊天能力要求两端配套更新。
- 发布验证在临时目录确定性构建客户端和服务端包，并检查显式文件清单与法律文件。
- 玩家说明、客户端安装说明、systemd / Docker 部署文档统一到 v0.5.0。

### Fixed

- 兼容游戏 `0.107.1`、`0.108.0` 与 `0.109.0` 的连接初始化和宝箱跳过签名变化；同一个 v0.5.0 客户端包可在三个游戏版本上使用。
- 加入房间时不再由 `test_relaxed` 忽略游戏版本差异；房主与客户端版本不同会在握手阶段直接提示并中止，避免进入黑屏运行场景。MOD 与 ModelDb 差异仍沿用 relaxed 兼容策略。
- 修复 Android 富文本输入框在每次输入或删除后重建控件，导致系统键盘反复重启和闪烁的问题。
- 宝箱补丁按目标隔离安装；`0.109.0` 使用游戏原生 nullable 跳过投票，旧版继续使用 legacy `-1` 兼容动作。
- 修复大厅频道标题对比度、消息深色块、输入框越界和多余预算小字。
- 修复房间聊天输入框缩成窄条或在多行富草稿下越界的问题，并隐藏输入区预算小字。
- 房间内的大厅频道消息不再触发未读角标、淡出唤醒或自动切换；频道页仍可手动查看。
- 修复 Godot 解析八位 SVG 颜色时 Emoji/Lucide 图标完全透明的问题。
- 修复异步按钮回调返回 `Task` 导致 Godot `Task -> Variant` 日志错误。
- 修复房间重发 generation、过期战斗引用、超长 fallback 和聊天生命周期中的竞态边界。

### Compatibility and Operations

- 客户端构建不固化游戏 `0.108.0` 新增的 `INetClientGameService` 或 `0.109.0` nullable 宝箱投票签名，并保留 `0.107.1` 运行时兼容。
- 保留 v0.4.0 与 v0.2.2 legacy 房间/控制通道回归覆盖；旧客户端不获得 v0.5.0 富聊天能力。
- 服务器频道历史仅保存在当前节点进程内，重启清空；房间聊天不保留历史；节点间不复制聊天。
- `SERVER_CHAT_ENABLED` 默认仍为 `false`。服主可在 env 或 `/server-admin` 中启用，并按需分阶段关闭 combat、Emoji/item、rich、room-v2。

## [0.4.0] - 2026-05-13

- 引入无母面板的去中心化 peer 网络、Cloudflare discovery 聚合与内置 seed peers。
- 移除 lobby-service 对 `SERVER_REGISTRY_*` 的运行时依赖。
- 完善客户端服务器选择、键盘/手柄导航、邀请快捷键和无障碍软桥接。

[0.5.3]: https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.5.3
[0.5.2]: https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.5.2
[0.5.2-rc.1]: https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.5.2-rc.1
[0.5.1]: https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.5.1
[0.5.0]: https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.5.0
[0.4.0]: https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.4.0
