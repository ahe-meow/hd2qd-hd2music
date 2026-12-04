# DESIGN.md — HD2 Music PC workbench

The durable visual specification for the plugin's PC workbench. It records what must stay
stable when a page is refactored: colour/type tokens, the shell and spacing scale, control and
table geometry, the hover-popup contract, and the shared component inventory.

The source of truth for tokens is `src/Ui.xaml`; for components it is `src/UiComponents.cs`.
If either diverges from this document, the code wins and this file is updated in the same change.

## 1. Tokens (`src/Ui.xaml`)

| Token | Value | Use |
|---|---|---|
| `Ground900` | `#0C0E11` | page ground, manager frame |
| `Ground700` | `#1A1D21` | cards, nav rail, input fields |
| `Grid` | `#30353C` | borders, hover fill, rules |
| `Ink` | `#F2EFE4` | primary text |
| `Muted` | `#A9A596` | secondary text, placeholders, section labels |
| `Yellow` | `#FFD23F` | the only accent: selection, active rule, primary action |
| `Blue` | `#5AAAFF` | keyboard focus border only |
| `TapeInk` | `#14120A` | text drawn on Yellow |
| `Band` | `#0FFFFFFF` | selected list row |

Fonts: `Ui` = Bahnschrift, Microsoft YaHei UI (body 14, secondary 12). `Mono` = Cascadia Mono,
Consolas, Microsoft YaHei UI (numbers, times, counts; section labels 9 SemiBold). No new colours;
Yellow stays the only accent. Shared styles: `Ghost`, `Primary`, `Chip`, `Tick`, `ContextMenu`,
`MenuItem`, `Input`, `ScrollBar`, `Range`, `Row`.

## 2. Shell and spacing scale

- The top band keeps brand/account/status. The six page tabs live in the left rail, not the top.
- `NavRail`: **176px** wide, one **44px** item per page (`console`, `library`, `queue`, `search`,
  `radio`, `together`). Selection = 3px Yellow left rule + Ink label; hover = `Grid` fill.
- Content grid margin `18,16,18,104` (the bottom inset reserves the player dock). Card padding
  12–14, card head 32 or 38, card footer 28.
- Spacing scale: **4 / 8 / 12 / 16 / 24**. Controls on one line are 8 apart, cards 16 apart,
  large blocks 24 apart.
- Row heights: ordinary list 44, queue/search/local track 46, together room queue 34,
  input/button line 28.
- An action button belongs to the container it acts on. A page head owns only that page's
  `SectionLabel` and page-wide actions; a list's refresh/paging lives in its own card head.
- One line that does not fit is merged into a hover split, never wrapped onto a second line.
- Side-by-side cards share the same outer margin, top/bottom inset and full outline. A partial
  border on one of them reads as missing edges against the page ground.
- A long list scrolls vertically; it does not page. Horizontal scrolling is disabled on list
  boxes, so the two scrollbars never meet in a white corner. Secondary text is trimmed inside a
  star column; its full value lives in a wrapped tooltip capped at 320px.
- A composite action owns the 8px gap after it when placed in a plain stack. `InputActionRow`
  overwrites that margin so a row never gets the gap twice.

## 3. Controls and table geometry

- Every input and action button on a line is **28px** high (`UiComponents.BarHeight`), centred,
  with **8px** gaps (`BarGap`). Do not mix a 30px ghost with a hand-written 36px button.
- The `Input` style owns its 10px inset once in the template grid; `Padding` stays 0. The hint
  and the caret therefore share one origin. `Theme.S("Input")` returns this copy even in the
  manager, which defines its own older `Input` style with double padding.
- The `Tip` style gives every tooltip a dark Ground700/Grid chrome; tooltip content is never
  left on the host's default white balloon, which hides Ink text.
- Double click in an input selects a word (including a CJK run), triple click selects all,
  matching Windows text-field behaviour.
- Track columns are one geometry shared by header and rows: **# 44 / TRACK * / LENGTH 88 /
  EDIT 144**. 144 is measured: four 22px actions + three 8px gaps + a 16px right inset.
  The `#` header and row numbers are right-aligned with an 8px gutter so the index and title
  read as one group; LENGTH and EDIT stay right-aligned.
- The `Row` style has `Padding 12,7`; `TableHeader` insets the whole grid by `RowInset = 12` on
  both sides so every label sits above the value it names. `LENGTH` is right-aligned; `EDIT` is
  right-aligned with a 16px `EdgeInset` instead of touching the edge.
- Numbers, times and counts use `MonoText` / the `Mono` font. Single-line truncated text keeps
  its full value in a ToolTip; Chinese never drops below 12px.
