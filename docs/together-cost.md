# 一起听：插件侧实现成本评估（上游 1.3.0）

日期：2026-11-28（1.2.9 版）／2026-11-29（按 1.3.0 更新）
对象：上游助手 1.2.9 引入、1.3.0 扩大的「一起听」（`ncm_together.py` + `ncm_room_signing.py` + `ncm_online_helper.py` 的房间状态机）
结论先说：**这是一个独立子系统，约 1.4k–1.7k 行 C#，单人 7.5–8 个工作日**；只做「跟随听歌」可以压到 3 天。真正贵的不是加密，是双端联调与对 28 条子命令的行为对齐。

## 一、协议要点（照抄即可的部分）

| 项 | 值 |
|---|---|
| 传输 | ntfy.sh 公共 topic，`POST <url>` 发、`GET <url>/json?poll=1&since=270s` 收，5 s 超时，禁重定向 |
| topic | `topic = HMAC-SHA256(room_key, "HD2-Music/ntfy/topic/v2" + host_pubkey)[:24].hex`，URL `https://ntfy.sh/hd2music-<topic>` |
| 邀请码 | `32 hex 随机密钥` + `host 公钥的 SHA-256`（64 hex），共 96 hex |
| 身份 | ECDSA P-256（Windows CNG）签名；每条报文附 `public` + `signature` + `mac`(HMAC-SHA256) + `nonce`(24 hex) |
| 报文 | JSON，`v=2`，键白名单逐类型校验，`sender != self`，`time_ms` 双向时间窗 |
| 时间窗 | presence 270 s / 控制 120 s / 队列请求 45 s / 未来 4 s |
| 发送节奏 | 轮询 12 s 一次；广播 ≥120 s 心跳，或曲目/队列变化时立即，最小间隔 6 s |
| 控制发送 | 单条串行 outbox，1 条/秒，最多 24 条，超 112 s 丢弃 |
| 类型 | `play` `presence` `leave` `queue` `queue_get` `queue_page` + 控制 `sync_get` `suggest` `suggest_result` `skip_vote` `vote_status` `settings` `title` `chat` |
| 队列页 | 主机按 `first` 回 12 行（本地窗口 24），客人 45 s 超时后标记 `room_queue_error` |
| 公共大厅（1.3.0） | 独立 topic `https://ntfy.sh/hd2music-public-lobby-v1`，报文 `v=1`：`invitation`(96 hex)、`visible`、`host`(≤48)、`members`(1–32)、`track`(≤64)、`title`(≤32)、`time_ms`、`public`+`signature`；服务端不校验，收到后自行验签并核对 `sha256(public)==invitation[32:]` |
| 大厅节奏（1.3.0） | 助手 10 s 拉一次（`since=125s`），同房取最新、只留 `visible`、按时间倒序取前 30；上架房间每 48 s 续登，125 s 过期；离开房间即发一条 `visible=false` 下架 |
| 房间聊天（1.3.0） | `chat` 控制包，正文 ≤120 字；入站每人 1.8 s 一条、本地保留 24 条；发送 2.5 s 一条；打开聊天面板（`chat_watch`）后轮询从 12 s 提到 6 s，持续 15 s |
| 房间标题（1.3.0） | `title` 控制包，主持人 → 全员广播，≤32 字；同时作为大厅 listing 的 `title` |

## 二、要写的东西（映射到本仓库）

