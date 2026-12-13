# HD2 Music 1.5.0 协议适配实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 让插件在 1.5.0 mod 下完成握手、交付和 F7 状态输出，同时保持 1.2.6–1.4.0 的路径零回归。

**Architecture:** 双协议适配。RustPreview Data 只承载 1.5.0 握手文件；1.5.0 的 mod 状态写 `%LOCALAPPDATA%\HD2Music`（mod 默认目录），旧版继续写 `%LOCALAPPDATA%\HD2Phone`。`DataHub` 按 session 分流；`Engine` 用活动状态根解析 mod 可见文件。

**Tech Stack:** C# / .NET Framework 4.8 / WPF；无新包；ChaCha20-Poly1305 在插件内实现。

**Spec:** `docs/superpowers/specs/2026-12-13-hd2music-150-compat-design.md`

## Global Constraints

- 版本只从握手 session 解析；未知或未导入 unlock 的 session 不显示版本号。
- 信任锚是用户选择的 ZIP；校验 `sha256(unlock) == unlock_digest`，不依赖 manifest 自带签名。
- 所有可见文本双语，`zh-CN.json` 与 `en.json` 同键；样式只用现有 token。
- `cmd /c build.bat` Full + Lite + Verify 全绿；真机验收前不得声称完成。
- 旧版 `ncm_state.txt`、`ncm_browser.txt`、命令、握手和解锁头写入保持不变。

## Review Focus

1. 未导入 1.5.0 ZIP 时收到 `f1cf0ce90f76fb1f01814a70` 请求：状态栏必须保留导入入口，且不能写 `ready.dat`。Task 2 测试。
2. `HD2Phone` 有旧请求、`HD2Music-RustPreview\Data` 有新请求时，必须按新鲜度与 session 选对根；不得把旧版 unlock 交给 1.5.0。Task 2 测试。
3. 回执 AAD 必须逐字节等于当前请求；请求变化后旧回执必须失效。Task 1 / Task 2 测试。
4. 1.5.0 mod 的 `NET.dir` 在游戏进程内只解析一次；首帧前 `HD2Music\ncm_state.txt` 必须已有新鲜 `time=`。Task 4 测试。
5. 加入 Rust2 后 1.4.0 的 `data.dat` 仍必须是“原始 stream + `[8:40]` 写入 unlock”，`ready.dat` 仍原样回显。Task 2 / Task 5 测试。

---

### Task 1: Rust2 回执原语

**Files:**
- Create: `src/Rust2Receipt.cs`
- Modify: `src/HD2QD.HD2Music.csproj:35` 附近（Compile Include）
- Test: `tests/Verify.cs`（新增 `CheckRust2Receipt`，在 `Main` 调用）

**Interfaces:**
- Consumes: 无。
- Produces: `internal static class Rust2Receipt`；`public const string ChannelKeyHex = "acd6a048fe56b55d777751a60f0d43cb3272d0415398b5b4fd6828da5e13a1f3"`；`public static byte[] Seal(byte[] unlock, byte[] request, byte[] nonce)`，返回 65 字节 `HD2R2 + nonce + ciphertext(32) + tag(16)`；`public static byte[] RandomNonce()`。

- [ ] **Step 1: 写失败测试**

在 `CheckRust2Receipt` 中断言：

```csharp
byte[] unlock = Hex("d1c346ba1586f15c8e584a7dbaec498b5e4627abd164206d3028c58011b28962");
byte[] request = Encoding.ASCII.GetBytes("f1cf0ce90f76fb1f01814a70:1765600000:0x55aa\n");
byte[] nonce = Hex("0102030405060708090a0b0c");
byte[] receipt = (byte[])asm.GetType("Hd2Qd.HD2Music.Rust2Receipt")
    .GetMethod("Seal", BindingFlags.Public | BindingFlags.Static)
    .Invoke(null, new object[] { unlock, request, nonce });
AssertHex(receipt,
  "48443252320102030405060708090a0b0c4e41ec694be2306625ee6d5bc28861589266d110f51cb306c739ed56ac6f671a080e95dde206acf09bb990005d5a82c1");
```

