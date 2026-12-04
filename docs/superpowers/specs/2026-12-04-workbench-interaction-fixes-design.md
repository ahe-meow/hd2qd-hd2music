# Design — Workbench interaction and local metadata fixes (2026-12-04)

## Intent

Five user-reported gaps in the PC workbench: search stops at 25 results, playlist row clicks
replace the queue, queue filtering has no visible effect, local scan results are not reliably
reused, and locally played files show no progress or embedded metadata/cover. Fix them without
changing the visual world or adding external dependencies.

## Goals

- Search results load more pages when the list reaches the bottom.
- A playlist row click appends that one track to the current queue and plays it; only "全部播放"
  replaces the queue.
- Queue filter text and Enter produce visible filtering and a match count.
- The local index is loaded from disk on every launch and reused; only the explicit scan button
  rescans folders.
- Local mp3/m4a tracks carry duration, title, artist, album and embedded cover into playback and
  the status bar.

## Non-goals

- No new NuGet package or external decoder requirement.
- No redesign of the queue/search/local pages or token system.
- No full tag support for every audio format; mp3 and m4a are the first supported targets.
- No change to the game-side F7 filter protocol beyond keeping it in sync.

## Constraints

- UI reads `UiState` snapshots; Engine owns list state and sorting.
- All visible text is a bilingual key in both `src/Lang/zh-CN.json` and `src/Lang/en.json`.
- `cmd /c build.bat` must stay green; `Verify.exe` checks source markers and runtime behavior.
- Local cover bytes must be capped before writing to the index.
- Preserve the current queue when appending a browsed track.

## Approaches

1. **Managed metadata parser (chosen)**: parse ID3v2 (mp3) and MP4 ILST/mvhd (m4a) directly in
   C#, store fields plus a bounded cover byte array in `ncm_local_index.json`, and feed existing
   `CoverService` decoding from bytes. No dependency; requires careful atom/frame parsing and
   leaves exotic formats on filename fallback.
2. Windows Shell/WinRT properties: broader format support, but adds WinRT assembly references and
   risks the "only .NET Framework assemblies" Verify constraint.
3. External ffmpeg: quickest to probe, but metadata disappears for users without ffmpeg, which
   conflicts with the plugin's offline-first design.

## Design

### Search paging

- `SearchPage()` attaches a `ScrollViewer.ScrollChanged` handler like the radio episode list.
- Near the bottom, if `UiState.SearchMore == "ready"` or `"error"` and a request is not pending,
  call `Engine.SearchMore(state.SearchSerial)`.
- `RefreshSearch` includes `SearchSerial`, `SearchOffset`, result count and `SearchState` in its
  rebuild signature so appended rows and the search-state loading text appear. `SearchMore` is
  deliberately excluded: a `ready` → `loading` transition only starts a page request, so rebuilding
  rows there would reset the `_searchPageRequested` guard and jump back to the top.

### Playlist row intent

- Change `Engine.PlayPreviewTrack(Track)` from replacing `_queueTracks` with `_previewTracks` to:
  append the clicked track to the end of the current queue, bump `_queueRevision`, preserve
  `_currentList`/`_currentListId` and `_trackFirst`, and call `StartPlay` on the appended index.
- `Engine.PlayPreview()` remains the only playlist action that replaces the whole queue.
- Update the row tooltip/copy if needed so "单击播放" reads as append-and-play.

### Queue filter feedback

- Add `QueueQuery` and `QueueMatchFirst` to `UiState` and populate them in `Snapshot()` from
  `_queueQuery` / `_queueMatchFirst`.
- `RefreshQueue` filters displayed rows by title/artist/album when `QueueQuery` is non-empty,
  preserving the original queue indices for play/edit actions.
- Show a compact count/hint in the queue head, e.g. `筛选：x 首`, using a bilingual key; add a
  clear action when a filter is active.
- Enter continues to call the existing `queue_filter local <hex>` path; the visible change comes
  from the snapshot, not a second state source.

### Local index persistence

- `LoadLocalIndex()` remains the startup/re-entry source of truth. Entering the local library view
  does not rescan.
- Folder add/remove updates `ncm_local_folders.json` and the in-memory folder list, but does not
  call `ScanLocal()` automatically. Only the `扫描` button calls `ScanLocal()`.
- Save the index after every scan and load it on startup; keep the existing "file no longer exists"
  pruning in `LoadLocalIndex`.
- On load, upgrade old index rows automatically: re-parse tags for entries with `duration <= 0` or
  no cover, then save the upgraded index back. Users do not need to click 扫描 to see metadata.
- Removing a folder prunes saved index rows that belong to that folder and writes the index back,
  so removed tracks do not reappear after restart.

### Managed local metadata

- Add a small internal `LocalMetadata` reader:
  - MP3: ID3v2 `TIT2`/`TPE1`/`TALB`/`TLEN`, `APIC` cover bytes; duration from `TLEN` or a Xing/Info
    frame estimate when available. Support ID3v2.2 three-character frame IDs and UTF-8/UTF-16;
    when the encoding byte is not trustworthy, try GBK before falling back to the filename.
  - M4A: ILST `©nam`/`©ART`/`©alb`/`covr`; duration from `mvhd` (duration/timescale).
  - Fallback: filename title, parent-folder artist/album, duration 0, no cover.
- Extend `LocalTrack` and the saved index with `Cover` (base64 bytes, bounded) in addition to the
  existing `Duration`; keep the index version bumped.
- When building a `Track` from `LocalTrack`, copy `Title`, `Artist`, `Album`, `Duration`,
  `LocalPath`, and a local cover token/key.
- Add a `CoverService.LoadBytes(byte[], int, bool)` path and an Engine art-cache key for local
  cover bytes, reusing the existing WIC/ffmpeg image decode pipeline.
- `StreamPlayer.Start` receives the parsed duration, so progress and total time render correctly
  for supported files.

## Verification

- `Verify.exe`: source assertions for search scroll trigger, append-only `PlayPreviewTrack`,
  snapshot queue-filter fields, scan-only refresh, metadata reader entry points, and index schema.
- Scratch probes: inject search rows and scroll to bottom; call `PlayPreviewTrack` against a
  pre-filled queue; type a queue filter and check visible rows/count; load a saved local index;
  parse a real local mp3/m4a and assert duration/title/cover presence.
- `cmd /c build.bat` fully green; render search/queue/local pages at 1120x760 and inspect spacing.

## Builder calls

- Reuse the radio episode scroll pattern rather than inventing a second infinite-scroll component.
- Keep queue indices stable when filtering; do not rebuild a filtered second state list.
- Cap embedded cover bytes to avoid bloating the persisted index.
