# HD2 Music 1.5.0 跟进设计

日期：2026-12-13  
状态：待审批

## 目标与原因

上游 1.5.0 修改了助手与模组壳的交付协议，并把状态目录迁到 `%LOCALAPPDATA%\HD2Music-RustPreview\Data`。本地插件仍只认 `%LOCALAPPDATA%\HD2Phone`，并且解锁头导入依赖助手目录里的 Python `_hd2runtime*.pyd`。如果不适配，1.5.0 模组会一直停在握手等待，插件无法交付主体，状态栏会误报“Mod版本未知”。

本次要达成：

1. 插件能在没有官方 Rust 助手的情况下完成 1.5.0 握手、交付和状态输出。
2. 1.2.6–1.4.0 的既有握手、导入、状态栏和播放行为零回归；插件仍然“无游戏可播放、退出游戏继续播放”。
3. 跟进那些与插件直接相关的上游新增项：数据目录迁移提示、SMTC 联网匹配的隐私边界、模组设置持久化文件；不做第三方联网歌词匹配，不复制 F7 视觉特效。

## 非目标

- 不实现 QQ 音乐 / LRCLIB 的联网歌词匹配，也不把歌名等信息发给第三方。
- 不实现游戏内 40 项特效、F7 页面、新字形协议；这些属于 mod 与官方助手。
- 不把“游戏正在运行/握手成功”设为插件播放的前提。
- 不改变 1.2.6–1.4.0 的 session 判定、解锁头写入位置和已导入行格式。
- 不修改模组文件或上游发布包。

## 已核对的事实

- 1.5.0 mod 在 `%LOCALAPPDATA%\HD2Music-RustPreview\Data` 写 `hd2_music_start.dat`，session 前缀 `f1cf0ce90f76fb1f01814a70`；`ready.dat` 必须是 65 字节 `HD2R2` 回执；`data.dat[8:40]` 必须是 32 个零字节。
- 回执 = `HD2R2` + 12B nonce + ChaCha20-Poly1305(32B unlock, AAD=请求原文) + tag，AAD 必须逐字节等于 `hd2_music_start.dat` 的当前请求。底层 ChaCha20/Poly1305 原语与 1.4.0 逐字节相同，8 模块结构不变。
- 1.5.0 发布 ZIP 只有 Arsenal ZIP、说明和 Rust exe；不再有 `runtime/python.exe` + `_hd2runtime*.pyd`，也没有 `ncm_update_version.txt`。当前 `DataHub.Import.cs` 的导入路径找不到 pyd，会直接失败。
- Rust exe 内有明文 `deployment-manifest.json`（session、stream_size、stream_digest、unlock_digest 等）和 32 字节 unlock；本地已验证 unlock 的 SHA-256 与 `unlock_digest` 相符。
- 1.5.0 mod 的 `NET.dir` 仍是 `HD2Phone` 作为基线；仅当 RustPreview Data 里的 `ncm_state.txt` 的 `time=` 在 5 秒内才切到 RustPreview。插件若没有 1.5.0 会话，就必须继续只写旧目录。
- 1.2.6–1.4.0 依旧用 `HD2Phone`、原样回显 `ready.dat`、把 unlock 写进 `data.dat[8:40]`；这些路径必须保持可用。

## 方案

1. **协议适配（选中）**：扩展 `DataHub` 为按 session 分流的双协议适配器；保留旧版导入和交付，新增 Rust2 导入和回执生成。状态文件按活动会话写到 mod 实际读取的根目录。风险集中在少量文件，旧版零改动路径可回归验证。
2. **整体迁移根目录**：把 `Util.Root` 切到 RustPreview 并为旧版反兼容。统一但触及所有状态、设置、锁文件和诊断输出，回归面最大。
3. **完整对齐上游**：再做 SMTC 联网匹配、40 项模组选项 UI、字形协议。超出本次交付，且引入第三方隐私边界与产品语义冲突。

## 设计

### 1. 握手与交付