并断言 `receipt.Length == 65`、`receipt[0..4] == "HD2R2"`、`RandomNonce()` 返回 12 字节且两次不同。

- [ ] **Step 2: 运行失败**

Run: `cmd /c build.bat`
Expected: FAIL，`CheckRust2Receipt` 报类型缺失。

- [ ] **Step 3: 实现 `Rust2Receipt`**

方案：IETF ChaCha20（12B nonce、counter=1 生成 Poly1305 one-time key，counter=2 起加密）+ Poly1305，AAD 为 `request`，plaintext 为 `unlock`。实现为无依赖的小类；只在 `Seal` 中拼装前缀。`RandomNonce()` 用 `RNGCryptoServiceProvider`。

- [ ] **Step 4: 运行通过**

Run: `cmd /c build.bat`
Expected: PASS，固定向量与长度断言全过。

- [ ] **Step 5: 提交**

```bash
git add src/Rust2Receipt.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: pin 1.5.0 Rust2 receipt primitive"
```

---

### Task 2: DataHub 双根握手与 Rust2 交付

**Files:**
- Modify: `src/DataHub.cs`（`Payload`、`Known`、`Tick`、`ReadRequest`、`FindMedia`、`Deliver`、`Acknowledge`）
- Test: `tests/Verify.cs`（新增 `CheckRust2Handshake`）

**Interfaces:**
- Consumes: `Rust2Receipt.Seal(byte[], byte[], byte[])`、`Rust2Receipt.RandomNonce()`。
- Produces: `DataHub(string root, string rustRoot, string rustModRoot, Func<int> pid, Action<string> onResult)`；`public void Peek()`；`public string ModRoot { get; }`；`public bool Rust2Pending { get; }`；`Payload.Rust2` 布尔字段；Known 新增 1.5.0 行（session `f1cf0ce90f76fb1f01814a70`，Size `348069`，Digest `b9d43a35fd8917ff78aab6d00a4ca0374ea9c7984e57e9962efabc1c7472e536`，Unlock=null，UnlockedDigest=null）。

- [ ] **Step 1: 写失败测试**

用三个临时目录 `legacy`、`rustRoot`、`rustModRoot` 构造 DataHub。测试四段：

1. Known 行常量：`Rust2 == true`，size/digest 与上面一致，且 `Unlock == null`。
2. 未导入 unlock：只在 `rustRoot` 写 `hd2_music_start.dat`，调用 `Tick()`，断言 `ModVersion == ""`、`File.Exists(rustRoot/hd2_music_ready.dat) == false`。
3. 导入后交付：反射给 1.5.0 Known 行设置 `Unlock` 为 `d1c346ba…`，写缓存 stream（按 Digest 造字节，保证 `[8:40]` 非全零），再调用 `Tick()`。断言：
   - `ModVersion == "1.5.0"`、`Handshaked == true`；
   - `data.dat` 长度 348069，`[8..39]` 全零，其余字节等于缓存；
   - `ready.dat` 长度 65、前缀 `HD2R2`、`[5..16]` 是 12 字节 nonce、`[17..48]` 解密回 unlock，且换一个字节 request 后 `Tick()` 会重算回执（回执不再等于旧值）。
4. 双根选择：`legacy` 写旧 session `15116804c3fe493b73ce96db` 的旧请求，`rustRoot` 写新的 1.5.0 请求且文件时间更新；`Peek()` 后断言 `ModRoot == rustModRoot`。再让旧请求更新、新请求超过 120 秒，断言 `ModRoot == legacy`。

- [ ] **Step 2: 运行失败**

Run: `cmd /c build.bat`
Expected: FAIL，构造函数或 `Peek` 不存在。

- [ ] **Step 3: 实现双根分流**

