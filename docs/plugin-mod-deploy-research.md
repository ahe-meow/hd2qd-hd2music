# 插件能否让 hd2qd 管理器部署 mod（一手来源调研）

> 问题：插件能否请求 HD2 Mod Quick Deploy 管理器把某个 mod 部署到游戏目录？两条候选路径——给管理器一个 URL 让它下载，或插件把 mod 文件打包自带交给管理器部署？

## 结论速览

| 方式 | 是否可行 | 准确说法 |
|---|---|---|
| **给 URL 让管理器下载并部署** | **不可行（没有这个宿主 API）** | 插件与管理器之间没有任何接收 URL 的部署接口。管理器确实有 `hd2qd add-link URL` 命令，但那是给玩家/脚本用的 CLI，不是插件 host 契约；插件要下载必须自己下载。 |
| **插件自带 mod 文件、由管理器部署** | **可行，但有条件** | 唯一的官方通道是 **受保护 mod（protected mod）协议**：mod 的 `hd2_license.json` 声明 `"payload": {"deploy": "game", "mode": "deploy"|"session"}`，插件实现 `ModSource` / `PrepareDeploy` / `EndSession`，把文件准备好放进 `host["stage"]`（`<游戏目录>\hd2qd_stage`）指定的文件夹，管理器从该文件夹硬链接部署到游戏。自 Quick Deploy 0.23.0 起。 |

一句话：**管理器只负责"从插件给的文件夹部署"，不负责"按插件给的 URL 下载"。下载/解密由插件自己做。**

## 调研范围与方法

- 本地上游 clone：`ref-hd2qd-plugins/`，`upstream = https://github.com/pat-pat-patrick/hd2qd-plugins.git`（`origin` 为 `ahe-meow` fork），HEAD `b21513cd`；`docs/`、`example/`、`README.md` 与 `upstream/main` **逐字节一致**（`git diff --stat HEAD upstream/main -- docs example README.md` 无输出）。
- 在线一手来源：`raw.githubusercontent.com` 上的官方 `docs/plugin-authors.md`、管理器 `hd2-mod-cli` 的 `develop` 分支源码、真实插件 `hd2-mod-license` 源码。
- 搜索词（本地与网页）：`ModSource`、`PrepareDeploy`、`EndSession`、`hd2_license`、`payload.deploy`、`payload.mode`、`stage`、`download`、`url`、`embed`、`run_command`、`deploy`、`protected`、`add-link`。
- 对"没有"的判断不是只靠没搜到：上游文档把**全部**插件成员和 **host 键**逐项列成表（见下），管理器源码里 `PluginFiles.ModSource/PrepareDeploy/EndSession` 是唯一与"插件提供 mod 文件并部署"相关的调用点，可直接排除其它接口。

## 1. 插件与管理器的通信机制

**文档明确写了**（`ref-hd2qd-plugins/docs/plugin-authors.md:3-16`）：

- 插件是 .NET Framework 4.8 类库 `HD2QD.<name>.dll`，玩家在管理器"插件"页添加（`README.md:25-38`）；管理器存到 `%USERPROFILE%\.hd2-mod-cli\plugins` 并在启动时加载。
- 管理器**按名称调用**插件，不共享类型，只传字符串/数字/布尔/委托/Json 结构：`Dictionary<string, object>`、`List<object>`、`long`、`double`、`string`、`bool`（`docs/plugin-authors.md:8-10`）。
- 程序集只有一个公开类 `Plugin`；`Api` 必须是 `const int`，当前契约版本 `2`（`docs/plugin-authors.md:16-23`）。
- 每次调用传入同一个 `host` 字典（`docs/plugin-authors.md:51-79`）。与部署相关的键：

