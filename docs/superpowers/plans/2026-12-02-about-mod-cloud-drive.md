# About Mod Cloud Drive Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 在插件“关于”板块加入“原模块网盘”链接按钮，并在说明文字中补充网盘获取途径，中英双语齐全。

**Architecture:** 复用 `GhostButton`/`OpenUrl` 与 `I18n.Apply()` 的整句键机制；只改 `PlayerView` 关于面板、两个 Lang JSON 和 Verify 断言，不新增控件样式或容器。

**Tech Stack:** C# / .NET Framework 4.8 / WPF。

**Spec:** `docs/superpowers/specs/2026-12-02-about-mod-cloud-drive-design.md`

## Global Constraints

- 按钮顺序固定：`原作者主页` → `原模块网盘` → `本项目仓库`。
- 网盘 URL 固定 `https://yun.139.com/shareweb/#/w/i/2yA8K4Bpnhqck`，只打开浏览器，不下载/解析。
- 中文按钮 `原模块网盘`，英文 `Mod cloud drive`。
- 说明句中文：`原版作者：127_MU@BiliBili。本项目仅是对其 HD2 Music Mod 与网易云在线助手的移植与优化，不包含模组文件。游戏内显示歌词需要同作者的 HD2 Music Mod，请到 127_MU@BiliBili 个人主页或原模块网盘获取。`
- 说明句英文：`Original author: 127_MU@BiliBili. This project is only a port and improvement of their HD2 Music Mod and online helper; no mod files are included. In-game lyrics require the same author's HD2 Music Mod, available from their Bilibili page or the mod's cloud drive.`
- 双语硬约束：所有可见文本键同时存在于 `src/Lang/zh-CN.json` 与 `src/Lang/en.json`。
- 不改 README、不重拍 `docs/window.png`、不加依赖、不加颜色。
- `cmd /c build.bat` 必须全绿。

## Review Focus

1. 点击“原模块网盘”必须打开指定 yun.139.com URL，不能误开 B 站或 GitHub。
2. 英文模式下按钮显示 `Mod cloud drive`，说明句无中文残留；中文模式整句命中翻译。
3. 三个按钮顺序不因语言切换或 I18n.Apply 重排。
4. 不触碰现有两个按钮的 URL 与文案。
5. 不新增可见文本却缺少任一语言键（Verify 覆盖）。

---

### Task 1: 关于板块按钮与说明文案

**Files:**
- Modify: `src/PlayerView.cs:2235-2247`
- Modify: `src/Lang/zh-CN.json`
- Modify: `src/Lang/en.json`
- Test: `tests/Verify.cs`

**Interfaces:**
- Consumes: `GhostButton(string, Action)`, `OpenUrl(string)`, `Words.Get`, `I18n.Apply`
- Produces: 三个按钮的可见键与 URL，一条整句说明键

- [ ] **Step 1: 写失败断言**

在 `CheckI18n` 的键表中加入 `原模块网盘` 与新的整句说明键，断言 `Words.Get("zh-CN", key) != key`、`Words.Get("en", key) != key`、`zh != en`。运行 `cmd.exe //c build.bat`，期望 FAIL（新键缺失）。

- [ ] **Step 2: 更新双语键**

在 `src/Lang/zh-CN.json` 与 `src/Lang/en.json` 加入 `原模块网盘` 键（zh 值与键相同，en 值 `Mod cloud drive`）；用 Global Constraints 中的新句子替换旧说明键对应的值，保持键名不变（旧键中文原句在 zh 文件里，英文映射在 en 文件里）。

- [ ] **Step 3: 插入按钮与更新说明键**

在 `src/PlayerView.cs` 的 `links.Children.Add(GhostButton("原作者主页", …))` 与 `links.Children.Add(GhostButton("本项目仓库", …))` 之间插入 `links.Children.Add(GhostButton("原模块网盘", delegate { OpenUrl("https://yun.139.com/shareweb/#/w/i/2yA8K4Bpnhqck"); }));`，并把说明 `TextBlock` 的 `Text` 改为 Global Constraints 中的中文整句（I18n.Apply 会按整句键翻译）。

- [ ] **Step 4: 验证按钮顺序与 URL**

在 Verify 中新增对 `BuildAboutLinks` 的反射检查（若需要，将关于按钮构造抽成 `private static StackPanel BuildAboutLinks()`；若不想改结构，则改为读取编译后 IL 中字符串常量的断言）。断言三个按钮文本键按序为 `原作者主页`、`原模块网盘`、`本项目仓库`，且 yun.139.com URL 作为字符串常量存在。运行 `cmd.exe //c build.bat`，期望全部 OK。

- [ ] **Step 5: Commit**

```bash
git add src/PlayerView.cs src/Lang/zh-CN.json src/Lang/en.json tests/Verify.cs
git commit -m "feat: add mod cloud drive link to the about panel"
```