要点：
- `ReadRequest()` 拆成 `ReadRequest(string root)`；两个根都读时取 `LastWriteTimeUtc` 更新者，仍执行现有 120 秒与格式检查。
- `Peek()` 只解析 session/protocol/version，不写文件；Rust2 版本在 unlock 可用前返回空字符串。
- `Tick()` 调用 `Peek()`；Legacy 保持原 `FindMedia` → 覆盖 unlock → `Deliver` → 原样 `Acknowledge`。Rust2 走 `DeliverRust2()`：原始 stream 清零 `[8:40]` 写 `data.dat`，`Rust2Receipt.Seal(unlock, request, nonce)` 写 `ready.dat`，不调用原 `Acknowledge`。
- `ModRoot` 在 Rust2 会话下返回 `_rustModRoot`，否则返回 `_root`。
- 新增 `Rust2Pending` 供 Engine 在回执前强制发布状态。

- [ ] **Step 4: 运行通过**

Run: `cmd /c build.bat`
Expected: PASS，`CheckRust2Handshake` 与 `Check140HandshakePayload` 同时通过。

- [ ] **Step 5: 提交**

```bash
git add src/DataHub.cs tests/Verify.cs
git commit -m "feat: route 1.5.0 handshake by session and deliver signed receipt"
```

---

### Task 3: 1.5.0 发布 ZIP 导入

**Files:**
- Modify: `src/DataHub.Import.cs`（`StoredRow`、`Valid`、`FromStored`、`SaveImported`、`DoImport`）
- Test: `tests/Verify.cs`（新增 `CheckRustImport`）

**Interfaces:**
- Consumes: `DataHub.Payload.Rust2`、`Rust2Receipt` 不需要参与导入。
- Produces: `internal sealed class RustManifest { public string Session; public long Size; public string Digest; public string UnlockDigest; public byte[] Unlock; }`；`internal static RustManifest ParseRustManifest(byte[] exe)`；`internal static Payload CreateRustRow(RustManifest manifest, string version)`；`Store.V` 允许 `2`，`StoredRow.Rust2` 布尔字段。

- [ ] **Step 1: 写失败测试**

在 `CheckRustImport` 中构造假 exe 字节：ASCII 前缀 + `unlock-file` + 32B unlock `d1c346ba…` + 后缀 + manifest JSON（session `f1cf0ce90f76fb1f01814a70`、`stream_size:348069`、`stream_digest:b9d43a35…`、`unlock_digest:3e1a7e242143969e6b82a381ac4d64872974a08ba0754479ab8ec45a7945a95c`）。调用 `ParseRustManifest` 断言四个字段；`CreateRustRow(m, "1.5.0")` 断言 `Rust2 == true`、`Unlock.Length == 32`、`UnlockedDigest == null`。再构造 `Store` 文本 `{"V":2,...}` 读回断言不丢行；旧 V=1 行仍可读。

- [ ] **Step 2: 运行失败**

Run: `cmd /c build.bat`
Expected: FAIL，`ParseRustManifest` 缺失。

- [ ] **Step 3: 实现导入分支**

要点：
- `DoImport` 先看 ZIP 是否有 `runtime/python.exe` + `_hd2runtime*.pyd`；有则走原 ProbeScript。否则找以 `.exe` 结尾且字节含 `"unlock_digest"` 的条目，读成 byte[] 调 `ParseRustManifest`。
- `ParseRustManifest` 用正则从 JSON 提取 session/size/digest/unlock_digest；unlock 通过定位 ASCII `unlock-file` 后 ±8192 字节内扫描 32B 块并比对 SHA-256，失败抛 `InvalidDataException`。
- 版本从 ZIP 文件名首个 `\d+\.\d+\.\d+` 提取，提取失败才 `unknown`。
- Rust2 行保存原始 stream digest，不计算 delivered digest；`Valid(row, requireDelivered)` 在 Rust2 下跳过 `UnlockedDigest` 检查，但仍校验 `sha256(Unlock) == UnlockDigest`。
- `FindRawStream(zipPath,row)` 继续复用；缓存仍写 `hd2_music_stream.bin`。

