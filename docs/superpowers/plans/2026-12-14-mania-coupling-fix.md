# Mania 1.5.0 Coupling Fix Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the verified lifecycle, UI-refresh and protocol-synchronisation gaps between the plugin and HD2 Music 1.5.0 mania playback.

**Architecture:** Keep `ManiaSession` as the single source for an active chart run, add explicit lifecycle hooks around `StreamPlayer`, publish chart metadata to both `ncm_state.txt` and `ncm_browser.txt`, and bump `ui_rev` whenever asynchronous mania work changes F7-visible rows. Queue playback remains the default before and after a run.

**Tech Stack:** C# / .NET Framework 4.8 / WPF; `tests/Verify.cs` reflection seams; `cmd /c build.bat`.

**Spec:** `docs/mania-1.5.0-coupling-gaps.md`

## Global Constraints

- AGENTS.md: all visible text must be bilingual; `zh-CN.json` and `en.json` share the same key.
- AGENTS.md: no network calls or writes while helper holds the lock; one command parser; one state source.
- AGENTS.md: PC mania only guides the player to F7; never fakes a game-side armed run.
- AGENTS.md: `cmd /c build.bat` must be Full + Lite + Verify green; no new UI tree, so no `docs/window.png` change needed.
- Spec: `ncm_mania_run.txt` is the only run-frame file; do not invent a parallel protocol.
- Spec: `keep` = deadline refresh, `ready` = audio start, `leave` = end current chart audio and restore queue, `done`/`error` are terminal.
- Version must change in both `src/HD2QD.HD2Music.csproj` and `src/PlayerView.cs` in the final task.

## Review Focus

1. Leaving, timing out or erroring during a chart must stop chart audio and restore the original queue metadata/cover; Task 1/2 runtime tests.
2. F7 open with `ui_protocol=2` must reload `ncm_browser.txt` after async mania rows change; Task 3 runtime test.
3. Large charts must not be declared dead by the mod's 8-second no-serial timeout while prepare/page load is still progressing; Task 4 runtime test.
4. A stale `keep`/`ready`/`leave` from the previous 45-second command window must not affect a new run; Task 5 runtime test.
5. Queue transport commands during a chart must not create a second playback owner or corrupt chart state; Task 6 runtime test.

---

### Task 1: Chart lifecycle stops audio and restores queue playback

**Files:**
- Modify: `src/Engine.cs` (`ManiaCommand`, `ManiaTick`, `OverrideManiaStateRows`, `Snapshot`)
- Modify: `src/Mania.cs` (`ManiaSession`, `ManiaCatalog.Leave`)
- Test: `tests/Verify.cs` (`CheckManiaLifecycleRestoresQueue`)

**Interfaces:**
- Consumes: `Player.Stop()`, `Player.Start(...)`, `_queueTracks`, `_index`, `_state`.
- Produces: `private void EndManiaRun(bool restoreQueue)`; `ManiaSession.QueueToken`, `QueueMedia`, `QueuePosition`, `QueueState` for restoration.

- [ ] **Step 1: Write failing test**

Create temp root, set a queue track and fake `Player` state, set `_mania.Session.Phase="playing"` with saved queue token/media/position/state, then invoke `EndManiaRun(true)` by reflection. Assert:
- `Player.Stop()`/restart path was observed through the existing StreamPlayer seam or file state;
- `_mania.Session.Phase == ""`, `ncm_mania_run.txt` no longer exists;
- `Snapshot().Title` equals the queue track title and `ncm_state.txt` no longer contains chart title.

Run `cmd /c build.bat`; expected FAIL because `EndManiaRun` is missing.

- [ ] **Step 2: Implement**

