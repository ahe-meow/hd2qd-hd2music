# F7 一起听 Tab — 插件端实施清单

日期：2026-11-29
分支：`feature/together`（本轮只出计划，不写代码）
上游依据：helper 1.3.0（`ncm_together.py` 300 行 / `ncm_online_helper.py` 房间块）
前置评估：`docs/together-cost.md`（协议、里程碑、延迟预算）

## 0. 范围与边界

| 项 | 本轮 |
|---|---|
| 交付物 | 插件端第 6 个 Tab `TOGETHER`（一起听）：页面结构、状态、交互、验收清单 |
| 不做 | 协议/加密/传输（`RoomCrypto` / `RoomTransport` / `Room` 本体，属 cost doc 的 M1–M4） |
| 不改 | 现有 5 个 Tab 的布局与行为；`ncm_state.txt` 现有字段 |
| 原则 | 一个 `Room` 状态源，插件 Tab 与游戏内 F7 读同一份状态、发同一套命令 |

**核心约束**：mod 的 F7 会把 `together …` 写进命令文件；插件 Tab 的点击必须落到**同一组方法**上。两条 UI 不得各写一套逻辑，否则状态会分叉。

## 1. 功能范围对照（游戏内 F7 ↔ 插件 Tab）

| # | 能力 | 游戏内载体 | 插件 Tab 载体 | Room 命令 | 字段 | 1.2.9 | 1.3.0 |
|---|---|---|---|---|---|---|---|
| 1 | 进入房间页 | F7 左侧「一起听」 | Tab `TOGETHER` | — | — | ✓ | ✓ |
| 2 | 创建房间 | 房间页按钮 | 右栏「创建房间」 | `create` | `room_role=host` | ✓ | ✓ |
| 3 | 复制邀请码 | 「复制邀请好友码」 | 邀请码行 +「复制」 | `copy` | `room_name_known` | ✓ | ✓ |
| 4 | 邀请码加入 | 「粘贴好友码加入」 | 输入框 /「粘贴并加入」 | `join` | `room_role=guest` | ✓ | ✓ |
| 5 | 大厅浏览 | 大厅列表 + 翻页 | 左栏 LOBBY +「刷新」 | `lobby` | `lobby_state`、`lobby_room=` | ✗ | ✓ |
| 6 | 大厅加入 | 点条目 | 行内「加入」 | `lobby_join` | 同上 | ✗ | ✓ |
| 7 | 成员栏 | 房间成员栏 | 右栏成员列表 | — | `room_member=` | ✓ | ✓ |
| 8 | 跟随播放 | 「跟随播放」 | 当前曲条「跟随」 | `accept` / `deny` | `room_request`、`room_song` | ✓ | ✓ |
| 9 | 自动接受 | 开关 | 当前曲条开关 | `auto 0/1` | `room_auto` | ✓ | ✓ |
| 10 | 当前曲与进度 | 房间顶部 | NOW PLAYING 条 | — | `room_track`/`room_artist`/`room_position`/`room_track_state` | ✓ | ✓ |
| 11 | 房间队列 | 房间队列 + 翻页 | ROOM QUEUE（24 行） | `queue <first>` | `room_queue_*`、`room_queue_pending/error` | ✓ | ✓ |
| 12 | 好友点歌 | 搜索页「房间点歌」 | 搜索页新增同按钮 → 提示已提交 | `suggest` | — | ✓ | ✓ |
| 13 | 点歌审核/处理 | 房间成员栏「好友点歌」 | 右栏 SUGGESTIONS | `suggest_add/next/deny` | `room_suggestion=` | ✓ | ✓ |
| 14 | 跳歌投票 | 房间投票条 | 底部投票条 | `vote` / `confirm_skip` / `vote_setting` | `room_vote_count/needed/voted/voting` | ✓ | ✓ |
| 15 | 一起听设置 | 「一起听设置」弹窗 | 右栏设置区 | `request_setting`/`review_setting`/`vote_setting` | `room_requests/room_review/room_voting` | ✓ | ✓ |
| 16 | 房间名称 | 设置弹窗输入 | 右栏房名输入 + 粘贴 | `title <text>` / `title -` | `room_title` | ✗ | ✓ |
| 17 | 公开房间 | 设置弹窗开关 | 右栏「公开」开关 | `public 0/1` | `room_public` | ✗ | ✓ |
| 18 | 房间聊天 | 房间页「房间聊天」 | 左栏 CHAT 面板 | `chat` / `chat_watch` / `chat_clipboard` | `room_chat=`、`room_chat_draft*` | ✗ | ✓ |
| 19 | 重新连接 | 「重新连接」 | 右栏按钮 | `reconnect` | `room_reconnecting` | ✓ | ✓ |
| 20 | 房间提示 | 房间页提示行 | 页面顶部 notice 行 | — | `room_notice` | ✓ | ✓ |