| 键 | 类型 | 含义 |
|---|---|---|
| `data` | `string` | 游戏 `data` 文件夹；未设置游戏目录时为 `null` |
| `mods` | `Func<List<Dictionary<string, object>>>` | 按加载顺序的已启用 mod，每项 `{name, archives}` |
| `library` | `Func<List<Dictionary<string, object>>>` | 库中所有 mod，每项 `{name, path, enabled, settings}` |
| `stage` | `string` | `<游戏目录>\hd2qd_stage`，`ModSource` 文件夹放这里以便管理器硬链接部署；0.23.0 起 |
| `run_command` | `Func<string, string, string[], string, Process>` | 在独立进程运行插件自己的命令；0.27.0 起 |
| `for_session` | `bool` | 仅 `PrepareDeploy` 中有 |
| 窗口专用 | `tab` / `window` / `ask` / `tell` / `foot` / `refresh` | 标签页、窗口、询问/消息框、状态栏、刷新 |

**结论：这是进程内 .NET 反射调用 + 一个字典参数，不是 HTTP、本地 IPC 或文件协议。** 管理器侧源码印证：`core/Plugins.cs` 用 `PluginFiles.Call(type, ...)` 按方法名调用插件（`https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/core/Protected.cs:234-271`）。

## 2. 有没有"请求管理器部署 mod"的 API

**有，但只有一个，且是"拉取"式而非"下令"式。** 文档明确写了三个可选成员（`docs/plugin-authors.md:46-48`，中文版 `docs/plugin-authors.zh-CN.md:44-46`）：

```csharp
// 受保护 mod（hd2_license.json 的 payload.deploy == "game"）的文件从哪来
Dictionary<string, object> ModSource(string modFolder, Dictionary<string, object> host);
// 部署前 / 启动游戏前，把受保护 mod 的文件准备好（后台线程，可较慢）
bool PrepareDeploy(Dictionary<string, object> host);
// 管理器在无会话模式 mod 的情况下重新部署后，删除这些 mod 的文件
void EndSession(Dictionary<string, object> host);
```

`ModSource` 返回值：
- 就绪：`{folder, mode}`，`folder` 的目录结构须与该 mod 自身的目录结构一致；
- 未就绪：`{folder: "", mode, why}`，`why` 用 `host["lang"]` 的语言，显示在 mod 行上，**该 mod 不参与部署**；
- 不是本插件负责的 mod：`null`。

管理器源码进一步确认（一手源码，非推断）：
- 触发条件是 mod 根目录的 `hd2_license.json` 含 `"payload": {"deploy": "game", "mode": "deploy" | "session"}`（`https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/core/Protected.cs:8-10,44,47`；真实插件对字段的解析见 `https://github.com/pat-pat-patrick/hd2-mod-license/blob/main/plugin/src/Payload.cs:124-142`）。
- `PrepareDeploy` 只在有启用的受保护 mod 时调用，运行前在后台线程执行；`host["for_session"] = true` 时连 `mode: "session"` 的也准备（`core/Protected.cs:121-130`）。
- 管理器把 `ModSource` 返回的 folder 作为该 mod 的部署来源：`Deploy.BaseOf(mod)` 对受保护 mod 返回 `src.Folder`，`Deploy.IncludedFolders` 从那里取 patch 文件（`core/Deploy.cs:70-110`）。
- 未就绪时是"扣下"而非报错：mod 被排除在部署外、行上给提示，库里其余 mod 照常部署（`core/Protected.cs:23-25,104-106`）。
- `host["stage"]` 由管理器构造为 `<game>\hd2qd_stage`（`core/Plugins.cs:526-528`）。

**注意边界**：这里没有 `DeployMod(url)`、`AddMod(...)` 之类的通用"部署这个 mod"接口；传入的参数是 `modFolder`（库里 mod 的文件夹）和 `host`，**没有 URL 参数**。所谓"请求部署"实际是：mod 已在库里且已启用 → 管理器在部署流程中反过来问插件"文件在哪/好了没"。

## 3. URL 下载方式

**文档/源码均不存在"管理器按插件给的 URL 下载并部署"的能力。** 判断依据：

