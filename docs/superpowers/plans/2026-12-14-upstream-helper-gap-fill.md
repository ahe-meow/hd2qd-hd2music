# Upstream 1.5.0 Helper Gap Fill Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the verified, user-visible gaps with the 1.5.0 Rust helper without adopting its third-party network lyric matching or game-side F7 rendering.

**Architecture:** Keep `Util.Root` (`%LOCALAPPDATA%\HD2Phone`) as plugin settings/cache, `Engine.EffectiveModRoot` as the mod-visible root, and add a small "write/read both roots" boundary for diagnostics plus one extra local-music candidate. SMTC and data-dir explanations live in diagnostics with bilingual keys; no UI tree changes.

**Tech Stack:** C# / .NET Framework 4.8 / WPF; `tests/Verify.cs` reflection seam; `cmd /c build.bat`.

**Spec:** `docs/upstream-1.5.0-feature-gap.md` (research note, committed on this branch).

## Global Constraints

- AGENTS.md: 所有可见文本都必须能随语言切换；`src/Lang/zh-CN.json` 与 `src/Lang/en.json` 必须同时有同一个键。
- AGENTS.md: 命令解析器只有一份；助手占锁时走 `MirrorHelper` + `MirrorRoom`，插件端只读。
- AGENTS.md: 不把“游戏运行/握手”设为插件播放前提；不实现游戏内 F7 视觉、不伪造 mania 武装。
- AGENTS.md: `cmd /c build.bat` 必须 Full + Lite + Verify 全绿；界面改动需更新/说明 `docs/window.png`。
- Research spec: 不实现 QQ 音乐 / LRCLIB 联网歌词匹配；插件不代发歌名、歌手、专辑或时长。
- Research spec: 40 项 F7 模组选项、`rhythm_time_scale`、`world_fx_*`、字形协议属于游戏侧或有意的写竞争规避，不接管 `ncm_mod_settings.txt`。
- Version must be changed in both `src/HD2QD.HD2Music.csproj` and `src/PlayerView.cs` status string before the final integration commit.

## Review Focus

1. 1.5.0 会话下 F7 诊断读 `HD2Music\ncm_diagnostics.txt`，插件必须在该根也能看到同一份诊断；Task 1 runtime test.
2. 用户按官方说明把歌曲放到 `HD2Music-RustPreview\Data\Music` 时，插件必须能自动纳入本地目录；Task 2 runtime test.
3. 任何新增可见说明必须在中英文词典里都有键，且切换语言后诊断文案跟着变；Task 3/4 bilingual assertion.
4. 旧 1.4.0 用户读 `HD2Phone` 时，诊断镜像与新增候选不得改变既有行为；Task 1/2 same-root assertion.
5. 不能借“对齐上游”引入联网歌词发送、`ncm_mod_settings.txt` 写入或游戏侧 F7 功能；Task 5 source guard.

---

### Task 1: Mirror diagnostics into the mod-visible root

**Files:**
- Modify: `src/Engine.cs` (`Diagnostic`, `ExportDiagnostics`)
- Test: `tests/Verify.cs` (new `CheckDiagnosticsMirror`)

**Interfaces:**
- Consumes: `DataHub.Peek()`, `DataHub.ModRoot`, `Engine.EffectiveModRoot`, `Engine.ModPath(string)`.
- Produces: `private void WriteRootFile(string name, string content)`; no new public API.

- [ ] **Step 1: Write the failing test**

Add `CheckDiagnosticsMirror(Assembly asm)` and call it from `Main`. Create temp `legacy`, `rustRoot`, `modRoot`. Write `legacy\hd2qd_mod_protocol.txt` with `protocol=rust2`, `pid=0`, `session=f1cf0ce90f76fb1f01814a70`. Construct `DataHub(legacy, rustRoot, modRoot, () => 0, null)`, call `Peek()`, set Engine's `_dataHub` and `Root` fields by reflection. Call internal `Diagnostic("mirror-probe", "line")` and `ExportDiagnostics()`. Assert:
- `File.Exists(modRoot\ncm_helper_diagnostics.txt)` and contains `mirror-probe line`;
- `File.Exists(modRoot\ncm_diagnostics.txt)` and contains `mod_state_root=<modRoot>`;
- both files also still exist under `legacy`;
- with a legacy-only `DataHub(legacy, rustRoot, modRoot, () => 0, null)` and no marker, `EffectiveModRoot == legacy` and no files appear in `modRoot`.