版本门槛：5/6/16/17/18 只在双方都 ≥1.3.0 时才有意义。协议无法探测对端版本，混版房间下 `chat`/`title` 会被 1.2.9 端整条丢弃——**UI 不做隐藏，改为在设置区注明**（见 §5 第 12 条）。

## 2. Tab 与页面结构

### 2.1 注册点（3 处，缺一不可）

| 位置 | 改动 |
|---|---|
| `src/PlayerView.cs:391-395` | 追加 `tabs.Children.Add(Tab("together", "TOGETHER", "一起听：房间与大厅"));`（置于 RADIO 之后，第 6 位） |
| `PlayerView.BuildPages()` | 追加 `pages.Children.Add(TogetherPage());`（顺序必须与 `ShowPage` 数组一致） |
| `ShowPage()` 的 `pages` 数组 | 追加 `"together"` |

### 2.2 已入房（host / guest 同构，guest 隐藏房主专属区）

```
┌ TOGETHER / ROOM ──────────────────────────────────────── [重新连接] [离开房间] ┐
│ room_notice（有才显示，Mono 9.5、Muted、单行省略）                              │
├─────────────────────────────────────────────┬───────────────────────────────┤
│ NOW PLAYING  (Card, 高 88)                   │ ROOM  (Card)                  │
│  ▶ 歌名            03:12 / 04:21             │  HOST · 房名                  │
│    歌手                                      │  邀请码 3d45…c776  [复制]      │
│  [跟随播放]  自动接受 (开关)                  │  成员 3                       │
├─────────────────────────────────────────────┤   ● 房主名 (你)   HOST        │
│ ROOM QUEUE            [上一页] [下一页]       │   ○ 好友A                     │
│  #  TRACK                            状态     │   ○ 好友B                     │
│  01 歌名（当前行黄）                          │  [公开 ✓]  (1.3.0, host)      │
│  02 …                                        │───────────────────────────────│
├─────────────────────────────────────────────┤ SUGGESTIONS  (host only)      │
│ CHAT (1.3.0)                          0/120  │  歌名 — 好友A                 │
│  12:01 好友A  文本                            │  [队尾] [下一首] [拒绝]        │
│  12:02 你     文本（黄竖线）                  │───────────────────────────────│
│  [输入…]  [粘贴] [发送]                       │ SETTINGS                      │
│                                              │  投票跳歌 ✓  好友点歌 ✓        │
│                                              │  点歌审核 ✓  房名 [____]       │
└─────────────────────────────────────────────┴───────────────────────────────┘
```

### 2.3 未入房（idle，整页宽单卡片）

```
┌ TOGETHER / LOBBY ──────────────────────────────────────────────── [刷新] ┐
│ [邀请码 96 hex____________________]  [加入房间] [粘贴并加入]   [创建房间] │
│ ─────────────────────────────────────────────────────────────────────── │
│                                                                         │
│            还没有公开房间。也可以让好友把邀请码发给你。                     │
│            房间只同步“放哪首、到哪了”，不转发音频。                        │
│            VIP 歌曲需要各自的账号有 VIP。                                 │
│            房主退出后原房间失效，除非房主在本机重新开房。                    │
│                                                                         │
└─────────────────────────────────────────────────────────────────────────┘
```

两条版式规矩（写进 `AGENTS.md`）：

1. **动作按钮属于它操作的容器**——刷新放在大厅卡片的页头里，不再悬在页面级页头。
2. **空态按所在容器居中**——空态是整张卡片的内容，所以在整页宽里居中；不要用「主区 + 右侧浮动卡片」的残余列去承载它。

「上次房间」行只在有记录时出现，位于大厅列表上方（进入有记录态时替换空态区）：

- 客人记录：`上次房间 · 房名 · 3 人 · 2 小时前  [重新加入] [清除]`
- 房主记录（有密钥）：`上次你是房主 · 房名 · 2 小时前  [重新开房] [清除]`
- 房主记录（密钥缺失/损坏）：`上次你是房主，该房间已失效  [重新创建] [清除]`

### 2.4 尺寸与样式（全部取自现有 token，不引入新色）

| 元素 | 规格 |
|---|---|
| 页边距 | `18,16,18,14`（同 `BuildPages`） |
| 主/右栏 | `Star` + `320`，栏间距 14 |
| 区块标题 | `SectionLabel()`：6×6 黄方块 + 8px 间隔 + Mono 9 SemiBold Muted |
| 卡片 | `Theme.Card(child, 12)`：Ground700 底、Grid 1px、内距 12 |
| 页头 | DockPanel，`Margin(0,0,0,16)`，右侧放动作按钮 |
| 按钮 | `GhostButton()`：高 30、内距 14、11px、右距 8；主操作用 `Theme.S("Primary")` 且仅「创建房间」一处 |
| 行 | 房间队列行高 34（标题 12/副行 9.5）；成员行 26；聊天行 22–34 自适应 |
| 数字/时间 | `Mono(text, 9~10, …)`，等宽；进度与票数右对齐 |
| 强调色 | 只用 Yellow：当前曲行、HOST 徽标、自己的聊天竖线、未读计数 |
| 输入 | `Theme.S("Input")`，高 28（房名）/ 30（聊天） |
| 开关 | `Theme.S("Chip")`（多选方块）或 `Tick`，与设置页一致 |
| 空态 | 12px Muted 居中，`IsHitTestVisible=false`（同 `_queueEmpty`） |