- 在 `Payload` 增加协议标签（`Legacy` / `Rust2`）和活动根目录；`Known` 表新增 1.5.0 行，session `f1cf0ce90f76fb1f01814a70`，stream 大小/摘要来自 exe 内 manifest。
- `Tick()` 按 session 解析协议。Legacy 继续走 `FindMedia` → 覆盖 unlock → `Deliver` → 原样回显 `ready.dat`。Rust2 走新分支：从 `hd2_music_start.dat` 读完整请求，生成 12 字节随机 nonce，用固定的 1.5.0 channel key 加密 unlock（AAD 为请求原文），拼成 `HD2R2 + nonce + ciphertext + tag` 写入 `ready.dat`；`data.dat` 写原始 stream 且 `[8:40]` 强制清零。
- Rust2 的 channel key 取自 1.5.0 游戏壳，作为协议常量固定在代码中并加 Verify 向量断言；它不同于助手 unlock，不随用户 ZIP 变化。
- 请求变化时重算回执；请求撤销时清 session 但保留仍对当前 pid 有效的 ModVersion。
- session 根目录来自协议：`HD2Music-RustPreview\Data` vs `HD2Phone`。`Candidates()` 在 Rust2 下只从新根/新库目录找 stream。

### 2. 导入 1.5.0 发布 ZIP

- `DataHub.Import.cs` 先识别 ZIP 形态：有 `runtime/python.exe` + `_hd2runtime*.pyd` 走旧 ProbeScript；有内嵌 `deployment-manifest.json` 的 `.exe` 走新探针。
- 新探针只读 exe 中的 manifest JSON（session、stream_size、stream_digest、unlock_digest）和 32 字节 unlock；unlock 通过 digest 匹配定位，避免依赖固定偏移。校验 `sha256(unlock) == unlock_digest` 后才接受。
- 1.5.0 ZIP 没有 `ncm_update_version.txt`：版本号从 ZIP 文件名的 `1.5.0` 提取，解析失败才写 `unknown`。
- 旧的 `UnlockedDigest`（覆盖 unlock 后 stream 的摘要）在 Rust2 下不适用：改为缓存原始 stream 摘要 `stream_digest`，交付时清零 `[8:40]`。存储格式加 `V=2` 字段，旧 V=1 行照常读取。
- 导入速度和取消响应：exe 约 12 MB，扫描必须限时且每轮检查取消；失败信息沿用现有中英键，不新增英文硬编码。

### 3. 状态/命令路由与锁

- `Util.Root` 保持 `HD2Phone`，避免影响现有设置、缓存、诊断路径。新增 `DataHub.ActiveModRoot`，由当前握手协议决定；`Engine` 在写 `ncm_state.txt`、`ncm_browser.txt`、`ncm_cmd_*` 时写入活动根。
- 1.5.0 的 mod 只有在 RustPreview 根的 `ncm_state.txt` 带 5 秒内 `time=` 时才切到新根；因此活动根为 Rust2 时必须持续写新鲜 state，并在切换回旧版时停止写新根，防止两个版本互相读脏。
- 助手锁：先确认 1.5.0 Rust 助手的锁文件位置和语义，再扩展 `Engine.TryLock`。目标是“助手在跑 → 插件只读；插件在跑 → 助手不写同一根目录”，不引入双写竞争。
- 状态栏版本仍由 session 解析；1.5.0 显示为 `Mod 1.5.0`，未知 session 仍显示导入入口。

### 4. 可选上游功能（第二阶段，P1 通过后再排期）

只做与既有插件边界不冲突的项：

- 数据目录迁移提示：在诊断/设置页显示当前 mod 读取的数据根，提示旧目录数据已由助手迁移，避免用户以为设置丢失。
- SMTC 隐私说明：展示 1.5.0 默认联网匹配会把歌名/歌手/专辑/时长发给 QQ 音乐和 LRCLIB 的说明，并给出助手 SMTC 页关闭路径；插件不代发这些请求，也不写助手的开关。
- 新模组选项（如 `rhythm_time_scale`、`world_fx_*`）：先读 `ncm_mod_settings.txt` 验证格式和写入竞争；只有确认不会与 mod 自身持久化互相覆盖，且用户有明确入口时，才考虑加入插件开关，默认关闭。否则只在诊断页列出游戏 F7 入口。

### 5. 验证与发布