Run exactly: `cmd /c build.bat`. Expected FAIL: missing mod-root diagnostics.

- [ ] **Step 2: Implement**

Add `WriteRootFile(string name, string content)`: write `Path.Combine(Root, name)` always; if `EffectiveModRoot` is not case-insensitively equal to `Root`, also write `ModPath(name)`. Use it in `Diagnostic` and `ExportDiagnostics` instead of direct `Root` writes. Keep the returned `ExportDiagnostics()` path equal to the legacy `Root` path for backward compatibility.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected: PASS, including `CheckDiagnosticsMirror` and all existing checks.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: mirror plugin diagnostics into the 1.5.0 mod state root"
```

---

### Task 2: Include the upstream local-music default as a candidate

**Files:**
- Modify: `src/Engine.cs` (`LocalDefaultFolder`, `LoadLocalFolders`, new override)
- Test: `tests/Verify.cs` (new `CheckUpstreamMusicCandidate`)

**Interfaces:**
- Consumes: `Engine.LoadLocalFolders()` internal seam.
- Produces: `internal static string UpstreamMusicRootOverride;` for tests; `private IEnumerable<string> LocalDefaultFolders()` used by `LoadLocalFolders`.

- [ ] **Step 1: Write the failing test**

Add `CheckUpstreamMusicCandidate(Assembly asm)` and call it from `Main`. Set `UpstreamMusicRootOverride` by reflection to a temp directory containing `Music`. Create an Engine with a different temp `Root` and no local-folder settings. Invoke `LoadLocalFolders()` via reflection. Assert `_localFolders` contains `Path.Combine(upstreamTemp, "Music")`. Then remove that directory, reset `_imported`-like static state not needed, create a fresh Engine and assert an absent upstream directory is not added. Restore override to null in `finally`.

Run: `cmd /c build.bat`. Expected FAIL: upstream candidate absent.

- [ ] **Step 2: Implement**

Define `UpstreamMusicRootOverride`. `LocalDefaultFolders()` yields `LocalDefaultFolder` plus `Path.Combine(UpstreamMusicRootOverride ?? Path.Combine(LocalAppData, "HD2Music-RustPreview", "Data"), "Music")`, de-duplicated case-insensitively. In `LoadLocalFolders()`, when `_localFolders.Count == 0`, add every existing candidate silently. Do not change `LocalDefaultFolder` itself: history/UI keep the plugin root as before.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected: PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "feat: include the 1.5.0 helper Music folder as a local-music candidate"
```

---

### Task 3: Add the SMTC privacy boundary to diagnostics

**Files:**
- Modify: `src/Engine.cs` (`ExportDiagnostics`)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (new `CheckSmtcPrivacyNote`)

**Interfaces:**
- Consumes: `I18n.Text(string)`, `WordsHas(string)` helper in Verify.
- Produces: diagnostic line key `smtc_online_note=` with a localized sentence.

- [ ] **Step 1: Write the failing test**

Add `CheckSmtcPrivacyNote(Assembly asm)` and call it from `Main`. Assert `WordsHas("SMTC 联网歌词匹配由官方助手 SMTC 页负责；插件只读跟随，不发送歌名、歌手、专辑或时长。")` in both languages by checking both JSON resources. Set `I18n._mode` to `zh-CN`, invoke `ExportDiagnostics()` on a temp-root Engine, assert the returned text contains that exact sentence. Switch `_mode` to `en`, assert English sentence, restore mode in `finally`.