## 3. 状态与交互流转

### 3.1 UI 状态机

| 状态 | 判定 | 页面表现 |
|---|---|---|
| `idle` | `room_role` 空 | §2.3 |
| `host` | `host` | §2.2，显示 SUGGESTIONS / 公开 / 设置 |
| `guest` | `guest` | §2.2，隐藏房主专属；显示「跟随」/「自动接受」 |
| `connecting` | 点了创建/加入，尚无 `room_role` | 按钮禁用 + notice「正在连接…」 |
| `reconnecting` | `room_reconnecting=1` | 顶部黄条「房间正在重连…」+ 禁用发送 |
| `mirrored` | 助手占锁（`_lockedOut`） | 全页只读，顶部「由在线助手接管」 |

### 3.2 动作表（控件 → 方法 → 反馈）

| 控件 | 调用 | 立即反馈 | 完成信号 |
|---|---|---|---|
| 创建房间 | `Room.Create()` | 按钮禁用、notice「正在创建…」 | `room_role=host` |
| 复制邀请码 | `Room.CopyInvite()` | 按钮文案变「已复制」1.5 s | 剪贴板含 96 hex |
| 加入（输入框） | `Room.Join(text)` | 校验 96 hex，非法则输入框描边 Yellow | `room_role=guest` |
| 粘贴并加入 | `Room.JoinClipboard()` | 同上 | 同上 |
| 重新加入上次房间 | `Room.RejoinLast()` | 行内转圈「正在连接…」 | `room_role=guest`；45 s 内无房主 presence 则提示「房间可能已结束」 |
| 清除上次房间 | `Room.ForgetLast()` | 行消失 | 文件删除 |
| 刷新大厅 | `Room.Lobby()` | 列表骨架 + 「刷新中」 | `lobby_state=ready` |
| 加入大厅房 | `Room.Join(invitation)` | 行内按钮转圈 | `room_role=guest` |
| 离开 | `Room.Leave()` | 二次确认（行内确认，非弹窗） | `room_role` 空 |
| 重新连接 | `Room.Reconnect()` | 黄条 | `room_reconnecting=0` |
| 跟随 | `Room.Accept(nonce)` | 按钮变「跟随中」 | 本地起播 / 失败提示 |
| 拒绝 | `Room.Deny(nonce)` | 当前曲条消失 | `room_pending` 清空 |
| 自动接受 | `Room.SetAuto(bool)` | 开关立即变 | `room_auto` |
| 队列翻页 | `Room.QueuePage(first)` | 保留滚动位置，行转灰 | `room_queue_row` 更新 |
| 点歌（guest，搜索页） | `Room.Suggest(serial, index)` | 按钮变「已提交」 | 提示「点歌已提交 · 歌名」 |
| 队尾/下一首/拒绝（host） | `Room.Decide(nonce, action)` | 行消失 | `room_suggestion` 减少 |
| 投票 | `Room.Vote()` | 票数 +1（本地乐观） | `room_vote_count` |
| 确认跳歌（host） | `Room.ConfirmSkip()` | 按钮禁用 | 本地切歌 |
| 三个开关（host） | `Room.SetRequests/Review/Voting(bool)` | 开关立即变 | 字段同步 |
| 公开（host） | `Room.SetPublic(bool)` | 开关立即变，附提示「公开后大厅可见」 | `room_public` |
| 房名（host） | `Room.SetTitle(text)` | 输入即时回显，200 ms 去抖 | `room_title` |
| 聊天发送 | `Room.Chat(text)` | 输入清空、消息乐观插入（灰色待确认） | 收到同 nonce 回显转正 |
| 打开聊天 | `Room.ChatWatch()` | 轮询加速由 Room 负责 | — |
| 粘贴（聊天/房名） | `Room.ChatClipboard()/TitleClipboard()` | 草稿填入输入框 | `room_chat_draft_id` 变化 |

### 3.3 与游戏内 F7 的一致性规则

1. 命令名完全沿用上游：mod 写 `together create`，Tab 点「创建」调同一方法——**命令解析器只有一份**。
2. 状态只有一个来源：`Room` → `Engine.Publish()` 写 `room_*` → mod 读；Tab 也从同一对象渲染（不另存一份 UI 状态）。
3. 谁占锁谁负责网络：助手在跑时 `Room` 不发起 ntfy，只镜像 `ncm_state.txt` 的 `room_*`/`lobby_*`/`room_chat`（需要**多值行解析**，现有 `HelperState()` 是单值字典，须新增 `HelperRows()`）。
4. 游戏没开也能用：插件允许脱离游戏建房/加入（与现有「脱离游戏播放」一致）；游戏开起来时 mod 的 F7 会显示同一房间。

