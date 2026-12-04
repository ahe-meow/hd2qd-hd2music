# Workbench Interaction Fixes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make search load more than 25 results, playlist row clicks append-and-play, queue filtering visibly change the list, local scan results persist until an explicit scan, and local files show duration/tags/cover.

**Architecture:** Engine remains the single source of list/filter state and publishes it through `UiState`; PlayerView only sends intent and renders snapshots. A new managed `LocalMetadata` reader parses mp3/m4a tags and cover bytes at scan/index-upgrade time, and the existing cover pipeline decodes those bytes without adding a dependency.

**Tech Stack:** C# / WPF on .NET Framework 4.8, existing `Verify.exe` source/runtime checks, gitignored scratch probes under `.analysis/`.

**Spec:** `docs/superpowers/specs/2026-12-04-workbench-interaction-fixes-design.md`

## Global Constraints

- UI reads `UiState` snapshots; it never keeps a second copy of list state.
- Every visible string must exist in both `src/Lang/zh-CN.json` and `src/Lang/en.json`.
- Yellow is the only accent; use existing `Theme` / `Ui.xaml` tokens only.
- No new NuGet package or external decoder requirement.
- `cmd /c build.bat` must pass Full + Lite + Verify before the work is called done.
- Do not push; local commit only after verification, following the project's existing workflow.
- Cover bytes persisted in the local index are capped.

## Review Focus

- Search page with more than 25 results and a fast scroll: loading must append the next page once, not repeatedly or with stale serial — pinned in Task 1 by a source check and a scratch scroll probe.
- Playlist row click while another song is playing: only the clicked track is appended and played; the existing queue and current list identity survive — pinned in Task 2 by a runtime probe.
- Queue filter with Chinese text and Enter: visible rows and count change without breaking original row indices — pinned in Task 3 by snapshot and UI checks.
- Existing local index with `duration=0`, a removed folder, and a GBK/ID3v2.2 mp3: upgrade, pruning, and Chinese fallback must work without a manual scan — pinned in Tasks 4 and 5.
- Local m4a with `mvhd` duration and `covr` bytes: status bar shows real duration and cover renders — pinned in Task 5 by a parser test and render.

---

## File Structure

- `src/PlayerView.cs` — scroll handlers, filter rendering, append-only row intent.
- `src/Engine.cs` — snapshot fields, queue filter state, playlist append, local index upgrade/scan rules.
- `src/LocalMetadata.cs` — create; managed ID3v2/MP4 metadata reader.
- `src/Track.cs` — carry local cover bytes.
- `src/CoverService.cs` — decode supplied bytes, not only http URLs.
- `src/UiState.cs` — expose queue filter and local cover state where needed.
- `src/Lang/zh-CN.json`, `src/Lang/en.json` — new visible labels.
- `tests/Verify.cs` — durable source/runtime assertions.
- `docs/superpowers/specs/2026-12-04-workbench-interaction-fixes-design.md` — approved spec.

---

### Task 1: Search result paging

**Files:**
- Modify: `src/PlayerView.cs:1730-1799`, `src/PlayerView.cs:3377-3397`
- Test: `tests/Verify.cs`
- Test: `.analysis/search/SearchProbe.csproj` (create scratch project and Program.cs)

**Interfaces:**
- Consumes: `Engine.SearchMore(string serial)`, `UiState.SearchSerial`, `UiState.SearchMore`, `UiState.SearchResults`, `UiState.SearchOffset`.
- Produces: private `_searchPageRequested` guard and `SearchScrollChanged(object, ScrollChangedEventArgs)` in PlayerView.

- [ ] **Step 1: Write the failing source assertion**

In `tests/Verify.cs`, add a `CheckSearchPaging` check that reads `PlayerView.cs` and fails unless it contains `AddHandler(ScrollViewer.ScrollChangedEvent`, `SearchScrollChanged`, and a call to `_engine.SearchMore(`. Run `MSYS_NO_PATHCONV=1 cmd /c build.bat`; expect FAIL.

- [ ] **Step 2: Write the failing scratch probe**

Create `.analysis/search/SearchProbe.csproj` and `Program.cs`. The probe builds `PlayerView`, shows page `"search"`, injects `UiState` with `SearchMore="ready"` and 25 `Track`s, raises `ScrollToBottom` on the internal `ScrollViewer`, and asserts `Engine.Snapshot().SearchResults.Count > 25`. Run it; expect FAIL.

- [ ] **Step 3: Implement search scroll paging**

In `SearchPage()`, attach `ScrollViewer.ScrollChangedEvent` to `_results`. In `SearchScrollChanged`, when near the bottom and `SearchMore` is `ready`/`error`, set `_searchPageRequested` and call `_engine.SearchMore(state.SearchSerial)`. Reset `_searchPageRequested` when the search signature changes.