- [ ] **Step 4: 运行通过**

Run: `cmd /c build.bat`
Expected: PASS，`CheckRustImport` 与旧导入大小上限测试同时通过。

- [ ] **Step 5: 提交**

```bash
git add src/DataHub.Import.cs tests/Verify.cs
git commit -m "feat: import 1.5.0 Rust helper release ZIP"
```

---

### Task 4: Engine 状态根路由

**Files:**
- Modify: `src/Engine.cs`（`Peek` 调用、`Publish`/`PublishBrowser` 路径、mod 可见文件读写、`ExportDiagnostics`）
- Test: `tests/Verify.cs`（新增 `CheckModRootRouting`）

**Interfaces:**
- Consumes: `DataHub.Peek()`、`DataHub.ModRoot`、`DataHub.Rust2Pending`。
- Produces: `internal string ModPath(string name)`；`internal string ModCmdPath(string name)`。所有 mod 可见文件经这两个方法解析，插件自身设置/缓存仍用 `Root`。

- [ ] **Step 1: 写失败测试**

源码级断言（`SourceOf("src","Engine.cs")`）：
- `ncm_state.txt`、`ncm_browser.txt`、`ncm_spectrum.txt`、`ncm_cmd_hd2qd_` 的写入行必须包含 `ModPath(` 或 `ModCmdPath(`；
- `ncm_quality_pick.txt`、`ncm_plugin_owner.txt`、`ncm_session.json` 仍从 `Root` / `Util.Root` 解析；
- 状态循环里 `_dataHub.Peek()` 出现在 `Publish()` 之前，`if (_dataHub.Rust2Pending) Publish()` 出现在 `_dataHub.Tick()` 之前。

- [ ] **Step 2: 运行失败**

Run: `cmd /c build.bat`
Expected: FAIL，`ModPath` 或 `Peek` 调用缺失。

- [ ] **Step 3: 实现路由**

要点：
- `string EffectiveModRoot => _dataHub != null ? _dataHub.ModRoot : Root;`；`ModPath(name) => Path.Combine(EffectiveModRoot, name)`；`ModCmdPath(name) => Path.Combine(EffectiveModRoot, name)`。
- 替换这些 mod 可见路径：`ncm_state.txt`、`ncm_browser.txt`、`ncm_spectrum.txt`、`ncm_cmd_*.txt`、`ncm_cover_texture.dat`、`ncm_cover_preview.dat`、`ncm_mini_cover.dat`、`ncm_room_cover.dat`、`ncm_recommend_*.dat`、`ncm_player_appearance.txt`、`ncm_spatial_pose.txt`、`ncm_spatial.txt`、`ncm_game_alive.txt`、`ncm_local_*.json`、`ncm_lyric_offsets.txt`。
- 保留在 `Root` 的插件侧文件：`ncm_*_pick.txt`、`ncm_queue.json`、`ncm_session.json`、`ncm_plugin_owner.txt`、`ncm_plugin.log`、`ncm_diagnostics.txt`、`ncm_helper_diagnostics.txt`。
- 状态循环改为：`_dataHub?.Peek()` → `Publish()` / `PublishBrowser()` → 若 `Rust2Pending` 再 `Publish()` → `_dataHub.Tick()`。
- `ExportDiagnostics` 的 `state_file=` 用 `ModPath("ncm_state.txt")`，并加 `mod_state_root=<当前活动根>`。

- [ ] **Step 4: 运行通过**

Run: `cmd /c build.bat`
Expected: PASS，`CheckModRootRouting` 与既有布局/双语测试同时通过。