### 3.4 房主离开后（上游原生行为，必须照抄）

上游在两种情况下都**不清空客人的本地播放**——`player.stop()` 不在这两条路径里：

| 触发 | 客人端字段变化 | 客人的音乐 | 房间页 |
|---|---|---|---|
| 房主点「退出房间」（发 `leave` 包） | 立即清 `room_host`/`room_current`/`room_pending`/`room_queue`/`room_page`/投票与设置镜像 | **继续播**最后同步的那首（队列已被换成单曲）；唱完即停，不会接下一首 | 成员只剩自己和其它客人；当前曲、队列空白；**无提示**，角色仍是 guest |
| 房主崩溃/断网（presence 270 s 过期） | 同上 + `room_reconnecting=1` | 同上 | 顶部「房间正在重连…」，每 20 s 发一次 `sync_get`，**不会自动退房**，一直等到房主回来或用户手动离开 |

两个必须照抄的副作用：

1. **客人退不掉播放控制**：`room_role == 'guest'` 时，18 条本地播放命令永久被拦（「播放由主持人控制」），房主走了也不解除——客人只能先「离开房间」才能自己切歌。
2. **单曲队列**：跟随时队列被替换成 `[(song,{})]`，房主离开后播完即止；恢复原来的歌单不会自动发生。

插件 Tab 的对应处理：`leave` 到达后显示「房主已离开房间」提示条 + 一键「离开房间」/「另建房间」；presence 过期则显示重连条并提供「离开房间」。这与上游的"沉默"有意不同，但属于提示层，不改状态。

### 3.4.1 重新加入上次房间（插件新增能力）

上游不保存邀请码，退出即失忆；插件补这一层，但**不改变协议**：

| 项 | 规则 |
|---|---|
| 存哪 | `%LOCALAPPDATA%\HD2Phone\ncm_room_last.json`（与其它 `ncm_*` 同目录） |
| 存什么 | `invitation`、`role`、`title`、`host`(显示名)、`members`、`saved_at`(epoch ms)、`host_key_id`(仅 host 记录)；**不存**账号、聊天 |
| 何时写 | 加入成功、房名/成员/曲目变化时（去抖 5 s）；主动离开**不清除** |
| 何时清 | 用户点「清除」；或重新加入失败后用户选择清除；**客人记录**超过 7 天 UI 不再展示（文件保留），**房主记录**只要密钥还在就一直展示 |
| 怎么用 | 只在 idle 态显示「上次房间」一行，点击 = `Room.Join(invitation)`（**以客人身份**），不自动加入、不自动重试 |
| 房主记录 | 有可用私钥 → 「上次你是房主 · 房名」+「重新开房（原房间）」；无密钥 → 「该房间已失效」+「重新创建」 |
| 失败判定 | 加入后 45 s 内未收到房主 presence → 提示「房间可能已结束」+「清除记录」；期间不阻塞用户点离开 |
| 安全 | 邀请码等同入场凭据，文件只写本地；设置页提供「清空房间记录」；文档注明「共享该文件等于分享房间」 |

### 3.4.2 房主身份持久化（插件新增能力）

上游的房主密钥是**会话级、不可导出**的 CNG 密钥：`BCryptGenerateKeyPair` 生成，只导出 `ECCPUBLICBLOB`，`__del__` 里销毁。所以上游房主一退出，原房间永久死亡。插件改为可恢复：

| 项 | 规则 |
|---|---|
| 生成 | `CngKey.Create(CngAlgorithm.ECDsaP256, name, ExportPolicy = AllowPlaintextExport)`，建房时与 upstream 同样的 P-256 |
| 导出 | `CngKey.Export(CngKeyBlobFormat.EccPrivateBlob)`（8 B magic + X + Y + d） |
| 存储 | `ncm_room_host.dat`：DPAPI `CurrentUser` 加密的 `{private_blob, room_key_32hex, room_name, title, created_at, closed_at}`；一个文件一个房间 |
| 恢复 | 启动时 `CngKey.Import(..., EccPrivateBlob)` → 同一公钥 → 同一 `sender=sha256(pub)[:16]` → 同一邀请码 |
| 何时销毁 | 用户点「清空房主密钥」；或建房前发现旧密钥已损坏（导入失败则删除并提示） |
| 主动退房 | **保留**密钥，写 `closed_at`；idle 态提供「重新开房（原房间）」，客人不必重新粘贴邀请码 |
| 单实例 | 恢复前尝试 `ncm_room_host.lock`（独占）；已有进程在用同一密钥 → 拒绝并提示「另一个实例正以房主身份运行」 |
| 显示名 | `room_name`（`together name`）不在邀请码里，必须与密钥一起存，否则恢复后客人看到无名成员 |
| 安全 | DPAPI 挡跨用户/拷走文件，挡不住同账号恶意程序；设置页提供「清空房主密钥」并注明风险 |
| 兼容 | 协议层无差异；客人端只认公钥指纹，所以恢复即"房主回来了"（`room_reconnecting` 自动清零） |
| 不支持的 | 跨设备迁移（要迁移必须导出明文私钥，不做）；同一密钥在两个插件实例/两个助手进程同时使用 |