Add saved queue fields to `ManiaSession` and capture them in `SetPlaying`/`Prepare`. `EndManiaRun(bool restoreQueue)` clears mania run, stops current audio, and if restoring restarts saved queue media at saved position with saved token/state. Call it from `leave`, keep-timeout, `error`, and `done` paths instead of bare `_mania.Leave()`. Keep notice `已离开谱面`.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs src/Mania.cs tests/Verify.cs
git commit -m "fix: stop chart audio and restore queue when a mania run ends"
```

---

### Task 2: Restore queue cover after chart art

**Files:**
- Modify: `src/Engine.cs` (`UpdateCovers`, `OverrideManiaStateRows`)
- Modify: `src/Mania.cs` (`ManiaSession.CoverKey/MiniKey` lifecycle)
- Test: `tests/Verify.cs` (`CheckQueueCoverRestoredAfterMania`)

**Interfaces:**
- Consumes: Task 1 `EndManiaRun`, `ManiaSession.CoverKey`, `ManiaSession.MiniKey`.
- Produces: `private void RestoreQueueCovers()`.

- [ ] **Step 1: Write failing test**

Set chart cover keys in `ManiaSession`, write chart cover into temp root, invoke `EndManiaRun(true)` and `UpdateCovers()`. Assert `_coverTextureKey` returns to the queue track's texture key and `ncm_cover_texture.dat` header equals the queue key.

Run `cmd /c build.bat`; expected FAIL.

- [ ] **Step 2: Implement**

`RestoreQueueCovers()` clears chart cover keys, clears the cached `_coverRoot` guard so `UpdateCovers()` rewrites, and rewrites queue cover from `_queueTracks[_index]` into the active root. Never persist chart cover as the queue cover.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs src/Mania.cs tests/Verify.cs
git commit -m "fix: restore queue cover after mania playback"
```

---

### Task 3: Browser snapshot override and async ui_rev bumps

**Files:**
- Modify: `src/Engine.cs` (`BrowserRows`, `NotebookBump`, `ManiaWork`, `UiCommand`)
- Test: `tests/Verify.cs` (`CheckManiaBrowserOverrideAndUiRev`)

**Interfaces:**
- Consumes: `ManiaSession` chart metadata, `UiRev`.
- Produces: `private void OverrideManiaBrowserRows(List<string> rows)`.

- [ ] **Step 1: Write failing test**

Set mania phase `playing` with chart title/artist/cover key, add queue track with different title, invoke `PublishBrowser()`. Assert `ncm_browser.txt` contains `title=chart title`, `cover_key=...`, and does not contain `title=queue title`. Then invoke a fake async completion seam and assert `UiRev` changed.

Run `cmd /c build.bat`; expected FAIL.

- [ ] **Step 2: Implement**

Add chart metadata rows in `OverrideManiaBrowserRows`; call it from `BrowserRows()` before returning. Bump `ui_rev` after mania async workers (scan/art/search/more/download/prepare) finish, not only before dispatch. Keep existing pre-dispatch bump.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: publish mania state into browser snapshot and bump ui_rev"
```

---

### Task 4: Keep run frames alive during prepare and page loading

**Files:**
- Modify: `src/Mania.cs` (`PrepareLoading`, `Prepare`, `PublishRun`, `Touch`)
- Test: `tests/Verify.cs` (`CheckManiaPrepareKeepsSerialFresh`)

**Interfaces:**
- Consumes: `ManiaSession.Position`, `Phase`, `Serial`.
- Produces: `public void PublishProgress(string phase, int position)`.

- [ ] **Step 1: Write failing test**

Start a fake prepare, invoke `PublishProgress("loading", -3001)` and `PublishProgress("ready", -3001)`; assert `ncm_mania_run.txt` has increasing serials and phase remains a value the mod keeps alive. Also assert `Session.Until` is extended when progress is published.

Run `cmd /c build.bat`; expected FAIL.

- [ ] **Step 2: Implement**

Publish a progress frame at each expensive prepare stage (chart read, audio extract, page write start/end) and whenever `Touch()` refreshes keep. Keep `request` stable; serial must advance on every frame. Do not mark `playing` until `ready` command.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Mania.cs tests/Verify.cs
git commit -m "fix: keep mania run frames fresh during chart prepare"
```

---

### Task 5: Validate request id on keep/ready/leave

**Files:**
- Modify: `src/Engine.cs` (`ManiaCommand`)
- Test: `tests/Verify.cs` (`CheckManiaRequestIdGuard`)

**Interfaces:**
- Consumes: `ManiaSession.Request`, `ManiaSession.Until`.
- Produces: `private bool ManiaRequestMatches(string arg)`.

- [ ] **Step 1: Write failing test**