| 组件 | 落点 | 上游依据 | 估计行数 |
|---|---|---|---|
| 房间密钥 + ECDSA 签名/验签 + HMAC | 新 `src/RoomCrypto.cs`（`ECDsaCng` P-256 + SHA-256） | `ncm_room_signing.py` 82 行 | 120 |
| ntfy 收发 | 新 `src/RoomTransport.cs`（`HttpClient`，超时/禁重定向/262 KB 上限） | `ncm_together.py` `send`/`poll` | 90 |
| 报文编解码 + 严格校验 | 同上（键白名单、nonce 去重、时间窗） | `accept_message` 130 行 | 220 |
| 房间状态机 | 新 `src/Room.cs`（成员、当前曲、队列页、点歌、投票、设置、标题、重连） | helper 房间块 509 → 600 行 | 450–550 |
| 大厅（1.3.0） | 新 `src/RoomLobby.cs`（listing 签发/验签、10 s 轮询、48 s 续登、125 s 过期、下架） | `RoomLobby` +124 行 | 120–150 |
| 聊天（1.3.0） | 并入 `src/Room.cs`（24 条本地窗口、1.8 s/人 入站、2.5 s 发送、草稿、聊天期间 6 s 轮询） | helper 聊天块 +70 行 | 130–160 |
| `together` 28 条子命令 | `Engine.Command()` 新增分支 | `room_command` 130 行 | 100 |
| 36 组 `room_*` / `lobby_*` 字段 + `ncm_room_cover.dat` | `Engine.Publish()`（现 370 行）+ `CoverService` | publish 房间块 90 行 | 70 |
| 跟随播放（cue → 起播/定位/暂停） | `Engine` 的播放路径 | `accept_room_cue` | 100 |
| 控制台房间卡片（可选） | `PlayerView` | — | 0–150 |

合计 **1 380–1 710 行**，其中新增文件约 1 080 行。

## 三、四个容易被低估的硬点

1. **跟随不是「点播放」**。客人要先建单曲队列再带位置 seek；本地还在 buffering 时必须保留上一份房间状态，直到音频真的就绪才广播（上游 `step_room` 的 `track_ready` 门）。直接照抄「收到 play 就 play」会得到来回跳的进度。
2. **命令必须串行**。上游用单线程 outbox（1 条/秒）；并发 POST 到 ntfy 会乱序，而协议用 `nonce` 只去重不排序。我们的 Engine 是单 tick 循环，需要自带队列与过期。
3. **客人端要拦 18 条本地命令**：`playlist track_play next prev toggle seek audition daily fm radio_play podcast_play search_play search_enqueue queue_edit order pause` 全部返回「播放由主持人控制」。这等于在 `Command()` 入口加角色守卫，牵动现有分支的行为。
4. **延迟靠时间戳补，不靠网络快**。轮询周期就有 6–12 s，位置必须用 `time_ms` 外推；写成“收到就从头播”会每次切歌落后十几秒，而且 2.5 s 阈值不会帮你纠回来。见第六节。

## 四、与现有实现的冲突点

- `queue_revision`（队列编辑版本）与房间 `epoch`（= `seek_serial`）是两套序号，不能合并。
- `room_member` 是**重复键**（成员列表）；现有 `Publish()` 按单键拼行，需要允许同一 key 多行。
- 房间封面走独立文件 `ncm_room_cover.dat`，且客人端要按 song id 反查封面；`CoverService` 现在以 `Track` 为单位，需加一条纯 id 路径。
- **命令长度上限**：现有命令读取器拒绝超过 512 字符的行（`Engine.cs` 的 `ProcessCommands`）。1.3.0 的聊天把正文 hex 编码后可达 ~735 字符，上游为此把上限提到 1024（仅 `together chat`）。插件必须同步放开，否则聊天命令被静默丢弃。
- helper 锁：插件已用锁文件防止与助手同时运行，房间逻辑要沿用同一判定，否则双端各播一份。

## 五、里程碑（每段可单独验收）