- `tests/Verify.cs` 新增：Rust2 回执向量（固定 nonce/key/request 的输出比较）、`[8:40]` 全零断言、manifest/unlock digest 断言、旧版 unlocked digest 不回归、V=2 store 读写、可选功能不涉及网络。
- `cmd /c build.bat` Full + Lite + Verify 全绿；有 UI 说明新增时按 AGENTS.md 重拍 `docs/window.png` 或写明理由。
- 真机验收：分别导入 1.4.0 与 1.5.0 发布 ZIP；旧 mod 握手/F7 正常，新 mod 握手/F7 正常；助手占用锁时插件只读；版本栏显示正确；退出游戏继续播放的行为不变。
- 发版说明按 AGENTS.md 先中英预览并获确认，再推 tag；DLL 只由 Actions 构建。

Need builder-check subagent. Let's write design doc first to disk then dispatch builder check. But skill says before handover tell user reviewer reads first. We can write doc, then dispatch builder check in background/foreground? Foreground because next action depends? We can dispatch and wait; but no other work needed. Actually we can do builder check in background and meanwhile write doc? Need doc written first. Let's write now. Need ensure no conflicts with existing files; new file. Path docs/superpowers/specs/2026-12-13-hd2music-150-compat-design.md.</think:6124c78e>方案已定为“协议适配 + 第二阶段可选功能”。我先写设计文档，随后让独立审查代理按 builder check 提一次问题，再请你确认<tool_call:6124c78e>Write<arg_key:6124c78e>content</arg_key:6124c78e><arg_value:6124c78e># HD2 Music 1.5.0 协议适配设计

日期：2026-12-13

## 意图

上游 1.5.0 改了握手交付方式、数据根目录和发布包形态。本设计让本插件既能驱动 1.5.0，又保持 1.2.6–1.4.0 的既有行为，并在第一阶段稳定后选择性地跟进与插件边界不冲突的上游新增功能。

## 目标

1. 1.5.0 游戏侧 mod 能在没有官方 Rust 助手的情况下完成握手：识别 session `f1cf0ce90f76fb1f01814a70`，在 `%LOCALAPPDATA%\HD2Music-RustPreview\Data` 交付 65 字节 `HD2R2` 回执和 `[8:40]` 全零的 `data.dat`。
2. 导入 1.5.0 发布 ZIP：从 Rust exe 提取 manifest 和 unlock，校验 digest，缓存原始 stream；旧版 Python runtime/pyd 导入路径保持可用。
3. 三个目录按版本并存：RustPreview Data 只放 1.5.0 握手文件；1.5.0 的 `ncm_*` 状态写 `%LOCALAPPDATA%\HD2Music`；旧版继续写 `%LOCALAPPDATA%\HD2Phone`。由 session 分流，旧 mod 的 F7、命令和握手不受影响。
4. 第一阶段通过真机验收后，再排期与插件边界不冲突的上游功能。

## 非目标

- 不实现 QQ 音乐 / LRCLIB 联网歌词匹配，也不替用户开启该隐私选项。
- 不复制游戏内 F7 的 40 项设置 UI，不实现世界特效、棱晶拖尾、节拍时间缩放的视觉效果。
- 不修改上游 mod 或助手，不把插件改成“必须有游戏/握手才能播放”。
- 不改变旧版 session 的解锁头写入方式和交付摘要。
- 不让 PC 端绕过游戏侧 F7 的 mania 武装协议。

## 硬约束

- 所有可见文本双语；`src/Lang/zh-CN.json` 与 `src/Lang/en.json` 同时有键。样式只用现有 token，Yellow 是唯一强调色。
- 版本判定只来自握手 session，不靠扫描部署文件；仍对当前 pid 保留已握手的 ModVersion。
- 信任锚仍是用户主动选择的发布 ZIP；不把 manifest 自带 RSA 签名当作插件已验证的签名。
- net48、WPF、无新增运行时依赖优先；`cmd /c build.bat` Full + Lite + Verify 必须全绿。
- 发版说明必须先中英预览并获确认，再推 tag；DLL 由 GitHub Actions 构建。

## 已核对的事实