- Radio programs are fetched **20 per page**; the first page loads with the channel, and the next page loads when the list is scrolled to the bottom. The endpoint's `publishTime` is absent, so sort
  time falls back to each program's `createTime`. The default order is **time ascending**.
  Program requests are spaced by 1000ms with one retry; a superseded channel's API error must
  never write the status notice or replace the current list.
- The plain program endpoint answers `405` under a short burst, so the encrypted `/weapi/...`
  fallback must match upstream byte-for-byte. `Weapi.RsaEncrypt` uses the reversed secret as a
  big-endian integer and the shared modulus constant; `Verify.exe` checks a fixed RSA vector.
- Local metadata reads should locate an MP4 `moov` atom by walking top-level boxes; a large `mdat`
  can place it outside both bounded head/tail windows. FLAC duration comes from STREAMINFO and
  tags/cover from Vorbis Comment/PICTURE blocks. Values absent from the file stay absent.

## 4. Hover-popup contract (`SplitActionButton`)

- The face runs the default action. Hovering it opens a `Popup` below with a 4px vertical offset;
  the alternate action is the single menu item.
- Moving the pointer from the face into the popup must **not** close it. A `DispatcherTimer`
  allows **220ms** inside the 180–250ms band before closing, and closes only when neither the
  face nor the menu reports `IsMouseOver`.
- `StaysOpen = true`, fade animation, transparent background; the face/menu hover pair and either
  click own closing. `StaysOpen = false` re-evaluates mouse focus on open, fires a spurious
  `MouseLeave` on the face and starts the close timer before the pointer can reach the menu.
  Menu items are 28–32px high with a pointer-crossable hit area.
- Used for: local `选择目录 / 粘贴目录`, search `搜索 / 粘贴并搜索`, radio
  `搜索电台 / 粘贴电台` and `筛选 / 粘贴筛选`, together `加入房间 / 粘贴并加入`.

## 5. Component inventory (`src/UiComponents.cs`)

| Component | Returns | Rule |
|---|---|---|
| `ActionButton` | `Button` | Ghost / Primary / Tiny / RoomBar / Link; caller's height (28 default); actions wrapped in try/catch |
| `SplitActionButton` | `FrameworkElement` | default face + hover alternate; owns the 220ms clickable popup |
| `InputActionRow` | `FrameworkElement` | input + buttons on one 28px line, 8px gaps |
| `CardWithHeaderListFooter` | `Border` | header / list / footer; the card owns its actions |
| `TableHeader` | `Grid` | 44 / * / 88 / 144, inset 12 on both sides |
| `ApplyTrackColumns` | `void` | applies the same four columns to a track row |
| `SectionLabel` | `StackPanel` | 6×6 Yellow square + Mono 9 SemiBold |
| `LabelValueRow` | `Grid` | 92px label column + Mono value |
| `FolderListItem` | `FrameworkElement` | 34px single-select row; Yellow mark/left rule; full path on ToolTip |
| `EmptyState` | `TextBlock` | Muted, centred, hit-test transparent; belongs to its container |
| `WrappedToolTip` | `TextBlock` | full secondary text, 320px cap, wrapped |
| `PagingFooter` | `FrameworkElement` | previous / page / next on one 28px line |
| `MonoText` | `TextBlock` | numbers, times, counts; Mono 12 default |
| `NavRail` | `FrameworkElement` | 176px, six 44px items, Yellow active rule |

## 6. Text and state rules

- Every visible string is passed as a literal bilingual key. `I18n.Apply()` walks the visual tree
  (`TextBlock`, `Button`, `CheckBox`, `TabItem`, `ComboBoxItem`, `TextBox` Tag/ToolTip), so both
  `src/Lang/en.json` and `src/Lang/zh-CN.json` must carry the same key.
- The UI reads snapshots from `UiState` / `RoomView`; it never keeps a second copy of the state.
- A fully loaded list is sorted in the Engine; the UI only sends sort intent (`SetPodcastSort`)
  and never keeps a sorted second copy of the rows.
- An empty list renders `EmptyState`, never blank rows kept for height. A recommended playlist
  with no usable tracks shows the empty state, and Play All filters blank rows before
  `StartPlay` (id-only placeholders are dropped at the data-mapping layer as well).

## 7. Screenshot

`docs/window.png` is an off-screen `RenderTargetBitmap` capture at 1120×760 of the default
console page: the 176px left rail, the idle now-playing card, the queue/system cards and the
dock. It is produced by the gitignored scratch harness at `.analysis/render/Render.csproj`
(`Render.exe --window <dll> <png>`), which loads the built DLL from bytes and needs neither the
manager nor the game. It shows an idle, signed-out session because the harness has no account
or stream; it is not a substitute for a live-manager capture.
