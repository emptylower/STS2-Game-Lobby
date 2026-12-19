# STS2 LAN Connect v0.6.5-alpha.2 预览版发布说明

- 日期：2026-12-19
- 类型：GitHub Pre-release（预览测试版）；正式稳定版与 Steam 创意工坊当前仍为 `v0.6.4`。
- 客户端版本：`0.6.5-alpha.2`；`lobby-service` 保持 `0.6.3`（本次无服务端代码变更，无需升级大厅服务端）。
- 下载：本页面附件 `sts2_lan_connect-release.zip`（含 `SHA256SUMS`）。

本版在 [`v0.6.5-alpha.1`](https://github.com/emptylower/STS2-Game-Lobby/releases/tag/v0.6.5-alpha.1) 基础上，针对社区反馈与独立复验结果，重点修复 `#46` 掉线重连后新开局 RNG 种子下标错位、`#53` 游戏 `0.114`/`0.115` 签名变化与安全放弃存档保护，以及 `#48` 换票重连期间扩展帧流隔离与过期挂起流清理。

## 更新内容

### 联机协议与稳定性（P0）

- **#46 修复 301 新协议掉线重连后新开局 RNG 种子下标错位**：
  - 准备房中成员离队再重连后，房主侧 `StartRunLobby.Players` 列表顺序可能落后于客机按 `RealSlotId` 排列的槽位顺序，导致开局触发 `RunRngSet seed should not change during the run!` 异常或不同步。
  - 房主在 `StartRunLobby.BeginRunForAllPlayers` 发出 `LobbyBeginRunMessage` 与本地启动新局前，按权威槽位顺序规范化玩家列表，仅作用于 `301`（`tail_v1`）新开局路径，不改变其他消息格式，并经离线重排、多轮重连、替补入座与离队开局测试覆盖。
- **#48 换票重连流隔离、旧断线保护与过期挂起流回收**：
  - 成员持有旧活跃连接 `A` 期间通过新票创建待切换流 `B` 时，将已在线的 `A` 与待切换的 `B` 隔离：中途 `PlayerJoined` 等广播继续沿用旧流 `A`，不再提前消耗新流 `B` 的首帧序号（`seq=1`），避免客机切到 `B` 后首个扩展帧因序号错位被拒。
  - 旧连接 `A` 的延迟断开不再误清理新流 `B` 的状态或踢人绑定（kick binding）；同时对超过 30 秒仍未上线的离线挂起流执行定时回收，避免悬挂堆积。
  - 修正 `v0.6.5-alpha.1` 发布说明中的日志检索词：实际源码日志串为 `cleared by writer reset before any transport` 与 `cleared by writer reset after transport`（其中 `processedPeers` 表示本端发送循环已处理的 peer 数，不代表对端确认送达）。

### 游戏 `0.114` / `0.115` 兼容与安全放弃保护（P0）

- **#53 聊天卡牌引用预览兼容 `0.114+`**：
  - 适配游戏 `0.114` 引入的 `CardModel.UpgradeInternal(bool)` 签名，并保留旧版无参 `CardModel.UpgradeInternal()` 兼容路径；兼容单级与多级升级卡牌在聊天引用中的正常预览渲染。
- **#53 安全放弃（Safe Abandon）兼容 `0.115` 并加固存档安全边界**：
  - 适配游戏 `0.115` 的五参 `RunHistoryUtilities.CreateRunHistoryEntry(RunState, ulong, bool, int dreadStreak, PlatformType)`，在 `UpdateProgressWithRunData` 之前读取 `AscensionHelper.GetDreadStreak(run)`，同时保留旧版四参签名兼容。
  - 强化放弃前备份与幂等性保护：
    - 校验待备份存档非空且可反序列化恢复；若主档为空/不可恢复但 `.backup` 有效，自动回退备份 `.backup` 并校验 SHA-256，杜绝备份空文件后同时删掉原档与有效备用档的风险；
    - 进度/历史/连胜反射方法缺失或前置步骤抛错时在修改进度与删档前直接中止；
    - 写入放弃阶段检查点（checkpoint），当删档失败重试时不重复执行进度更新、历史记录与每日挑战记分；
    - 捕获 `RemoveSaveRoomBinding` 异常并返回明确状态，避免解绑异常导致调用方误判流程未完成。

### 回归覆盖补充（#44 / #49 / #51）

- **#49**：补齐桌面端聊天浮层展开、淡出、折叠三态下 `RoomChatToggleWrap`（56×56 中心区域）点击穿透的自动化断言。
- **#44 / #51**：继续保持 `v0.6.5-alpha.1` 的 5 参/4 参 `StartRunLobby` 构造兼容、默认优先「新协议（301）」与双不可用禁用建房及旧档协议冻结规则。

## 验证结果

### 自动化与离线探针验证（基于本版发布前提交 `77de786` / 核心修复 `3c2e26c`）

- 客户端主构建 `sts2_lan_connect.csproj`：0 警告、0 错误。
- 完整 GdUnit 工程 `sts2_lan_connect.GdUnitTests`：编译 0 错误。
- 客户端单元测试 `sts2_lan_connect.Tests`：1,407 通过、0 失败、1 既有跳过（排除依赖本机 `godot` 可执行文件的打包用例）。
- 协议计划测试 `sts2_lan_connect.ProtocolPlanTests`：47 / 47 通过。
- 游戏 `0.113.1` 真实 ABI 加载与成员引用检查（`GameAbiLoadCheck --members`）：`1277 types loaded`，`291 game references checked, 0 failed/unverified`；模拟 `0.114`（`CardModel.UpgradeInternal(bool)`）与 `0.115`（同时变更 `RunHistoryUtilities.CreateRunHistoryEntry` 五参）改写程序集下均 0 失败。
- `JoinResponseWireCheck`：180 / 180 通过；原生总线迁移静态守卫（`scripts/check-native-bus-migration.sh`）：通过（0 违禁引用）。
- 大厅服务端 `lobby-service`：TypeScript 检查通过，613 / 613 测试通过。
- 独立返工验收探针复测（基于 `3c2e26c`）：
  - `#46` 玩家顺序探针：448 组（28 稠密 + 420 稀疏）规范化前后拒绝率从 `21+399` 降至 `0`，替补（2）、离队（3）与边界守卫（12）全部通过；
  - `#53` 安全放弃探针：16 个故障注入场景（含空主档+有效 `.backup`、前置反射缺失/抛错、删档失败后重试幂等、解绑异常）全部通过；
  - `#48` 流切换探针：`A_quiet`、`A_with_PlayerJoined`、`B_superseded_by_C` 全部通过（中途广播保留 `A/seq=2`，新流首帧 `B/C seq=1` 正常验收，旧断线不破坏踢人绑定）。

## 尚未完成的实机验证（欢迎社区协助测试）

本机仅具备 macOS `arm64` 游戏 `v0.113.1` 环境，以下真机场景**尚未**实机运行，恳请测试时**先移除/禁用伴生补丁**（如 `sts2-lobby-enhance`）并在对应 Issue 附版本号与双端日志反馈：

1. **Windows 真实游戏 `0.115.0`（#53）**：
   - 聊天卡牌引用预览（普通卡、1 级升级卡、多级升级卡）；
   - **请务必使用独立的测试存档（切勿在主力正式存档上操作）**验证带非零连胜（`dreadStreak > 0`）的安全放弃流程与历史记录写入。
2. **多设备 3 人联机新开局（#46）**：房主 + 两位客机按 0/1/2 就座，客机离队重进后在 301 新协议下立即开局，确认无 `RunRngSet seed should not change during the run!` 或槽位错位。
3. **Windows / Android 干净环境换票重连与满员容量（#48 / #44）**：移除伴生补丁的 rebaseline 绕过逻辑后复测同成员离开重进、5 人 / 8 人满员容量与满房拒绝；若仍出现 `ModMismatch` 或 `cleared by writer reset before any transport` 请附双端日志。
4. **Windows `0.113.1` / `0.115.0` 与 Android 触屏（#49 / #51）**：右上角设置齿轮点击穿透、Android 触摸气泡长按拖动，以及新建 301 房间与旧存档续玩。

## 安装包校验（`v0.6.5-alpha.2`）

- 附件：`sts2_lan_connect-release.zip`
- ZIP SHA-256：`985b9999e142b883599f549b802775acfef1cddfe74f7d46d8e17092d5abf215`
- DLL SHA-256：`ffe705977dc5f551d880153d008ae5b7888c1d037c15fdf3522f69ea6b939903`
- PCK SHA-256：`0d8114815786cdd5e7965e6f744ef3b8b5b5cc517ed8a3dfabd9a56abe620d5e`
- `lobby-service` 保持 `0.6.3`，本次不附服务端压缩包。