### 3.5 混版房间（1.2.9 对 ↔ 1.3.0 对）

前提：mod 与助手必须同版本（Data Hub 逐字节匹配），所以"混版"= 两对客户端版本不同。

| 能力 | 1.2.9 ↔ 1.2.9 | 1.3.0 ↔ 1.3.0 | 1.2.9 ↔ 1.3.0 |
|---|---|---|---|
| 播放/队列同步 | ✓ | ✓ | ✓ 相同（v2 报文未变） |
| 点歌 / 审核 | ✓ | ✓ | ✓ |
| 投票跳歌 / 设置 | ✓ | ✓ | ✓（`settings` 仍是 3 个布尔） |
| 大厅发现 | ✗ | ✓ | 1.2.9 端无大厅代码：既看不到别人，也不会被看到 |
| 房名 `title` | ✗ | ✓ | 1.3.0 端设置并显示；1.2.9 端**收不到也显示不了**（键白名单丢弃） |
| 公开开关 | ✗ | ✓ | 仅影响大厅列表，1.2.9 端无感 |
| 聊天 `chat` | ✗ | ✓ | 1.3.0 发送方本地仍显示自己那条（乐观记录），1.2.9 端**完全收不到**；无任何错误提示 |

结论：混版不缺"能不能一起听"，缺的是**房名、公开、聊天三样感知**，且是静默丢弃。所以 Tab 不隐藏这些控件，只在设置区注明（§5 第 12 条），并在聊天发送后若 30 s 内无任何他人消息时提示「对方版本可能低于 1.3.0」——这是 upstream 没有的诊断。

## 4. 组件清单

### 4.1 复用

| 构件 | 位置 | 用途 |
|---|---|---|
| `Tab()` / `ShowPage()` / `TabRef` | `PlayerView.cs:467` / `:2292` | 第 6 个标签与切换 |
| `SectionLabel()` | `:3077` | 所有区块标题 |
| `Theme.Card()` / `Theme.S("Ghost"/"Primary"/"Input"/"Chip")` | `Theme.cs:92` / `Ui.xaml` | 卡片、按钮、输入、开关 |
| `GhostButton()` / `Mono()` | `:3064` / `:3101` | 动作按钮、等宽数字 |
| `ReadyRow()` / `FindScrollViewer()` | `:2362` / `:1939` | 列表行与滚动定位 |
| `TrackRow()` 的列宽与行高规范 | `:2914` | 房间队列行照此比例（36/Star/70），但不复用实现（房间行只有标题） |
| `SysRow()` / `SettingRow()` | `:1140` / `:2204` | 设置区与右栏信息行 |
| `I18n.Text()` / `Apply()` | `I18n.cs` | 双语 |

### 4.2 新增

| 文件 | 类型 | 职责 | 估计行数 |
|---|---|---|---|
| `src/PlayerView.Together.cs` | `sealed partial class PlayerView` | `TogetherPage()`、`RefreshTogether(UiState)`、各控件事件 | 550–650 |
| `src/RoomView.cs` | `RoomView` + `RoomMember` + `RoomSuggestion` + `RoomChatLine` + `LobbyRoom` | UI 只读视图模型（由 `Engine.Snapshot()` 填充） | 100–140 |
| `src/RoomChatStore.cs` | `RoomChatStore` | `ncm_room_chat.json` 读写：按邀请码分桶、每桶 100 条、最多 5 桶、1 s 去抖、清空入口 | 80–100 |
| `src/RoomLastStore.cs` | `RoomLastStore` | `ncm_room_last.json` 读写：邀请码/角色/房名/人数/时间、5 s 去抖、7 天过期、清除 | 50–70 |
| `src/RoomHostKeyStore.cs` | `RoomHostKeyStore` | 房主密钥：CNG 可导出 P-256 生成、DPAPI 加解密、`ncm_room_host.dat`、独占锁、清除 | 90–110 |
| `src/UiState.cs` | 追加 `public RoomView Room = new RoomView();` | 状态入口 | +3 |
| `src/Lang/zh-CN.json` / `en.json` | 约 42 个键 | 见 §4.4 | +84 行 |

`PlayerView` 当前是 `public sealed class`，改成 `public sealed partial class` 即可拆分，不动其余文件。