- [ ] **Step 4: Run focused tests**

Run `MSYS_NO_PATHCONV=1 cmd /c build.bat` and the scratch probe command. Expected: both PASS; Verify shows the new search paging check as `ok`.

- [ ] **Step 5: Commit**

```bash
git add src/PlayerView.cs tests/Verify.cs
git commit -m "feat: load more search results on scroll"
```

---

### Task 2: Playlist row append-and-play

**Files:**
- Modify: `src/Engine.cs:3550-3581`
- Test: `tests/Verify.cs`
- Test: `.analysis/layout/LayoutProbe.csproj` scratch mode `playlist-append`

**Interfaces:**
- Consumes: `Track`, `_queueTracks`, `_queueRevision`, `_currentList`, `_currentListId`, `_trackFirst`, `StartPlay(int)`.
- Produces: changed `Engine.PlayPreviewTrack(Track track)` behavior; `Engine.PlayPreview()` remains replace-all.

- [ ] **Step 1: Write the failing runtime assertion**

Add `CheckPlaylistAppend` to `Verify.cs`: create an `Engine` via `engineOf(asm)`, set `_queueTracks` to two marker tracks through reflection, set `_previewTracks` to a different list, call `PlayPreviewTrack` on a preview track, then assert queue count is 3, first two marker ids unchanged, appended id last, and `_currentListId` unchanged. Run build; expect FAIL.

- [ ] **Step 2: Implement append-only row click**

Change `PlayPreviewTrack(Track track)` so it does not clear `_queueTracks` or rewrite `_currentList`/`_currentListId`/`_trackFirst`; append the clicked track, bump `_queueRevision`, then call `StartPlay` on the appended index. Keep `PlayPreview()` as the replace-all path.

- [ ] **Step 3: Run focused verification**

Run `MSYS_NO_PATHCONV=1 cmd /c build.bat`; expected PASS. Render the library detail page scratch mode and confirm row intent text still matches.