- 1.5.0 壳：`session_root = %LOCALAPPDATA%\HD2Music-RustPreview\Data`，challenge 前缀 `f1cf0ce90f76fb1f01814a70:`，`ready.dat` 是 65 字节 `HD2R2 + 12B nonce + 32B 密文 + 16B Poly1305 tag`，AAD 为请求原文；`data.dat[8:40]` 必须全零。底层 ChaCha20 + Poly1305、44B 帧头、LZ、8 模块结构与 1.4.0 相同。
- 1.5.0 回执的 channel key 来自游戏壳，离线实验中以 `acd6a048…a5e13a1f3` 与 unlock `d1c346ba…11b28962` 生成回执，壳验签通过并解出正文。
- 1.5.0 Rust exe 内含明文 `deployment-manifest.json`：`session`、`stream_size=348069`、`stream_digest=b9d43a35…c7472e536`、`unlock_digest=3e1a7e24…5a95c`；32 字节 unlock 以裸字节存在于 exe，SHA-256 与 manifest 一致。
- 1.5.0 外层 ZIP 只有内层 Arsenal ZIP、说明、Rust exe；没有旧导入器依赖的 `ncm_update_version.txt`、`runtime/python.exe`、`_hd2runtime*.pyd`。
- 1.5.0 mod 的 `state_dir` 默认 `HD2Music`，只有当 RustPreview Data 中 `ncm_state.txt` 的 `time=` 与当前时间相差小于 5 秒时才切到 RustPreview Data；1.2.6–1.4.0 仍读 `HD2Phone`。`NET.dir` 在游戏进程生命周期内只解析一次，所有 `ncm_*` 文件（封面、歌词、诊断、mania、SMTC ini 等）都经它解析。
- 当前插件 `Util.Root` 在 `src/Util.cs:19` 固定为 `HD2Phone`；`DataHub.Known` 在 `src/DataHub.cs:47` 只到 1.4.0；`FindMedia`/`Deliver`/`Acknowledge` 在 `src/DataHub.cs:417`、`src/DataHub.cs:690`、`src/DataHub.cs:707` 写死旧逻辑；导入器在 `src/DataHub.Import.cs:325` 只认 Python runtime。

## 方案比较

1. **协议适配（选中）**：按 session 分流，新增 Rust2 握手/回执/导入路径；RustPreview 只放握手，1.5.0 状态写 HD2Music，旧版路径完全不动。改动集中在 DataHub、导入器、状态写入和 Verify，回归面小。
2. **整体迁移根目录**：把所有 `ncm_*` 读写切到 RustPreview 并为旧版反向兼容。代码更统一，但触及设置、缓存、锁文件、诊断路径，风险最大。
3. **完整对齐上游**：在方案 1 之外再做 SMTC 联网匹配、40 项模组选项 UI、字形协议。工作量大，且引入第三方隐私发送与“只读跟随/无游戏可播放”边界冲突。
4. **只支持 1.5.0**：放弃 HD2Phone。已被用户否决：旧 mod 的握手和 F7 都依赖该目录，不保留就不是“兼容旧版本”。

## 第一阶段设计

### 握手与交付

- 扩展 `Payload`：增加协议标签（`Legacy` / `Rust2`）和握手根目录。`Known` 增加 1.5.0 行，session、size、digest 来自 exe manifest。
- `DataHub` 用两个握手根：Legacy 读 `HD2Phone`，Rust2 读 `HD2Music-RustPreview\Data`。`Tick()` 先读取两个根中最新鲜的 request，再按 session 分流；只有一个活动 session，第二个 session 视为非法并忽略，避免把 1.4.0 的 unlock 交给 1.5.0 壳。
- 1.5.0 的 Known 行只固定 session/size/digest，不含 unlock；未从用户 ZIP 导入 unlock 前，`ResolveVersion("f1cf…")` 返回空值，状态栏继续显示导入入口，而不是显示“已知 1.5.0”却无法交付。
  - Legacy：保持 `FindMedia` → 覆盖 `[8:40]` unlock → `Deliver` → 原样回显 `ready.dat`。
  - Rust2：读取完整 request；生成 12 字节随机 nonce；用固定的 1.5.0 channel key 对 unlock 做 ChaCha20-Poly1305 加密，AAD 为 request 原文；写 `HD2R2 + nonce + ciphertext + tag` 到 `ready.dat`；`data.dat` 写原始 stream，并将 `[8:40]` 清零。
- channel key 属于协议常量，随代码固定并加 Verify 向量；unlock 仍来自用户导入的 ZIP。两者不能混用。
- request 变化时重算回执；request 撤销只清 session，不误清仍对当前 pid 有效的 ModVersion。
- `Candidates()` 按协议根目录和库目录查找 stream；Rust2 下校验原始 stream 的 size/digest，不再要求旧版 `UnlockedDigest`。