### 4.3 UiState / RoomView 字段

| 分组 | 字段 |
|---|---|
| 房间 | `Role`(`""`/`host`/`guest`)、`Notice`、`Reconnecting`、`PendingNonce`、`PendingSong` |
| 曲目 | `TrackTitle`、`TrackArtist`、`TrackState`、`Position`、`Duration` |
| 队列 | `QueueFirst`、`QueueTotal`、`QueueOrder`、`QueueCurrent`、`QueueRows`(List\<string\>)、`QueuePending`、`QueueError` |
| 成员 | `Members`(List\<RoomMember{Role,Name,Self}\>) |
| 点歌 | `Suggestions`(List\<RoomSuggestion{Nonce,Name,Title}\>) |
| 投票 | `VoteEnabled`、`VoteCount`、`VoteNeeded`、`Voted`、`VotingOn`、`RequestsOn`、`ReviewOn` |
| 1.3.0 | `Public`、`Title`、`Chat`(List\<RoomChatLine{Nonce,Mine,Name,Text,At}\>)、`ChatDraft`、`ChatDraftKind` |
| 大厅 | `LobbyState`(`idle`/`loading`/`ready`/`error`)、`LobbyRooms`(List\<LobbyRoom{Invitation,Host,Members,Track,Title,At}\>) |
| 上次房间 | `LastInvitation`、`LastRole`、`LastTitle`、`LastHost`、`LastMembers`、`LastSavedAt`、`RejoinState`(`idle`/`joining`/`dead`)、`CanResumeAsHost` |

### 4.4 新增 I18n 键（zh / en 成对）

`TOGETHER`、`一起听：房间与大厅`、`创建房间`、`复制邀请码`、`已复制`、`加入房间`、`粘贴并加入`、`邀请码无效`、`大厅`、`刷新`、`大厅读取失败，请稍后重试`、`还没有公开房间`、`加入`、`房间`、`房主`、`成员`、`你`、`离开房间`、`确认离开？`、`重新连接`、`房间正在重连…`、`由在线助手接管`、`跟随播放`、`跟随中`、`已拒绝`、`自动接受`、`房间队列`、`上一页`、`下一页`、`好友点歌`、`队尾`、`下一首`、`拒绝`、`投票跳歌`、`确认跳歌`、`人`、`公开`、`公开后大厅可见`、`房名`、`房间聊天`、`发送`、`粘贴`、`发送太快，请稍后再试`、`当前账号无法播放。VIP 歌曲需要网易云 VIP。`、`房间已重新连接`、`与房主时钟差过大，请校准系统时间`、`上次房间`、`重新加入`、`清除`、`房间可能已结束`、`上次你是房主，该房间已失效`、`重新创建`、`清空房间记录`、`重新开房（原房间）`、`房主密钥已保存`、`清空房主密钥`、`另一个实例正以房主身份运行`。

## 5. 边界情况

| # | 情况 | 处理 |
|---|---|---|
| 1 | 邀请码不是 96 hex | 输入框不提交，描边 Yellow + 行内提示，不发命令 |
| 2 | 大厅条目已过期（>125 s） | 行置灰、「加入」禁用，tooltip「已过期，请刷新」 |
| 3 | 已在房间又点加入 | 先 `leave` 再 `join`（与上游 `join_room` 一致），中间态显示 connecting |
| 4 | 房主离开 | 270 s presence 过期后进入 `reconnecting`；不自动迁移房主（上游无迁移），提示「房主已离开」 |
| 5 | 时钟差 >4 s | 收不到 play；顶部提示「与房主时钟差过大…」，日志记 `room drop future/stale` |
| 6 | ntfy 超时/5xx | 保留房间状态，标 `reconnecting`，6 s 后重试；按钮不禁用 |
| 7 | 未登录网易云 | 允许建房/加入/聊天；本地播放失败走「无法播放」提示（与 F7 一致） |
| 8 | 游戏未运行 | Tab 完全可用；`room_*` 照写，游戏开起来即可见 |
| 9 | 助手占锁 | `mirrored` 只读态；所有动作按钮禁用并 tooltip「由助手接管」 |
| 10 | VIP 歌 + 客人无版权 | 当前曲条显示歌名 + 状态「无法播放」，notice 用上游原文 |
| 11 | 聊天超 120 字 | 发送禁用，计数器变 Yellow；粘贴超长截断到 120 |
| 12 | 混版房间（1.2.9 对端） | 不禁用，设置区注明「对方版本低于 1.3.0：房名/公开/聊天不会同步」；聊天 30 s 内无他人消息再补一句版本提示（§3.5） |
| 13 | 房名清空 | 输入 `-` 或留空提交 → `room_title` 空，列表回退显示房主名 |
| 14 | 队列 900+ 行 | 只渲染当前页 24 行；翻页保留滚动位置，请求中转灰 |
| 15 | `ncm_state.txt` 被外部删除/清空 | 镜像解析返回空 → 保持上一帧 + notice「状态文件丢失」，不抛异常 |
| 16 | Full 与 Lite 同时装 | 页面检测到 `_lockedOut` 之外的第二个 owner 时提示「检测到多个插件实例」 |
| 17 | `ncm_room_last.json` 损坏/字段非法 | 忽略记录并删除文件；不阻塞创建/加入 |
| 18 | 上次房间的邀请码已失效（房主退出） | 重新加入 45 s 无 presence → 「房间可能已结束」+「清除记录」，不无限转圈 |
| 19 | 上次记录是 host 且密钥可用 | 显示「重新开房（原房间）」，恢复同一邀请码与 sender id，客人自动 `recovered` |
| 20 | 上次记录是 host 但密钥缺失/损坏 | 「该房间已失效」+「重新创建」；损坏文件直接删除并提示一次 |
| 21 | 两个实例同时恢复同一房主密钥 | 独占锁失败 → 拒绝恢复，提示「另一个实例正以房主身份运行」，不双播 |
| 22 | DPAPI 解密失败（换了 Windows 用户/机器） | 视为密钥不可用，走第 20 条；不清空客人可用的「上次房间」 |
| 23 | 记录超过 7 天 | 客人记录不再展示；房主记录只要密钥可用就展示（客人可能仍挂在原房间等待） |