- [ ] **Step 4: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: append playlist row clicks to the current queue"
```

---

### Task 3: Queue filter feedback

**Files:**
- Modify: `src/Engine.cs:1897-1945`, `src/Engine.cs:2940-3010`
- Modify: `src/PlayerView.cs:1652-1728`, `src/PlayerView.cs:3350-3375`
- Modify: `src/UiState.cs:180-192`
- Modify: `src/Lang/zh-CN.json`, `src/Lang/en.json`
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `_queueQuery`, `_queueMatchFirst`, `_queueMatchCount`, `UiCommand("filter …")`.
- Produces: `UiState.QueueQuery`, `UiState.QueueMatchFirst`, `UiState.QueueMatchCount`; visible filtered rows.

- [ ] **Step 1: Write failing assertions**

Add `CheckQueueFilterFeedback` to `Verify.cs`: assert `Snapshot()` writes `QueueQuery`, `QueueMatchFirst`, and `QueueMatchCount`; assert `PlayerView.cs` contains a filter check against `state.QueueQuery` and a bilingual key for the match count; assert both Lang files carry that key. Run build; expect FAIL.

- [ ] **Step 2: Populate the snapshot**

In `Engine.Snapshot()`, copy `_queueQuery`, `_queueMatchFirst`, and `_queueMatchCount` into the new `UiState` fields. Add the three fields to `UiState.cs`.

- [ ] **Step 3: Render visible filtering**

In `RefreshQueue`, when `state.QueueQuery` is non-empty, display only rows whose title/artist/album contains the query, while keeping each row's original queue index for play/edit actions. Show a compact match count in the queue head using a new bilingual key and a clear action when active.

- [ ] **Step 4: Run focused verification**

Run `MSYS_NO_PATHCONV=1 cmd /c build.bat`; expected PASS with the new queue filter check.

- [ ] **Step 5: Commit**

```bash
git add src/Engine.cs src/PlayerView.cs src/UiState.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: show queue filter results and match count"
```

---

### Task 4: Local index schema and scan-only refresh

**Files:**
- Modify: `src/Engine.cs:1202-1220`, `src/Engine.cs:1416-1478`, `src/Engine.cs:1545-1615`
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `LocalIndexFile`, `LoadLocalIndex()`, `SaveLocalIndex()`, `ScanLocal()`, `LocalCommand(string)`.
- Produces: index version 2 with `cover` field; auto-upgrade on load; folder removal prunes saved rows.

- [ ] **Step 1: Write failing assertions**

Add `CheckLocalIndexPersistence` to `Verify.cs`: assert `SaveLocalIndex` writes a `cover` field, `remove_folder` prunes rows by path prefix, and folder add/remove does not call `ScanLocal`. Run build; expect FAIL.

- [ ] **Step 2: Extend schema**

Add `cover` (base64) to the saved index and bump version to 2. `LoadLocalIndex` accepts old rows without a cover; Task 5 adds the metadata upgrade.

- [ ] **Step 3: Make refresh explicit**

Remove automatic `ScanLocal()` calls from folder add/remove paths; save folder list and in-memory index only. Keep the `扫描` command as the only path that calls `ScanLocal()`.

- [ ] **Step 4: Run focused verification**

Run `MSYS_NO_PATHCONV=1 cmd /c build.bat`; expected PASS with local index persistence check.

- [ ] **Step 5: Commit**

```bash
git add src/Engine.cs tests/Verify.cs
git commit -m "fix: reuse local index until explicit scan"
```

---

### Task 5: Managed local metadata and cover

**Files:**
- Create: `src/LocalMetadata.cs`
- Modify: `src/Track.cs`, `src/Engine.cs:1282-1305`, `src/Engine.cs:1479-1535`, `src/CoverService.cs`, `src/HD2QD.HD2Music.csproj`, `tests/Verify.cs`
- Test: `.analysis/localmeta/LocalMetaProbe.csproj` (create scratch project and Program.cs)

**Interfaces:**
- Consumes: local file bytes, `CoverService.Decode` behavior, `Engine.GetArt` cache.
- Produces: `LocalMetadata.Read(string path)` and `LocalMetadata.ReadBytes(byte[] file)`, `Track.CoverBytes`, `CoverService.LoadBytes(byte[], int, bool)`, `Engine.GetLocalArt(Track, int, bool)`.

- [ ] **Step 1: Write failing parser test**

In `tests/Verify.cs`, add `CheckLocalMetadata`: construct a minimal ID3v2.3 byte array with `TIT2` (UTF-8 Chinese title), `TPE1`, `TALB`, `TLEN`, and `APIC` PNG bytes; call `LocalMetadata.ReadBytes` by reflection; assert title/artist/album/duration and non-empty cover. Also construct a minimal MP4 `mvhd`/`ILST` byte array and assert duration/title. Run build; expect FAIL.

- [ ] **Step 2: Implement `LocalMetadata` and index upgrade**

Create `src/LocalMetadata.cs` with fields `Title`, `Artist`, `Album`, `Duration` (seconds), `Cover` (byte[]), and static `Read(string path)` / `ReadBytes(byte[] file)`. Support ID3v2.2/2.3/2.4 text frames and APIC, GBK fallback when encoding byte is unreliable, MP4 ILST `©nam`/`©ART`/`©alb`/`covr`, and `mvhd` duration. Cap cover bytes. Add the file to `HD2QD.HD2Music.csproj`. In `LoadLocalIndex`, re-parse old rows with zero duration or no cover and save the upgraded index.

- [ ] **Step 3: Wire metadata into local tracks and covers**

In `AddFound`, call `LocalMetadata.Read`. Copy title/artist/album/duration into `LocalTrack` and cover into `LocalTrack.Cover`. Add `Track.CoverBytes` and copy it when building `Track` from `LocalTrack`. Add `CoverService.LoadBytes` and `Engine.GetLocalArt(Track, int, bool)` so `UpdateCovers` uses embedded bytes for local tracks.

- [ ] **Step 4: Run focused verification**

Run `MSYS_NO_PATHCONV=1 cmd /c build.bat`; expected PASS. Run the local metadata scratch probe against the existing m4a fixture; expected duration > 0 and cover/title present when embedded.

- [ ] **Step 5: Render and full verification**

Render local/search/queue pages at 1120x760 and inspect no overflow. Run `MSYS_NO_PATHCONV=1 cmd /c build.bat` once more; expected `OK: all checks passed`.

- [ ] **Step 6: Commit**

```bash
git add src/LocalMetadata.cs src/Track.cs src/Engine.cs src/CoverService.cs src/HD2QD.HD2Music.csproj tests/Verify.cs
git commit -m "feat: read local metadata and embedded cover"
```

## Self-Review

- Spec coverage: search paging → Task 1; append-and-play → Task 2; queue filter → Task 3; index schema/scan-only refresh → Task 4; index upgrade + metadata/cover → Task 5.
- Type consistency: `UiState.QueueQuery` is string; `QueueMatchFirst/MatchCount` are int; `LocalMetadata.Duration` is double seconds; `Track.CoverBytes` is byte[].
- Review Focus: each listed failure mode has a source or runtime assertion in its owning task.
- Proportion: decisions and interfaces are explicit; method bodies are left to the implementer.