1. 宿主契约的 host 键表（`docs/plugin-authors.md:51-79`）和成员表（`:36-49`）里没有任何 URL 入参或下载回调。
2. 唯一把文件交给管理器部署的入口是 `ModSource` 返回**本地 folder**，不是 URL（`docs/plugin-authors.md:46`；`core/Protected.cs:98,234-242`）。
3. 规则明确插件要下载就自己下载：`docs/plugin-authors.md:186`（"read files and the network off the UI thread"）/ 中文 `:180`。
4. 管理器确实有 URL 下载能力，但**属于玩家/脚本层的 CLI**：`hd2qd add-link URL [--file ID] [--name N] [--new]`，下载 GameBanana/ModWorkshop/GitHub/direct zip 后**加入库**，不含"插件调用"语义（`https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/core/Commands.cs:135-138`；管理器 `dev-README.md:997`）。插件技术上可以在规则允许范围内自行 `Process.Start` 启动玩家已安装的管理器 CLI 来加库（`docs/plugin-authors.md:190`），但那不是受支持的 host 契约，且"加入库"≠"部署到游戏"。

**真实插件的做法**（可运行的证据，非推断）：官方会员授权插件自己下载。
- `https://github.com/pat-pat-patrick/hd2-mod-license/blob/main/plugin/src/Packages.cs:116-170`：`PackageFetch(guid, folder, progress, host)` 用 `HttpClient` 下载 zip，校验 SHA-256，失败抛异常；`:81-83` 限制链接必须是发证方自己的域名（https，仅本机测试发证方允许 http）。
- `.../plugin/src/Payload.cs:314-366`：从带签名的 receipt 里取 `{url, hash}`，逐项校验 URL 属于 issuer、校验 SHA-256，处理 403/中断/停滞。
- 管理器侧的失败语义：插件没准备好 → `ModSource` 返回 `folder: ""` → 该 mod 被排除，不是整个部署失败（上一节）。

**安全/认证边界（文档明确写了）**：
- 插件不得携带或运行时下载**可执行程序/库**来运行或加载：不嵌入 `.exe`/`.dll`（含压缩），不用 `Assembly.Load`，下载的也不能是拿来运行/加载的程序（`docs/plugin-authors.md:188-191`；`README.md:85-94` 社区条件 5）。
- 社区列表插件要求：GitHub 公开源码、指定 SPDX 许可证、每次版本由 GitHub Actions 构建并带 provenance attestation、`sha256` 校验；管理器只从 GitHub 和官方镜像下载插件（`README.md:57-79`）。社区插件未经审核，添加时需玩家确认信任作者（`README.md:59-64`）。
- 对**mod 数据文件**（Lua/patch/音库等）没有文档化的全局 URL 白名单；上面那个真实插件是自己把 URL 限制在 issuer 域名并校验哈希。

## 4. 插件自带方式

**可行路径**：插件把 mod 文件作为数据放进自己的资源或在运行时生成，用 `PrepareDeploy` 写入 `host["stage"]` 下的文件夹（布局须与该 mod 自身一致），由 `ModSource` 把 folder 报给管理器，管理器硬链接部署。真实插件的目录约定示例：`<stage>\license\<issuer>\<wire>.<base 前 12 位十六进制>`（`.../plugin/src/Stage.cs:119-125`）。

**明确限制与"不可行"部分**：
- 插件本体是一个 DLL；上游文档和 `community.json` 没有"插件 ZIP 里放 xx 目录，管理器部署插件时自动部署到游戏"的约定。管理器插件页添加的是 `HD2QD.<name>.dll`（`README.md:25-38`）。
- 这条通道**只对受保护 mod 生效**（`hd2_license.json` 的 `payload.deploy = "game"`）。普通 mod 没有"插件给它注入文件并让管理器部署"的宿主 API；插件只能在自己权限内写文件（`docs/plugin-authors.md:187`："A plugin runs with the manager's permissions"）。
- 不能把 `.exe`/`.dll` 打包进插件或运行时下载来加载（上一节）。mod 的数据文件不属于这条禁令，但会通过"自带即自带源码构建"的审核关注（`README.md:85-94` 提到检查器会指出"程序它启动、原生代码它调用"，供人工读源码）。
- 版本限制：`ModSource`/`PrepareDeploy`/`EndSession`/`stage` 需 Quick Deploy **0.23.0+**；`tab`/社区列表 0.26.0+；`run_command` 0.27.0+（`docs/plugin-authors.md:46-49,65-66,73`）。