### 1.5.0 导入

- `DataHub.Import.cs` 先判别 ZIP 形态：存在 `runtime/python.exe` + `_hd2runtime*.pyd` 走旧 ProbeScript；存在含 `deployment-manifest.json` 的 exe 走新探针。
- 新探针从 exe 读取 manifest JSON 的 session/size/digest/unlock_digest，再在 exe 字节中定位 32 字节 unlock 并校验 SHA-256；禁止依赖硬编码偏移量。
- 因为 1.5.0 ZIP 没有版本文件，版本号从 ZIP 文件名的 `1.5.0` 提取；解析失败才用 `unknown`。
- 存储加 `V=2` 字段：`Rust2` 行保存原始 stream digest 和 unlock，不再保存旧版 delivered digest；`V=1` 行照常读取。
- exe 约 12 MB：扫描必须有大小上限、取消检查和明确失败文案；现有中英结果键优先复用。

### 状态路由与锁

- `Util.Root` 继续保持 `HD2Phone` 作为旧版与插件自身设置的根目录。新增按活动会话推导的状态根：Legacy → `HD2Phone`；Rust2 → `HD2Music`。`Engine` 写 `ncm_state.txt`、`ncm_browser.txt`、`ncm_cmd_*` 时写活动状态根；插件自身的设置、缓存、诊断仍读写 `HD2Phone`。
- 不向 RustPreview 写 `ncm_state.txt`，因此 1.5.0 mod 的 `NET.dir` 会停在默认的 `HD2Music`。这是刻意选择：避免在 1.5.0 首帧因 RustPreview 尚无新鲜 state 而把 `NET.dir` 钉错，也避免两处 `ncm_*` 分叉。
- 交付 Rust2 回执前，先同步向 `HD2Music` 写一份带当前 `time=` 的 `ncm_state.txt`，保证 mod 解析 `NET.dir` 后第一帧就能读到状态。
- 先确认 1.5.0 Rust 助手的锁文件位置和语义，再扩展 `Engine.TryLock`：助手在跑时插件只读，插件在跑时助手不写同一根目录。助手持锁时 mirror 从有新鲜 state 的根读取，不读旧的 `HD2Phone` 缓存。
- 状态栏版本仍来自 session；1.5.0 显示 `Mod 1.5.0`，未知或未导入 unlock 的 session 保留导入入口。

### 第二阶段可选功能

第一阶段通过真机验收后才排期，且逐项评估：

1. 数据目录提示：在诊断/设置页显示当前 mod 读取的数据根，并说明旧目录数据已由助手迁移。
2. SMTC 隐私说明：说明 1.5.0 默认会把歌名、歌手、专辑、时长发给 QQ 音乐和 LRCLIB，并给出助手 SMTC 页关闭位置；插件不代发请求，也不写助手开关。
3. 新模组选项（如 `rhythm_time_scale`、`world_fx_*`）：先验证 `ncm_mod_settings.txt` 格式和 mod 自身写入时机；只有不会互相覆盖且有明确用户界面时才加入，默认关闭。否则只保留游戏 F7 入口提示。

## 验证

- `tests/Verify.cs` 新增 Rust2 回执向量比对、`[8:40]` 全零断言、manifest/unlock digest 断言、旧版 delivered digest 不回归、V=2 store 读写、可选功能不触发网络。
- `cmd /c build.bat` Full + Lite + Verify 全绿；若新增 UI 文案，按 AGENTS.md 更新或说明为何不需要重拍 `docs/window.png`。
- 真机：分别导入 1.4.0 与 1.5.0 ZIP；旧 mod 握手和 F7 正常，新 mod 握手和 F7 正常；助手持锁时插件只读；版本栏正确；退出游戏后继续播放不变。
- 发版说明先中英预览获确认，再推 tag；DLL 只由 Actions 构建。

## 已由设计确定的细节

- 首次握手时先写 `HD2Music\ncm_state.txt` 再交付 Rust2 回执，避免 `NET.dir` 钉错。
- 1.5.0 Known 行在 unlock 导入前不显示版本号；request 读取两个握手根，只接受一个活动 session。
- 助手持锁时从有新鲜 state 的根 mirror，不读旧缓存。