With active run request `123`, invoke `Command("mania ready 999", 0)` and `Command("mania leave 999", 0)`; assert phase unchanged and run file still present. Then with `123` assert commands apply.

Run `cmd /c build.bat`; expected FAIL.

- [ ] **Step 2: Implement**

Parse optional trailing request id for `ready`, `keep`, `leave`, `replay`; reject mismatches without touching session. Legacy no-id commands remain accepted for older mod builds.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: guard mania commands with the active request id"
```

---

### Task 6: Gate queue transport commands during a chart

**Files:**
- Modify: `src/Engine.cs` (`Command`, `ManiaTick`)
- Test: `tests/Verify.cs` (`CheckManiaBlocksQueueTransport`)

**Interfaces:**
- Consumes: Task 1 `EndManiaRun`, `ManiaSession.Phase`.
- Produces: `private bool ManiaOwnsPlayback => ...`.

- [ ] **Step 1: Write failing test**

With active mania phase `playing`, invoke `Command("next", 0)`, `Command("toggle", 0)`, `Command("seek <list> <index> <serial> 30", 0)`; assert no queue advancement, no `_seekSerial` change, and notice says chart owns playback. `leave` still works.

Run `cmd /c build.bat`; expected FAIL.

- [ ] **Step 2: Implement**

In `Command`, when `ManiaOwnsPlayback`, allow only `mania`, `ui_view`, `history_*`, `room`/`together` and `vol_set`; send a clear notice for blocked transport commands. Keep `keep`/`ready`/`leave` on mania path.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: isolate queue transport commands during mania playback"
```

---

### Task 7: Catalog roots, caps, busy state and stale sessions

**Files:**
- Modify: `src/Mania.cs`, `src/Engine.cs`
- Test: `tests/Verify.cs` (`CheckManiaCatalogRobustness`)

**Interfaces:**
- Consumes: `LocalDefaultFolders()` from upstream gap-fill branch (available in `Engine.cs`).
- Produces: no new public API.

- [ ] **Step 1: Write failing test**

Assert:
- `ManiaCatalog.RootPath` candidate includes `HD2Music-RustPreview\Data\mania_beatmaps` when that directory exists;
- `StateRows()` emits up to 160 `mania_local=` rows;
- `Busy` is true from prepare dispatch until completion;
- stale `mania_session_*` folders in the active root don't delete a fresh session folder.

Run `cmd /c build.bat`; expected FAIL.

- [ ] **Step 2: Implement**

Add upstream beatmap root candidate; raise local chart cap from 40 to 160; set `Busy` before `ManiaWork` dispatch and clear in `finally`; restrict stale-folder cleanup by age and active `Session.Folder`.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/Mania.cs src/Engine.cs tests/Verify.cs
git commit -m "fix: harden mania catalog roots, caps and session cleanup"
```

---

### Task 8: Final gate, version and research refresh

**Files:**
- Modify: `src/HD2QD.HD2Music.csproj`, `src/PlayerView.cs`, `tests/Verify.cs`
- Modify: `docs/mania-1.5.0-coupling-gaps.md`
- Test: `tests/Verify.cs` (`CheckManiaCouplingFinalGate`)

**Interfaces:**
- Consumes: outputs of Tasks 1-7.
- Produces: no new API.

- [ ] **Step 1: Write failing test**

Assert source contains `EndManiaRun`, `RestoreQueueCovers`, `OverrideManiaBrowserRows`, `PublishProgress`, `ManiaRequestMatches`, `ManiaOwnsPlayback`, and version `2.7.0` in assembly/csproj/status bar. Assert research doc marks the fixed gaps as closed and keeps intentional divergences unchanged.

Run `cmd /c build.bat`; expected FAIL.

- [ ] **Step 2: Implement**

Bump version to `2.7.0`; update research doc verdicts for fixed items; keep `docs/window.png` unchanged and add a durable screenshot-exemption note if not already present.

- [ ] **Step 3: Run suite**

Run: `cmd /c build.bat`. Expected PASS.

- [ ] **Step 4: Commit**

```bash
git add src/HD2QD.HD2Music.csproj src/PlayerView.cs tests/Verify.cs docs/mania-1.5.0-coupling-gaps.md
git commit -m "chore: bump to 2.7.0 and close mania coupling gaps"
```
