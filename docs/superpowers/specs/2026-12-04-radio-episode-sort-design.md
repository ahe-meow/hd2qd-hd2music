# Design — Radio episode full load and sorting (2026-12-04)

## Intent

The radio tab currently shows only the first page of a channel's episodes (`limit=20`) and
labels them "更多节目". The user wants the whole episode list loaded and wants to sort it by
publish time or title, in ascending or descending order.

## Goals

- Load all pages of the selected channel's episodes, with a hard bound against a broken API.
- Sort the loaded list by publish time or title, either direction, without refetching.
- Give the user a visible control in the episodes card head; keep one state source.
- Keep the game-side/F7 view consistent with the manager view.

## Non-goals

- Changing the radio channel search/directory paging.
- Changing the meaning of `筛选播客节目`; it stays a game-side filter carried in the snapshot.
- Adding server-side title sorting; the Netease endpoint does not provide it.

## Constraints

- `AGENTS.md`: UI reads `UiState` snapshots; it must not keep a second copy of list state.
- Every visible string must exist in both `src/Lang/zh-CN.json` and `src/Lang/en.json`.
- Current behaviour loads 20 episodes per page via `/api/dj/program/byradio` with `asc=false`;
  the newest-first order is the default users already know.
- The endpoint returns each program's `publishTime` (milliseconds since epoch) alongside
  `mainSong`; the current `Track` model does not retain it.

## Approaches

1. **Engine-owned (chosen)**: Engine fetches all pages, stores `PublishTime` on `Track`, owns
   sort key/direction, and publishes the sorted list in `UiState`. UI sends sort intent and
   renders the snapshot. Keeps manager, F7 and status data in one order; costs a few engine
   fields and one bounded load loop.
2. UI-owned: PlayerView sorts a private copy after Engine loads all pages. Smaller diff, but
   creates a second state source and makes F7/game order disagree with the visible list.
3. Keep the server's `asc` flag and sort only the current page. Rejected: not a full load, and
   it cannot sort titles across pages.

## Design

### Engine and data

- Add `public long PublishTime;` to `Track`, populated from the program object's `publishTime`.
- Add bounded constants: `PodcastMaxPages = 50`, `PodcastMaxTracks = 1000`. `PostPodcast()`
  loops pages until `More` is false, `Offset` stops advancing, or a bound is reached. It keeps
  the newest serial/channel guard and coalescing already in place.
- Publish progressive snapshots after each page: clear `_podcastTracks`, add the accumulated
  rows, keep `_podcastState = "loading"`, then set `ready` and apply the chosen sort at the end.
- On truncation set a bilingual notice key, e.g. `节目仅显示前 1000 期`, in both language files.
- Add `_podcastSortKey` (`"time"` or `"title"`) and `_podcastSortDesc` (bool). Defaults:
  `"time"` + descending (newest first).
- `SetPodcastSort(string key)`: same key toggles direction; a different key selects `"time"`
  descending or `"title"` ascending. Sorting happens under `_lock` with a stable tiebreak on
  track Id. No refetch.
- Remove the "更多节目" control from the radio page; `PodcastMore()` remains as an inert
  compatibility entry point for existing F7 calls.

### Snapshot and UI

- Add `PodcastSortKey` and `PodcastSortDesc` to `UiState`.
- In the episodes card head, dock right two compact Ghost actions: `时间 ↓` / `时间 ↑` and
  `标题 ↓` / `标题 ↑`. The active key uses Primary style; the other stays Ghost. Clicking calls
  `_engine.SetPodcastSort("time"|"title")`.
- The existing `_episodeTitle` and `EPISODES` label stay on the same 32px head line; the title
  fills the remaining space and truncates. The count continues to read `n 期`.
- All four button labels and the truncation notice get entries in both language files.

### Verification

- `Verify.exe`: source assertions for full-load loop bounds, `PublishTime`, snapshot fields,
  `SetPodcastSort`, and the absence of the "更多节目" UI control.
- `Verify.exe` runtime assertion (durable): inject three `Track`s with distinct `PublishTime` and
  `Title` into the Engine's private `_podcastTracks`, call `SetPodcastSort` by reflection, and assert
  snapshot order and sort flags for default time-descending, same-key toggle, title case-insensitive
  ascending, title reverse and unknown-key fallback. It also asserts `_podcastSerial` and
  `_podcastRequesting` are unchanged across every sort call — that is the "no new API request"
  proof; an episode-count check alone cannot detect a refetch.
- The 1000-episode cap and stuck-offset termination are covered by the full-load source assertions
  and the loop's termination logic, not by a runtime fake-API probe: injecting a fake API is outside
  this design's scope. No 1000/truncation runtime probe exists.
- `cmd /c build.bat` must be fully green; render the radio page at 1120x760 and inspect the
  card head for overflow.

## Open decisions made by the builder

- Title sort uses `StringComparer.CurrentCultureIgnoreCase`; ties break by track Id.
- First switch to title uses ascending order because that is the natural reading order; first
  switch back to time uses descending order to preserve the existing default.