Run: `cmd /c build.bat`. Expected FAIL: missing dictionary key/diagnostic line.

- [ ] **Step 2: Implement**

Add the exact Chinese sentence as key in `zh-CN.json` with itself as value; add an English value in `en.json`: `Online lyric matching belongs to the official helper's SMTC page; this plugin only follows read-only and never sends title, artist, album or duration.` Add `list.Add("smtc_online_note=" + I18n.Text("<Chinese key>"));` in `ExportDiagnostics`. Do not add network calls or modify `smtc-lyrics.ini`.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected: PASS, including bilingual checks.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "docs: explain the plugin SMTC privacy boundary in diagnostics"
```

---

### Task 4: Add the data-directory migration note to diagnostics

**Files:**
- Modify: `src/Engine.cs` (`ExportDiagnostics`)
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs` (new `CheckDataDirMigrationNote`)

**Interfaces:**
- Consumes: `I18n.Text(string)`, `Engine.EffectiveModRoot`.
- Produces: diagnostic line key `data_dir_note=` with a localized sentence.

- [ ] **Step 1: Write the failing test**

Add `CheckDataDirMigrationNote(Assembly asm)` and call it from `Main`. Assert both language resources contain key `助手首次启动会把 HD2Music/HD2Phone 的数据补迁到新目录并保留原文件；插件设置仍在 HD2Phone，游戏状态在 MODSTATE。` with the exact placeholder `MODSTATE` replaced at runtime by `Path.GetFileName(EffectiveModRoot)`. Invoke `ExportDiagnostics()` with a temp-root Engine; assert output contains the formatted Chinese sentence and the actual mod-root folder name. Switch to English and assert the English sentence. Restore mode.

Run: `cmd /c build.bat`. Expected FAIL.

- [ ] **Step 2: Implement**

Add bilingual key/value; English: `On first launch the helper migrates HD2Music/HD2Phone data into the new directory and keeps the originals; plugin settings remain in HD2Phone and game state lives in MODSTATE.` Add `list.Add("data_dir_note=" + I18n.Text("<Chinese key>").Replace("MODSTATE", Path.GetFileName(EffectiveModRoot)));`. No filesystem migration is performed by the plugin.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected: PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "docs: explain 1.5.0 data migration in diagnostics"
```

---

### Task 5: Final gate and version bump

**Files:**
- Modify: `src/HD2QD.HD2Music.csproj`, `src/PlayerView.cs`
- Test: `tests/Verify.cs` (new `CheckUpstreamGapFinalGate`)

**Interfaces:**
- Consumes: task outputs above.
- Produces: no new API.

- [ ] **Step 1: Write the failing test**

Add `CheckUpstreamGapFinalGate(Assembly asm)` and call it from `Main`. Assert source of `Engine.cs` contains all four diagnostic keys (`state_file=`, `mod_state_root=`, `smtc_online_lyrics=`, `smtc_online_note=`, `data_dir_note=`), `UpstreamMusicRootOverride`, and `WriteRootFile`. Assert source of `src/Engine.cs`, `src/SmtcFollow.cs`, `src/DataHub.Import.cs` does not contain `qq.com`, `lrclib.net`, `ncm_mod_settings.txt` write calls, or `HD2_TOGETHER_RELAY`. Assert Lang files have the two new keys.

Run: `cmd /c build.bat`. Expected FAIL until version/key lines exist.

- [ ] **Step 2: Bump version**

Set `<Version>2.6.0</Version>` in `src/HD2QD.HD2Music.csproj` and status string `v2.6.0` in `src/PlayerView.cs`. No `docs/window.png` change: no UI tree added, only diagnostics text and file routing.

- [ ] **Step 3: Run full suite**

Run: `cmd /c build.bat`. Expected: PASS with version `2.6.0`.

- [ ] **Step 4: Commit**

```bash
git add src/HD2QD.HD2Music.csproj src/PlayerView.cs tests/Verify.cs
git commit -m "chore: bump to 2.6.0 and lock upstream gap fill scope"
```