| 阶段 | 内容 | 验收标准 | 估时 |
|---|---|---|---|
| M1 | 加密 + 传输 + 报文校验 + `create/join/leave/copy` | 与 Python 对端互发 200 条 presence 零丢弃 | 1.0 d |
| M2 | 主机广播 play/queue，客人跟随 + 自动接受 | 双端同曲 10 分钟，偏差 <2.5 s（上游阈值）；两机时钟差 ±3 s 内仍能跟随 | 1.5 d |
| M3 | 队列页请求/应答 + 房间队列字段 | 客人翻页滚动 24 行与主机一致 | 1.0 d |
| M4 | 点歌/审核/投票跳歌/设置/重连 | 逐项回归；断网 30 s 内重连成功 | 1.5 d |
| M5 | 房间标题 + 公开上架 + 大厅列表/加入（1.3.0） | 两台机互见房间、加入即接通；下架 125 s 内从列表消失 | 1.0 d |
| M6 | 房间聊天（1.3.0） | 限流、24 条窗口、草稿与 6 s 轮询符合上游 | 1.0 d |
| M7 | 状态字段 + 封面 + Verify 断言 + 文档 | Verify 新增 8 条断言全绿 | 0.5–1 d |

**总计 7.5–8 人日**；只做 M1+M2（跟随听歌，无点歌/投票/大厅/聊天）约 **2.5–3 人日**；M1–M4 即 1.2.9 的完整范围（5–6 人日）。

## 六、延迟与纠偏（实现要求，不是优化项）

延迟的大头是**轮询周期**，不是网络：常态 12 s 一次、聊天面板打开时 6 s 一次。协议用发送端时间戳把这段传播时间补回来，所以实现必须严格照抄下面五条，否则会出现“每次切歌都落后十几秒”。

| # | 要求 | 数值/公式 | 依据 |
|---|---|---|---|
| 1 | 时间基准 | 一律用 **UTC epoch 毫秒**（`DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()`）；接收窗口 `now-270_000 ≤ time_ms ≤ now+4_000`，超窗丢弃 | `accept_message` |
| 2 | 位置外推 | `pos = position_ms + (now_ms - time_ms)`（仅 `playing`），起播与纠偏都用它；夹到 `duration - 0.25` | `room_position()` |
| 3 | 纠偏阈值 | 同一 stamp 的后续包：偏差 **> 2.5 s** 才 seek；暂停态不一致则只切 pause/play，不 seek | `accept_room_cue` |
| 4 | 发包时机 | 状态变化立即发；否则 **120 s** 心跳；新成员出现把下次发包压到 6 s 内；`sync_get` 之后立刻重发 play/queue/settings/vote_status | `step_room` |
| 5 | 轮询节奏 | 常态 **12 s**；`chat_watch` 后 **6 s**（持续 15 s）；`since=270s`；`queue_get/queue_page` 45 s 有效；`sync_get` 20 s 节流 | `step_room` / `room_command` |

**端到端预算**（写进验收预期，免得被当成 bug）：

| 环节 | 量级 |
|---|---|
| ntfy.sh 往返 | 几十 ms ~ 1 s（公共服） |
| 等下一次轮询 | 0–12 s，均值 6 s |
| 客人取流 + 解码启动 | 0.3–2 s |
| **主持点播放 → 客人出声** | **3–8 s，最差 12–15 s** |
| 稳态进度误差 | <0.5 s（外推）；2.5 s 内不纠，允许 1–2 s 听觉错位 |

**C# 落地注意**

- 协议字段用 epoch 毫秒；**本地节流用单调时钟**（`Stopwatch`），别混用——`Environment.TickCount` 会回绕、`DateTime.UtcNow` 会被系统校时跳变。
- 收到的包先按窗口校验再入队；丢弃时记一条 `room drop future/stale=<ms>` 到 `ncm_plugin.log`，方便区分“时钟不对”和“网络不通”。
- 起播位置不要用“当前播放位置 0”，必须用 `room_position(cue)`；否则每次跟随都从 0 开始，再被 2.5 s 阈值挡住不纠。
- 时钟差 >4 s 时上游是**静默丢弃**（表现为永远收不到 play）。我们照抄丢弃行为，但状态栏给一句「与房主时钟差过大，请校准系统时间」——这是 upstream 没有的诊断增益。

## 七、测试可行性（比预想好）