## 5. 真实实现（证明能力可用）

1. **管理器自带的测试插件**：`https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/tests/SamplePlugin/Plugin.cs:157-211` —— 用 `sample_protected.txt` 标记受保护 mod，`plain\` 代表解密产物，`PrepareDeploy` 把它复制到 `stage`，`ModSource` 返回 `{folder, mode}`，`EndSession` 删除会话模式文件。本地快照 `.analysis/manager/Plugin.cs:129-191`（父目录，非本仓库）是同协议的旧版样本。
2. **生产插件 HD2QD.License**：`https://github.com/pat-pat-patrick/hd2-mod-license/blob/main/plugin/src/Stage.cs:28-33,119-125,149-237` 完整实现 `ModSource`/`PrepareDeploy`/`EndSession`；`Files[]` 布局在 stage 文件夹里，与 mod 自身一致；就绪标记 `.hd2qd_ready` 最后写入；未就绪时返回带 `why` 的字典。
3. 上游 `example/Plugin.cs` **并未**演示这套部署 API（`ref-hd2qd-plugins/example/Plugin.cs:14-90` 只有 `Api`/`Kind`/`Open`/`ModNote`/`Commands`/`Run`/`Start`）。文档 `:12` 称 example "uses every call below"，这是文档措辞过宽；真正演示部署 API 的是上面两个源码。

## 6. 差异与需要注意的地方

- 本地 `ref-hd2qd-plugins` 的 HEAD 比 `upstream/main` 多几个提交，但 diff 只涉及 `community.json` 与 `locales/zh-CN.json`；**插件文档/示例与上游一致**，不存在本地与上游文档冲突。
- 管理器 `hd2-mod-cli` 的 `master` 分支是旧版（最新提交 2026-11-10，约 0.11.0），没有 `Protected.cs`；受保护 mod 协议在 **`develop` 分支**（tag 到 `v0.29.0-dev`）。本地 `.analysis/manager/` 是 develop 的快照，但 `dev-MainWindow.cs` 等大文件与 master 的同名文件混杂，引用时以 GitHub develop 路径为准。
- `hd2-mod-license` 的 `spec/protocol.zh-CN.md:17-27` 给出的 `hd2_license.json` 示例只有 `protocol/issuer/name/key`，是早期版本；`payload.deploy: "game"` 是后续扩展，以管理器 `core/Protected.cs:8-10` 和插件 `Payload.cs:124-142` 为准。

## 来源清单

一手文档：
- `ref-hd2qd-plugins/docs/plugin-authors.md`（本地；等同 `https://github.com/pat-pat-patrick/hd2qd-plugins/blob/main/docs/plugin-authors.md`）
- `ref-hd2qd-plugins/docs/plugin-authors.zh-CN.md`
- `ref-hd2qd-plugins/README.md`、`ref-hd2qd-plugins/example/Plugin.cs`

一手源码：
- `https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/core/Protected.cs`
- `https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/core/Plugins.cs`
- `https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/core/Deploy.cs`
- `https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/core/Commands.cs`
- `https://github.com/pat-pat-patrick/hd2-mod-cli/blob/develop/tests/SamplePlugin/Plugin.cs`
- `https://github.com/pat-pat-patrick/hd2-mod-license/blob/main/plugin/src/Stage.cs`
- `https://github.com/pat-pat-patrick/hd2-mod-license/blob/main/plugin/src/Packages.cs`
- `https://github.com/pat-pat-patrick/hd2-mod-license/blob/main/plugin/src/Payload.cs`