## 6. 验收检查点

### A. 视觉（离屏截图逐项比对）

- [ ] Tab 排第 6，58 px 高、11 px SemiBold、选中 2 px 黄下划线
- [ ] 页边距 18/16/18/14；主/右栏 Star+320，间距 14
- [ ] 所有区块标题为黄方块 + Mono 9；所有数字等宽
- [ ] 卡片 Ground700 + Grid 1px；无第二强调色
- [ ] 当前曲行、HOST 徽标、自己聊天竖线为 Yellow，其余灰阶

### B. 行为（每条一次手工/离屏回归）

- [ ] 创建 → 复制 → 另一实例粘贴加入 → 两端成员列表互见
- [ ] 主持人换歌/seek → 客人曲目与进度跟随（外推，误差 <2.5 s）
- [ ] 队列翻页 → 24 行与主持人一致；请求中显示 pending
- [ ] 客人点歌 → 主持人待办出现 → 三个动作各验一次
- [ ] 投票：2 人房 1 票不足、2 票通过；主持人确认后切歌
- [ ] 公开开 → 大厅出现（≤48 s）→ 关闭 → 列表 125 s 内消失
- [ ] 房名修改 → 对端与大厅列表同步
- [ ] 聊天：双向收发、自己消息标记、2.5 s 限流提示、超 120 字禁用
- [ ] 断网 30 s → 重连提示 → 恢复后状态一致
- [ ] 助手占锁时整页只读
- [ ] 退出房间 → idle 出现「上次房间」→ 点「重新加入」以客人身份回到原房间，标题/成员恢复
- [ ] 房主退出（进程不重启）→ 点「重新开房（原房间）」→ 邀请码不变，仍在房中的客人 20 s 内自动恢复
- [ ] 房主重启插件 → 「重新开房」仍可用（DPAPI 密钥导入成功），房名与成员名恢复
- [ ] 换 Windows 用户/删掉 `ncm_room_host.dat` → 降级为「该房间已失效」，不崩
- [ ] 同时开两个插件实例点「重新开房」→ 第二个被拒并提示

### C. 与游戏内 F7 一致

- [ ] 同一房间内，Tab 与 F7 的成员数、当前曲、队列页、票数完全一致
- [ ] 在 Tab 点「下一首」（host 队列操作）与在 F7 点，行为相同
- [ ] `together create`（外部写命令文件）与 Tab 点「创建」效果相同

### D. Verify 自动断言（新增 `CheckTogetherUi`）

1. 6 个 Tab、顺序与 `ShowPage` 数组一致
2. `idle` + 空大厅 → 创建/加入可见，空态文案存在
3. `host` 3 成员 → 邀请码按钮可点、SUGGESTIONS 可见
4. `guest` → 公开/设置/SUGGESTIONS 折叠
5. 大厅过期行 → 加入按钮 `IsEnabled == false`
6. 120 字聊天 → 发送按钮禁用
7. `reconnecting=1` → 重连条可见
8. `RoomView` 各 List 为 null/空 → 建页不抛异常
9. `RoomLastStore` 往返：写入→读回字段一致；`saved_at` 超 7 天 → 客人记录不展示；`role=host` 且有密钥 → 有「重新开房」
10. `RoomHostKeyStore`：生成→DPAPI 写→读回→签名可被公钥验签；篡改一字节 → 导入失败且文件被清理；两实例抢锁只有一个成功

### E. 回归