- 上游 `ncm_together.py` 只依赖标准库 + `ncm_room_signing.py`，可用随包 `runtime\python.exe` 在本机当 host 或 guest，与插件对打；这是唯一现实的双端联调手段。
- 插件侧状态注入沿用 `.analysis/hubcheck` 的做法（假 `%LOCALAPPDATA%`、假心跳），不需要开游戏。
- 只有一件事必须真机：**mod 的 F7「一起听」页是否按我们写的 `room_*` 渲染**。需要游戏 + 1.3.0 包 + 两个网易云账号（VIP 歌曲各自需要）。

## 八、风险

| 风险 | 影响 | 缓解 |
|---|---|---|
| ntfy.sh 被墙/限速 | 房间不可用 | 与上游同风险；失败写 `room_notice` |
| ntfy.sh 匿名配额用尽（POST/GET 均 `429`，`Retry-After` 可达约 19 小时） | 建房后一直显示重连、聊天发不出去 | 房主侧下一次成功轮询即清除重连；聊天保留在 outbox 重试并提示「房间消息发送失败，稍后重试」。根治需要降低轮询频率或改用自有/付费中继 |
| 双端时钟漂移 >4 s | 报文被静默丢弃 | 按第六节实现窗口校验 + 本地日志 + 状态栏提示；上游只是静默丢 |
| net48 的 CNG 在 Win7 | 签名不可用 | 与上游同依赖（它也用 bcrypt.dll） |
| 与助手同时运行 | 双写状态、抢锁 | 沿用现有 helper 锁判定 |
| 上游再改协议 | 返工 | 当前 `v=2` 带签名，改版会升版本号 |
| 公开大厅是全网广播 | 任何人可轮询到房间名/人数/曲名，并可凭邀请码加入 | 与上游同样设计；默认不公开，只有主持人手动开。插件侧照抄「默认不公开」，并在 UI 上写明会公开什么 |
| 大厅主题可被刷屏 | 列表被垃圾条目占据 | 客户端已做验签 + 125 s 过期 + 只留最新，照抄即可 |

## 九、建议

1. **Data Hub 每版必跟**：1.2.9 → 1.3.0 已各改一次整包正文（2.0.4 / 2.0.7 就是这两次），每次都只差一行常量，但漏了就等于插件完全不可用。可在 `docs/` 留一条「新版本上线 checklist」。
2. 一起听单开 `feature/together` 分支，M1→M4 先对齐 1.2.9 的范围，M5/M6（大厅、聊天）按需再加，不阻塞 2.0.x 维护。
3. 若只想「页面别空白」：实现 `together` 的最小应答 + 空 `room_*` 字段（约 0.5 天），让 mod 读到明确的空值（具体呈现需真机确认）。

## 十、实施状态（2.2.0 / feature/together）

- **已完成**：`RoomCrypto`（CNG P-256、canonical JSON）、`RoomTransport`（ntfy 收发）、`RoomProtocol`（v=2 严格校验、v=1 大厅 listing）、`RoomSession`（成员/跟随/队列页/点歌审核/投票/设置/标题/聊天/重连/大厅）以及 Engine 的 `IRoomHost` 适配。聊天、上次房间和房主私钥均已落盘。
- **互操作验证**：`tests/Verify.cs` 内嵌由真实 1.3.0 Python 代码生成的固定向量，验证 CNG identity、canonical JSON、签名、MAC、nonce 去重、presence 与大厅 listing；另有 2.5 s 位置外推和全部房间提示的双语断言。Full + Lite 构建与 Verify 全绿。
- **未做真机联调**：ntfy.sh 实际往返、两个网易云账号的 VIP 行为、mod F7 页对 `room_*` 的渲染仍需按第七节所述方式确认；本次只做到协议与状态机的离线互操作。
- **注意**：CNG 的 `ECDsaCng` 会释放传入的 `CngKey`，`RoomKey.Dispose()` 不能再释放一次，否则原生句柄双free 会让进程崩溃。