- [ ] **Step 5: 提交**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "feat: route mod-facing files to the active 1.5.0 state root"
```

---

### Task 5: 锁与镜像根目录

**Files:**
- Modify: `src/Engine.cs`（`TryLock`、`MirrorHelper`、`HelperState`、`LockedOutNotice`）
- Test: `tests/Verify.cs`（新增 `CheckRustLockRoots`）

**Interfaces:**
- Consumes: `DataHub.ParseRustManifest` 不需要；`DataHub.ModRoot`。
- Produces: `private bool TryLockOne(string root)`；`private static string StateRootWithFreshFile()`。

- [ ] **Step 1: 写失败测试**

源码级断言：
- `TryLock` 同时尝试 `Path.Combine(Root, "ncm_helper.lock")` 和 `Path.Combine(rustRoot, "ncm_helper.lock")`；
- `MirrorHelper` / `HelperState` 不再只读 `Path.Combine(Root, "ncm_state.txt")`，而是先找有新鲜 `time=` 的状态文件；
- `LockedOutNotice` 能识别 Rust 助手进程名包含 `hd2` 或 `网易云` 的情况。

- [ ] **Step 2: 运行失败**

Run: `cmd /c build.bat`
Expected: FAIL，方法缺失。

- [ ] **Step 3: 实现**

要点：把 `TryLock` 拆成 `TryLockOne(root)`，依次尝试旧根和 RustPreview 根；任一锁被占则 `_lockedOut = true` 并保留原提示逻辑。`MirrorHelper` 从 `StateRootWithFreshFile()` 选择状态根（先 `ModRoot`，再 `Root`）。`LockedOutNotice` 对 `hd2`/`网易云` 进程名复用“网易云在线助手已在运行”文案键。

- [ ] **Step 4: 运行通过**

Run: `cmd /c build.bat`
Expected: PASS。

- [ ] **Step 5: 提交**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: respect helper lock in both mod data roots"
```

---

### Task 6: 可选上游说明与收尾验收

**Files:**
- Modify: `src/Engine.cs`（`ExportDiagnostics`）
- Modify: `tests/Verify.cs`（`CheckRustFinalGate`）
- Verify: `docs/window.png`（若未新增 UI 则不重拍，写明原因）

**Interfaces:**
- Consumes: `DataHub.ModRoot`、`I18n.Text(string)`。
- Produces: 无新公开接口。

- [ ] **Step 1: 写失败测试**

在 `CheckRustFinalGate` 中断言：
- `ExportDiagnostics` 输出含 `mod_state_root=` 且值为活动根；
- 输出含 `smtc_online_lyrics=upstream-only`（表示插件不联网匹配）；
- 源码中不存在 `qq.com`、`lrclib.net` 与新增联网歌词调用；
- `Check140HandshakePayload`、`Check139HandshakePayload`、`CheckRust2Handshake` 三者的断言常量都在。

- [ ] **Step 2: 运行失败**

Run: `cmd /c build.bat`
Expected: FAIL，诊断行缺失。

- [ ] **Step 3: 实现说明行**

在 `ExportDiagnostics` 中追加两行：`mod_state_root=<活动根>`、`smtc_online_lyrics=upstream-only`。不新增 UI、不发网络请求、不写助手的 SMTC 开关；因此不需要重拍 `docs/window.png`。

- [ ] **Step 4: 全量构建与真机验收清单**

Run: `cmd /c build.bat`
Expected: Full + Lite + Verify 全绿。

真机清单（人工执行，未做不得声称完成）：
1. 备份旧 DLL，安装新 DLL 并比对哈希。
2. 1.4.0 mod：握手、F7、解锁头导入、状态栏 `Mod 1.4.0` 正常。
3. 1.5.0 mod：导入 1.5.0 ZIP 后握手、F7、状态栏 `Mod 1.5.0` 正常；未导入前状态栏保留导入入口。
4. 官方 1.5.0 助手持锁时插件只读；退出游戏后继续播放不变。

- [ ] **Step 5: 提交**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "docs: record 1.5.0 state root and plugin SMTC boundary"
```
