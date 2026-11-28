# 一起听：插件侧实现成本评估（上游 1.2.9）

日期：2026-11-28
对象：上游助手 1.2.9 新增的「一起听」（`ncm_together.py` + `ncm_room_signing.py` + `ncm_online_helper.py` 的房间状态机）
结论先说：**这是一个独立子系统，约 1.1k–1.4k 行 C#，单人 5–6 个工作日**；只做「跟随听歌」可以压到 3 天。真正贵的不是加密，是双端联调与对 20 条子命令的行为对齐。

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
| 类型 | `play` `presence` `leave` `queue` `queue_get` `queue_page` + 控制 `sync_get` `suggest` `suggest_result` `skip_vote` `vote_status` `settings` |
| 队列页 | 主机按 `first` 回 12 行（本地窗口 24），客人 45 s 超时后标记 `room_queue_error` |

## 二、要写的东西（映射到本仓库）

| 组件 | 落点 | 上游依据 | 估计行数 |
|---|---|---|---|
| 房间密钥 + ECDSA 签名/验签 + HMAC | 新 `src/RoomCrypto.cs`（`ECDsaCng` P-256 + SHA-256） | `ncm_room_signing.py` 82 行 | 120 |
| ntfy 收发 | 新 `src/RoomTransport.cs`（`HttpClient`，超时/禁重定向/262 KB 上限） | `ncm_together.py` `send`/`poll` | 90 |
| 报文编解码 + 严格校验 | 同上（键白名单、nonce 去重、时间窗） | `accept_message` 130 行 | 220 |
| 房间状态机 | 新 `src/Room.cs`（成员、当前曲、队列页、点歌、投票、设置、重连） | helper 房间块 509 行 | 450–550 |
| `together` 20 条子命令 | `Engine.Command()` 新增分支 | `room_command` 90 行 | 80 |
| 28 个 `room_*` 字段 + `ncm_room_cover.dat` | `Engine.Publish()`（现 370 行）+ `CoverService` | publish 房间块 70 行 | 60 |
| 跟随播放（cue → 起播/定位/暂停） | `Engine` 的播放路径 | `accept_room_cue` | 100 |
| 控制台房间卡片（可选） | `PlayerView` | — | 0–150 |

合计 **1 120–1 370 行**，其中新增文件约 880 行。

## 三、三个容易被低估的硬点

1. **跟随不是「点播放」**。客人要先建单曲队列再带位置 seek；本地还在 buffering 时必须保留上一份房间状态，直到音频真的就绪才广播（上游 `step_room` 的 `track_ready` 门）。直接照抄「收到 play 就 play」会得到来回跳的进度。
2. **命令必须串行**。上游用单线程 outbox（1 条/秒）；并发 POST 到 ntfy 会乱序，而协议用 `nonce` 只去重不排序。我们的 Engine 是单 tick 循环，需要自带队列与过期。
3. **客人端要拦 18 条本地命令**：`playlist track_play next prev toggle seek audition daily fm radio_play podcast_play search_play search_enqueue queue_edit order pause` 全部返回「播放由主持人控制」。这等于在 `Command()` 入口加角色守卫，牵动现有分支的行为。

## 四、与现有实现的冲突点

- `queue_revision`（队列编辑版本）与房间 `epoch`（= `seek_serial`）是两套序号，不能合并。
- `room_member` 是**重复键**（成员列表）；现有 `Publish()` 按单键拼行，需要允许同一 key 多行。
- 房间封面走独立文件 `ncm_room_cover.dat`，且客人端要按 song id 反查封面；`CoverService` 现在以 `Track` 为单位，需加一条纯 id 路径。
- helper 锁：插件已用锁文件防止与助手同时运行，房间逻辑要沿用同一判定，否则双端各播一份。

## 五、里程碑（每段可单独验收）

| 阶段 | 内容 | 验收标准 | 估时 |
|---|---|---|---|
| M1 | 加密 + 传输 + 报文校验 + `create/join/leave/copy` | 与 Python 对端互发 200 条 presence 零丢弃 | 1.0 d |
| M2 | 主机广播 play/queue，客人跟随 + 自动接受 | 双端同曲 10 分钟，偏差 <2.5 s（上游阈值） | 1.5 d |
| M3 | 队列页请求/应答 + 房间队列字段 | 客人翻页滚动 24 行与主机一致 | 1.0 d |
| M4 | 点歌/审核/投票跳歌/设置/重连 | 逐项回归；断网 30 s 内重连成功 | 1.5 d |
| M5 | 状态字段 + 封面 + Verify 断言 + 文档 | Verify 新增 6 条断言全绿 | 0.5–1 d |

**总计 5.5–6.5 人日**；只做 M1+M2（跟随听歌，无点歌/投票）约 **2.5–3 人日**。

## 六、测试可行性（比预想好）

- 上游 `ncm_together.py` 只依赖标准库 + `ncm_room_signing.py`，可用随包 `runtime\python.exe` 在本机当 host 或 guest，与插件对打；这是唯一现实的双端联调手段。
- 插件侧状态注入沿用 `.analysis/hubcheck` 的做法（假 `%LOCALAPPDATA%`、假心跳），不需要开游戏。
- 只有一件事必须真机：**mod 的 F7「一起听」页是否按我们写的 `room_*` 渲染**。需要游戏 + 1.2.9 包 + 两个网易云账号（VIP 歌曲各自需要）。

## 七、风险

| 风险 | 影响 | 缓解 |
|---|---|---|
| ntfy.sh 被墙/限速 | 房间不可用 | 与上游同风险；失败写 `room_notice` |
| 双端时钟漂移 >4 s | 报文被静默丢弃 | 与上游一致，文档注明需校时 |
| net48 的 CNG 在 Win7 | 签名不可用 | 与上游同依赖（它也用 bcrypt.dll） |
| 与助手同时运行 | 双写状态、抢锁 | 沿用现有 helper 锁判定 |
| 上游再改协议 | 返工 | 当前 `v=2` 带签名，改版会升版本号 |

## 八、建议

1. **先发 2.0.4**（本次 Data Hub 修复），让插件在 mod 1.2.9 下可用；一起听不是可用性前提。
2. 一起听单开 `feature/together` 分支，M1→M4 推进，不阻塞 2.0.x 维护。
3. 若只想「页面别空白」：实现 `together` 的最小应答 + 空 `room_*` 字段（约 0.5 天），让 mod 读到明确的空值（具体呈现需真机确认）。