- [ ] 现有 5 Tab 切换、播放、歌词、Data Hub 交付、Ffmpeg 检测全部照旧
- [ ] `docs/window.png` 需重拍（多了一个 Tab）

## 7. 细步实施清单

| # | 步骤 | 落点 | 验收 | 估时 |
|---|---|---|---|---|
| 1 | 注册第 6 个 Tab 与空页 | `PlayerView.cs` 三处 + `TogetherPage()` 空壳 | 能切换、截图无破版 | 0.2 d |
| 2 | `RoomView` 模型 + `UiState.Room` + 假数据注入 | `RoomView.cs`、`UiState.cs` | Verify 建页通过 | 0.3 d |
| 3 | 右栏 ROOM 卡片（角色/房名/邀请码/复制/离开/重连） | `PlayerView.Together.cs` | host/guest 两态截图 | 0.3 d |
| 4 | NOW PLAYING 条（两种数据来源 + 跟随/自动接受） | 同上 | 假数据下按钮状态正确 | 0.3 d |
| 5 | ROOM QUEUE（24 行、当前行、pending/error/空态） | 同上 | 翻页与滚动位置正确 | 0.4 d |
| 6 | 成员列表 + 投票条 | 同上 | 票数/阈值显示与上游一致 | 0.3 d |
| 7 | SUGGESTIONS（host）+ 搜索页「房间点歌」入口 | 同上 + `SearchPage()` | 三动作各一次 | 0.4 d |
| 8 | 设置区（3 开关 + 公开 + 房名 + 粘贴/去抖） | 同上 | 开关与字段双向同步 | 0.4 d |
| 9 | CHAT（24 条、输入、粘贴、计数、限流态）+ 落盘 | 同上 + `RoomChatStore.cs` | 双向收发、限流提示、重启后历史还在 | 0.6 d |
| 10 | 大厅（列表/刷新/加入/过期/三态） | 同上 | 过期行禁用、刷新可重试 | 0.4 d |
| 11 | idle 态串联（创建/加入/说明/connecting）+「上次房间」行 | 同上 + `RoomLastStore.cs` | 从空态到入房全流程；重新加入可用 | 0.5 d |
| 12 | 房主密钥与「重新开房」（DPAPI、独占锁、房名恢复） | 同上 + `RoomHostKeyStore.cs` | 重启后原邀请码复活；客人自动 recovered | 0.5 d |
| 13 | 镜像态（助手占锁只读 + 多值行解析） | `Engine.HelperRows()` + 页面 | 占锁时只读、字段正确 | 0.4 d |
| 14 | I18n 双语 48 键 | `src/Lang/*.json` | 切 en 无中文残留 | 0.3 d |
| 15 | Verify `CheckTogetherUi` 10 条 + 截图 + 文档 | `tests/Verify.cs`、`docs/` | 全绿、窗图更新 | 0.6 d |

合计 **≈5.8 人日**（纯 UI；不含 `Room`/加密/传输的 M1–M4）。步骤 1–12 可在 `Room` 未完成前用假数据并行推进；13–15 需要 `Room` 至少能产出状态。

## 8. 已定事项与遗留

| # | 事项 | 决定 |
|---|---|---|
| 1 | 聊天持久化 | **落盘**：`%LOCALAPPDATA%\HD2Phone\ncm_room_chat.json`，按邀请码分桶，每桶最近 100 条、最多保留 5 个桶；退房不删，便于重进/重启后回看。写入按 1 s 去抖，读取在 `Room` 初始化时。隐私：文件不写账号信息，仅 nonce/名字/正文/时间；设置页提供「清空聊天记录」 |
| 2 | 大厅分页 | **不分页**，照抄上游一次 ≤30 条、按时间倒序 |
| 3 | Tab 命名 | 标签 `TOGETHER`，中文 tooltip「一起听」 |
| 4 | 房主迁移 | 不迁移（上游无）。Tab 在房主离开提示条里给「离开房间」「另建房间」两个动作 |
| 5 | 混版房间 | 不隐藏 1.3.0 控件；设置区注明差异，聊天 30 s 无他人消息时补一句版本提示（见 §3.5） |
| 6 | **重新加入上次房间** | 落盘 `ncm_room_last.json`（邀请码/角色/房名/人数/时间，5 s 去抖、7 天过期）；只在 idle 显示，手动点击，**以客人身份**加入；提供「清除」；不自动重连（见 §3.4.1） |
| 7 | **房主身份持久化** | CNG 可导出 P-256 + DPAPI 存 `ncm_room_host.dat`；主动退房保留，idle 给「重新开房（原房间）」；独占锁防双实例；房名一起存（见 §3.4.2） |

仍待真机确认：

1. mod 的 F7 房间页对 `room_chat` / `lobby_room` 的渲染细节（我们只能按字段猜布局）。
2. 1.3.0 大厅列表在条目很多时的滚动手感（上游 30 条上限，理论上不会卡）。

