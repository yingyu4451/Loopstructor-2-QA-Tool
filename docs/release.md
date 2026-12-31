# 构建、发布与更新

## 固定依赖

| 依赖 | 版本 | 来源 |
| --- | --- | --- |
| .NET SDK | 8.0.426 | `global.json`（精确版本，禁止前滚），`scripts/bootstrap.ps1` 安装到仓库 `.dotnet` |
| BepInEx 运行时 | 5.4.23.5 win-x64 | `Directory.Build.props` 的下载地址与 SHA-256：`82f9878551030f54657792c0740d9d51a09500eeae1fba21106b0c441e6732c4` |
| BepInEx.Core | 5.4.21 | 插件 NuGet 引用 |
| UnityEngine.Modules | 2022.3.62 | 插件与 Editor Bridge 运行时引用 |
| 插件目标框架 | netstandard2.1 | 游戏 Mono 2.1 |
| 公共依赖（Core/Plugin/EditorBridge.Runtime） | Newtonsoft.Json 13.0.2 | NuGet 引用；与游戏及 Unity 自带的 Json.NET 13.0.2 API 对齐。13.0.3+ 新增的 `JToken.ToString(Formatting)` 重载在游戏内不存在，会导致运行时 `MissingMethodException`。Host 与测试项目仍使用 13.0.4（自带运行时，不进入游戏进程） |
| 测试依赖 | xunit 2.9.3、xunit.runner.visualstudio 4.0.1、Microsoft.NET.Test.Sdk 18.11.0、Mono.Cecil 0.11.6 | `tests/Loopstructor.AutoPlayer.Tests` |
| Editor Bridge | UPM 包，Unity 2022.3，依赖 `com.unity.nuget.newtonsoft-json` 3.2.1 | `resources/unity-package/com.loopstructor.qa-editor-bridge` |
| Electron | 44.9.0 | `desktop/package.json`（精确版本） |
| Node.js | 24 | 构建与 CI（Electron 44.9 内置 Node 24.22） |
| pnpm | 11.28.5 | `desktop/package.json` 的 `packageManager` |
| Vue / Vite / TypeScript / typescript-eslint | 3.5.44 / 8.3.4 / 5.9.3 / 8.72.0 | `desktop/package.json`（TypeScript 7 因 typescript-eslint 与 vue-tsc 尚不支持而未升级） |
| Tailwind / daisyUI | 4.3.3 / 5.7.50 | `desktop/package.json` |
| 界面图标 | @iconify/vue 5.0.4 + @iconify-icons/mdi 2.0.0 | `desktop/package.json` 与 `desktop/src/icons.ts`（离线图标数据静态导入，无 Iconify API 请求；不使用 lucide） |
| 发布 RID | win-x64 | Host、Updater、Launcher 发布 |

## 本地构建和测试

```powershell
./scripts/bootstrap.ps1
./scripts/build.ps1 -Configuration Release
./scripts/test.ps1 -Configuration Release -NoRestore -NoBuild
```

- `bootstrap.ps1` 只安装固定 SDK 到 `.dotnet`，若已存在同版本则跳过。
- `build.ps1` 参数：`-Configuration`（Debug/Release，默认 Release）、`-Version`（覆盖编译版本，发布时使用）、`-NoRestore`、`-SkipPnpmInstall`、`-SkipDotnetBuild`（只改桌面端时跳过 .NET 构建）、`-SkipDesktopBuild`（只改 C# 时跳过桌面端构建）。
- `test.ps1` 参数：`-Configuration`、`-NoRestore`、`-NoBuild`、`-SkipDotnet`（只改桌面端时跳过 .NET 测试）、`-SkipDesktop`（只改 C# 时跳过桌面端检查）、`-DotnetFilter`（传给 `dotnet test --filter`）。默认依次执行：解决方案测试（TRX 输出到 `artifacts\TestResults`）、`Verification` 控制台校验、`pnpm typecheck`、`pnpm lint`、`pnpm test`。
- `desktop` 单独命令：`pnpm build`、`pnpm typecheck`、`pnpm lint`、`pnpm test`、`pnpm test:e2e`（Playwright，会先构建）；单个 spec 用 `pnpm exec playwright test e2e/desktop.spec.ts -g "<用例名>"`。
- CI 额外运行 `pnpm test:e2e`；本地运行该命令需要可交互的桌面会话。

### 内循环提速（实测，2026-10-23）

典型小改动的固定等待时间（本机实测，热缓存）：

| 步骤 | 命令 | 耗时 |
| --- | --- | --- |
| 全量构建 | `build.ps1 -SkipPnpmInstall` | ~23 s |
| 只构建桌面端 | `build.ps1 -SkipPnpmInstall -SkipDotnetBuild` | ~4 s |
| 只构建 C# | `build.ps1 -SkipPnpmInstall -SkipDesktopBuild` | ~2 s（增量） |
| 全量测试 | `test.ps1 -NoRestore -NoBuild` | ~107 s（其中 .NET 约 60–90 s） |
| 只测桌面端 | `test.ps1 -NoRestore -NoBuild -SkipDotnet` | ~13 s |
| 只测 C#（全量） | `test.ps1 -NoRestore -NoBuild -SkipDesktop` | ~63 s |
| 只测 C#（过滤） | `test.ps1 -NoRestore -NoBuild -SkipDesktop -DotnetFilter "FullyQualifiedName~SaveBackupServiceTests"` | ~5–10 s |
| 全量 E2E | `cd desktop; pnpm exec playwright test` | ~38 s |
| 单个 E2E 用例 | `cd desktop; pnpm exec playwright test e2e/desktop.spec.ts -g "<用例名>"` | ~10–18 s |
| 本地整包 | `package.ps1 -Version <版本> -SkipBuild` | ~63 s |

- 只改界面/桌面逻辑时，内循环用「桌面端构建 + `-SkipDotnet` 测试 = ~17 s」，E2E 只跑相关 spec，发布前再跑一次全量。
- 只改 C# 时用「`-SkipDesktopBuild` 构建 + `-SkipDesktop` + `-DotnetFilter` 定向测试」，全量 .NET 测试留给发布前。
- 提交 + 推送（含 GitHub TLS 偶发重试）通常 ~10 s；Release 流水线是主要固定开销（见下）。


## 本地打包

```powershell
./scripts/package.ps1 -Version 0.6.160
```

参数：`-Version`（缺省取 `Directory.Build.props` 的 `VersionPrefix`；发布时必须显式传入与源码一致的版本）、`-SkipBuild`（复用已有构建产物）、`-SevenZipPath`（7-Zip 路径，缺省自动探测）。

流程：校验版本（`PluginInfo.cs` 与参数一致）→ 构建（或跳过）→ 组装 `artifacts\package\Loopstructor-2-QA-Tool\` → 生成 `checksums.sha256` → 用 7-Zip 以最大压缩率生成 zip → 校验 zip 与目录一致且无嵌套压缩包。

输出到 `artifacts\release\`：

```text
Loopstructor-2-QA-Tool-0.6.160-win-x64.zip
Loopstructor-2-QA-Tool-0.6.160-win-x64.zip.sha256
autoplayer-update-manifest.json
```

- zip 内只有一个顶层目录 `Loopstructor-2-QA-Tool\`；目录结构见 [architecture.md](architecture.md#发布包结构)。
- `checksums.sha256` 是 `"<sha256>  <相对路径>"` 行列表，覆盖 zip 内除自身外的全部文件。
- 不能直接复制 `artifacts\package\...` 目录发布；发布产物是 zip、sha256 与清单三件套。

## 更新清单

清单文件为 `autoplayer-update-manifest.json`，schema 3：

```json
{
  "schemaVersion": 3,
  "version": "0.6.160",
  "runtimeIdentifier": "win-x64",
  "assetName": "Loopstructor-2-QA-Tool-0.6.160-win-x64.zip",
  "sha256": "<整包 SHA-256>",
  "size": 123456789,
  "deltaAssets": [
    {
      "fromVersion": "0.6.156",
      "assetName": "Loopstructor-2-QA-Tool-0.6.159-to-0.6.160-win-x64.delta.zip",
      "sha256": "<增量包 SHA-256>",
      "size": 1234567
    }
  ]
}
```

- 客户端（`GitHubReleaseClient`）要求 `schemaVersion == 3`；未知 schema 直接拒绝。
- `deltaAssets` 最多 16 项；`fromVersion` 必须与已安装版本完全相等（Ordinal），不做“近似版本”匹配。
- 增量包由 `scripts/package-delta.ps1` 生成，参数：`-BaseArchive`、`-BaseManifest`、`-TargetPackageDirectory`、`-TargetVersion`、`-ReleaseDirectory`。输出 `Loopstructor-2-QA-Tool-<from>-to-<to>-win-x64.delta.zip` 与 `.sha256`，并把增量项写回目标清单。
- 增量包根目录固定为 `Loopstructor-2-QA-Tool.delta\`，内含 `files\`（相对目标包根的文件）和 `checksums.sha256`（目标整包完整校验和）；重建时先校验当前安装版本与 `fromVersion` 一致，再校验重建结果的校验和与目标清单。
- 任一校验失败时客户端回退整包；不使用增量包作为唯一更新路径。
- 增量包只包含相对上一发布版本内容变化的文件，不做二进制差分（`scripts/package-delta.ps1` 按 SHA-256 对比目标包与基线包）。0.6.81 起 Electron 主程序与静态资源在 patch 版本之间保持字节不变，常规 patch 发布的增量包因此只有 MB 量级。

## GitHub Actions

### CI（`.github/workflows/ci.yml`）

- 触发：所有分支 push、pull_request、手动 dispatch。
- 运行环境：`windows-2022`，超时 45 分钟，`contents: read`。
- 步骤：checkout → 安装 pnpm 11.28.5 → Node 24（缓存 pnpm）→ `pnpm install --frozen-lockfile` → 缓存固定 .NET SDK 与 NuGet 包 → `bootstrap.ps1` → `build.ps1 -Configuration Release` → `test.ps1 -Configuration Release -NoRestore -NoBuild` → `pnpm test:e2e` → 校验全部 `scripts/*.ps1` 可解析且语义版本比较正确 → 上传 TRX 测试结果（保留 14 天）。

### Release（`.github/workflows/release.yml`）

- 触发：推送 `v*` 标签；手动 dispatch 需输入不带 `v` 的版本号（仅产出 artifact，不发 Release）。
- 权限：`contents: write`；并发组 `release-<ref>`，不取消进行中的发布。
- 步骤：
  1. checkout（`fetch-depth: 0`）→ 预检全部 `scripts/*.ps1` 语法 → 依赖安装、缓存、按标签/输入解析版本 → 用 `scripts/common.ps1` 校验版本为规范语义版本（不符即失败）→ bootstrap、构建、测试、E2E。版本号只通过 `env` 传给 PowerShell 步骤，不直接拼进 `run:` 脚本。
  2. `package.ps1 -Version $env:PACKAGE_VERSION -SkipBuild` 生成整包、SHA-256 与 schema 3 清单。
  3. 仅在标签触发时：按 `v*` 版本倒序查找上一个已发布（非 draft、非 prerelease）版本，下载其整包与清单，校验 schema/版本/RID/文件名/大小/SHA-256，再用 `Verification --verify-release-package` 校验包结构；全部通过才作为增量基线。
  4. 有基线时运行 `package-delta.ps1` 生成增量包，并运行 `verify-release-assets.ps1` 校验整包与增量包布局。
  5. 直接校验本地 staging 目录 `artifacts\package\Loopstructor-2-QA-Tool`（必需文件、根目录、发布标记、无退役 `updater\` 目录、无嵌套 zip），通过后再上传可运行目录为 workflow artifact（保留 30 天）。必需文件包含 `payload/bepinex/winhttp.dll`、`payload/bepinex/doorstop_config.ini`、`payload/bepinex/BepInEx/core/BepInEx.dll`、`payload/plugin/Loopstructor.AutoPlayer.Plugin.dll`、`payload/plugin/Loopstructor.AutoPlayer.Core.dll`、`payload/plugin/Loopstructor.AutoPlayer.Plugin.deps.json`；`payload/plugin` 下出现 `*.pdb` 或 `*.xml` 直接失败。
  6. 发布：已存在同名 Release 且不是 draft 时直接失败，不覆盖；已存在 draft 时删除重建；先上传除清单外的全部资产，最后上传清单，最后把 draft 发布为正式 Release。
- 版本号解析使用仓库 `scripts/common.ps1` 的规范化语义版本比较（忽略构建元数据，预发布序号按数值比较）。

### 流水线耗时与压缩参数（实测，2026-10-23）

- Release 整条流水线约 6–7 分钟（0.6.93：401 s）。主要步骤：Package 114 s、Electron smoke 48 s、Test 40 s、Build 35 s、安装 pnpm 33 s、增量基线解析 18 s、发布 14 s。
- 7-Zip 参数从 `-mpass=3`（单线程）改为 `-mpass=1 -mmt=on`：本机整包打包从 ~105 s 降到 ~63 s，整包体积增加约 1 MB（+0.5%）。`package.ps1` 与 `package-delta.ps1` 已同步。
- 增量包只压缩变更文件（约 2.7 MB），压缩参数对增量包耗时影响很小，但仍与整包保持一致。
- 小改动不用每次发版：多个改动攒批后一次发布，可省下每次约 6–7 分钟的流水线等待。


## 发布检查表

发布前：

- [ ] `Directory.Build.props`、`PluginInfo.cs`、`desktop/package.json`、`resources/unity-package/com.loopstructor.qa-editor-bridge/package.json` 版本一致。
- [ ] `docs/release.md` 的版本记录包含本次改动。
- [ ] 本地 `bootstrap.ps1`、`build.ps1`、`test.ps1` 全绿；必要时运行 `pnpm test:e2e`。
- [ ] 用 `scripts/run-autoplay-qa.ps1` 做一次隔离 QA 冒烟；在 Manager 中做一次 ResidentPlayer 启动、握手、开始/暂停/停止、存档备份。
- [ ] 检查 `game-errors.log` 没有新增非预期错误。

发布：

- [ ] `package.ps1 -Version <version>` 产物齐全，zip 内顶层目录与必需文件正确。
- [ ] 手动解压 zip 到空目录，双击根 exe 可用；再用旧版本验证一次更新。
- [ ] 提交版本改动并推送当前分支。
- [ ] 创建并推送 `v<version>` 标签触发 Release workflow。
- [ ] 在 Actions 中确认整包、增量包、清单上传成功，Release 为正式状态。
- [ ] 从上一版本实测一次增量更新与一次整包更新。

## 仓库与首次发布

- 远端：`https://github.com/yingyu4451/Loopstructor-2-QA-Tool`，主分支 `main`。
- 更新源默认读取 `yingyu4451/Loopstructor-2-QA-Tool`；可用环境变量 `LOOPSTRUCTOR_AUTOPLAYER_GITHUB_OWNER`、`LOOPSTRUCTOR_AUTOPLAYER_GITHUB_REPOSITORY` 覆盖。
- 无令牌时通过 `releases/latest` 网页重定向解析下载地址，不消耗匿名 API 配额；配置 `LOOPSTRUCTOR_AUTOPLAYER_GITHUB_TOKEN` 时只向 `api.github.com` 发送，不转发给 CDN。
- 仓库需要 Actions 写权限（`contents: write` 已写在 workflow 中）。
- 创建标签：

```powershell
git tag v0.6.160
git push origin v0.6.160
```

## 升级 BepInEx

1. 修改 `Directory.Build.props`：`BepInExRuntimeVersion`、`BepInExRuntimeArchiveName`、`BepInExRuntimeDownloadUrl`、`BepInExRuntimeSha256`。
2. 升级插件引用的 `BepInEx.Core` 包版本；如 API 变化，同步插件补丁代码。
3. 重新构建并跑完整测试。
4. 本地打包后用 `scripts/run-autoplay-qa.ps1` 启动一次隔离 QA，确认插件加载、`hello` 通过、QA 命令可执行；再用 Manager 走一次 ResidentPlayer 启动。
5. `payload\bepinex` 的内容来自固定 zip，运行时升级必须重新打包整包并递增产品版本；已安装旧运行时的游戏目录通过整包更新或重新安装插件更新。插件不读取、也不校验 BepInEx 运行时版本，兼容性只能靠打包与冒烟验证。

## 真实包验证基线

2026-10-18，Skyspine `1.419`，隔离 QA 模式：

- 插件 0.6.80 在 1.419 实机验证新增的 `cheat.clearFieldVehicles` / `cheat.clearBackpackVehicles`：开局防御部署后场上战车被正确识别为场上并整批删除；未激活战车归入背包删除；删除后 `queryVehicles` 返回 0，重复执行返回准确的空集合提示。
- 插件 0.6.78 加载、`hello` 握手与自动游玩启动正常；开局防御闭环、地图节点选择、轨神事件、波次战斗、关卡奖励领取与失败结算检测均在实机走通，无卡死、无未处理异常。
- 单局运行统计：`WavesStarted=3`、`WavesCompleted=2`；本局第 3 波被击破，由失败结算界面确认结束（`RunState=3`、`Outcome=3`），属玩法结果而非故障。
- 该版本地图节点会新增弹射点：无可用 `FreePoint_Attribute` 扩建道具时，轨道闭环门禁在连续 2 次对账失败后解除并告警，未接入站点保持原状。
- `Assembly-CSharp.dll` SHA-256：`cdf019572c315fbdd7343694aec7b8fcdbea1bbd3d5a3a1ff4289b0a6f54e150`。
- 本机无 AppID 3841840 授权，`SteamAPI_Init` 失败并打印日志，不影响隔离 QA 启动与游玩。

2026-07-29，Skyspine `1.385`，隔离 QA 模式：

- 普通模式与随机模式均正常开局、自动游玩并停止。
- 运行统计：`WavesStarted=2`、`WavesCompleted=1`（验证轮次短，非失败）。
- `Assembly-CSharp.dll` SHA-256：`962b9f69774d4ea20458877363bc33bc7f85cfa207baa1d775b0ea5677140f29`。
- `RandomMode_TurnTableManager.StopDecorateAnimation` 打印 `Animator.Play` 空引用，属游戏侧非致命日志。
- 本机无 AppID 3841840 授权，`SteamAPI_Init` 失败并打印日志，不影响隔离 QA 启动与游玩。

## 版本记录

### 0.6.173

- 在「游戏与插件」页的游戏语言卡片增加快捷键提示：游戏内 `Ctrl+A` 切上一种、`Ctrl+D` 切下一种。
- 测试：组件测试校验语言卡片显示 `Ctrl+A` / `Ctrl+D` 与对应方向提示。

### 0.6.172

- 修复使用游戏内 Ctrl+A / Ctrl+D 切换语言后，工具中的语言下拉框没有同步的问题：插件快照现在携带当前语言，Host 随状态轮询推送到工具，工具根据快照更新选中项；Player 与 Unity Editor Play Mode 均生效。
- 工具自身切换语言时也会立即更新快照状态，避免下拉框在后续状态轮询中回退。
- 测试：补充 Host 状态签名、Editor 状态解析与映射、桌面 store 快照同步及游戏页下拉框同步用例。

### 0.6.171

- 修复语言快捷键只在工具窗口生效的问题：现在游戏窗口聚焦时，游戏内按 `Ctrl+A` 切换到上一种语言、`Ctrl+D` 切换到下一种语言，Player 与 Unity Editor Play Mode 都生效。
- 游戏内语言快捷键独立于 F / F1 开发者快捷键，不需要开启作弊模式或 F / F1 开关；自动游玩运行或暂停期间不触发，文本输入框聚焦时让出按键，首尾不越界。
- 测试：新增游戏内快捷键契约测试，覆盖 Input System 的 A/D/Ctrl 键读取、文本输入框保护、语言循环边界以及 Player/Editor 轮询接线。仍然只修改 QA 工具，不修改游戏源码。

### 0.6.170

- 修复在工具中切换游戏语言后，已打开的商店界面部分文字仍停留在旧语言：购买货架卡片按当前语言重新加载名称和说明，出售页自有战车网格重新读取车辆名称。
- 复用商店现有的货架重绘与列表刷新入口，不重新抽取商品、不改变已售状态、折扣或价格，也不修改游戏源码。
- 测试：扩充语言刷新契约测试，覆盖商店与自有战车面板的反射目标及补刷调用顺序。

### 0.6.169

- 「游戏与插件」页的游戏语言新增快捷键：`Ctrl+A` 切换到上一种语言，`Ctrl+D` 切换到下一种语言；与滚轮共用切换排队逻辑，切换中可连续按键，首尾不越界。
- 快捷键仅在「游戏与插件」页生效，文本输入框或确认/输入弹窗打开时不会抢占按键。
- 测试：补充快捷键组件测试，覆盖上下切换、边界、非 Ctrl 组合键和文本输入框忽略。

### 0.6.168

- 「游戏与插件」页的游戏语言切换改为下拉框，每项显示「中文名 - 游戏内原名」；支持鼠标滚轮切换，快速滚轮时按顺序合并处理，并显示「切换中」状态。
- 修正波兰语的语言名称，使其与游戏内语言选项一致（`Język polski`）。
- 测试：补充下拉框选项名、滚轮切换、边界处理和连续滚轮排队用例；更新语言名称契约测试。

### 0.6.167

- 修复在工具中切换游戏语言后，已打开的领取奖励界面仍显示旧语言的战车名和「剩余奖励」说明：复用奖励面板的刷新入口按当前语言重建卡片和状态文字，并在待领取奖励仍存在时再触发，避免误结束领取会话。
- 修复已打开的 Global Upgrades / Adjutant Upgrades 界面标题已切换但升级行名称、等级、描述、价格和状态仍为旧语言：复用基地升级宿主的刷新入口，增量重绑当前列表并保留当前位置。
- 修复普通事件选项中的动态 `{0}` 名称仍为旧语言（如中文切英文后的道具名）：刷新前按当前语言重建选项的道具、遗物或战车名称参数，再刷新已选记录和选项文本。
- 测试：扩充语言刷新契约测试，固定领取奖励、基地升级、动态选项参数的反射目标，以及补刷调用顺序。仍然只修改 QA 工具，不修改游戏源码。

### 0.6.166

- 修复在工具中切换游戏语言后，已经打开的图鉴详情和普通事件界面对白、历史记录、选项仍停留在旧语言的问题。不修改游戏源码，全部在 QA 工具插件内通过运行时反射补刷，Player 与 Unity Editor Play Mode 共用。
- 切换语言前记录图鉴当前详情条目，切换后原位刷新标题、简介、属性与统计，保留选中项和滚动位置；图鉴中写死的敌人属性名改用敌人属性配置的本地化名称。
- 普通事件界面补刷事件标题、已显示的剧情片段与已选选项记录，同步更新选中项样式与后续历史重建所需的当前文本，并重新生成选项文本及布局。
- 测试：新增语言刷新契约测试，校验反射目标成员、切换前后调用顺序，以及 Editor Bridge 运行时包含同一补刷实现。

### 0.6.165

- 修复「生成敌人」页手动修改生成位置后被还原的问题：已同步的游戏内选点保留手改 X/Y/Z 坐标，刷新状态或切回页面不再回到游戏原始坐标；新增选点仍自动加入。
- 战车、附魔、消耗品、弹射点、遗物、敌人等所有搜索词在切换页面后保持。
- 选中的生成敌人、事件库与事件组在切换页面后保持，不再恢复默认选择。
- 取消生成怪物的 1.5 最小间距限制与「无法在所选区域内分散放置」报错；小半径或零半径时怪物可重叠生成，越界候选回退到生成中心。
- 修复「对象属性」页运行时 ID 为 0 的第一辆战车无法修改、删除或设置附魔的问题，正确传递战车 ID。
- 测试：补充页面重新进入后搜索词、生成敌人选择、事件组选择、手改坐标、重叠生成策略与战车 ID 0 用例。

### 0.6.164

- 新增游戏数据离线缓存：连接游戏或 Unity Editor 时自动把页面读取结果保存到本机；游戏关闭后工具显示「离线浏览 · 缓存数据」，战车、道具、遗物、对象属性、生成敌人、战斗状态、事件、主线流程与自动游玩配置等页面继续展示上次缓存，同时禁用所有写入操作。
- 连接建立后自动预热各页面的只读数据（目录、状态、战车、敌人、语言、事件、流程、自动游玩配置），即使没有逐个打开页面也会写入缓存。
- 缓存按来源（游戏构建或 Unity 工程）与构建哈希隔离；同一构建重复启动保留并更新条目，构建变化时清空旧条目。
- 测试：Host 缓存存取与构建切换用例，Manager 离线加载、缓存态只读与连接预热用例。

### 0.6.163

- 战车名称在工具里改为纯文本显示：游戏战车本地化名带 TMP 富文本（如 `猎犬 <size=85%>T-05</size>`），此前 Manager 会原样露出 `<size=85%>`。现在插件构建战车目录与战车状态名时统一去除 TMP 标签（含 `</size>`、`<color>`、`<br>`、`<sprite>` 等）并压缩空白；不改动游戏本地化资产，游戏内与 Unity Editor 共用同一实现。
- 测试：新增战车名富文本剥离用例，并锁定只有战车目录构建应用该清理。

### 0.6.162

- 修复「游戏内选点」必须连续点击、单击一次无效：在工具的「游戏内选点」和游戏窗口之间切换时，第一次点击用于激活游戏窗口；游戏的 Unity Input System 会丢掉窗口未聚焦时按下的左 Alt，导致这一帧虽已读到鼠标左键点击，左 Alt 却仍是 false。现在 Input System 没有报告左 Alt 时，回退读取 Windows 系统级按键状态（`GetAsyncKeyState`），按一次 Alt+左键即可选点。
- 0.6.161 的成员解析层级修复保持不变（`Mouse.current` / `Pointer.current` 同名歧义）。
- 测试：生成点捕获契约断言左 Alt 的 Input System 读取与系统级回退，并固定 `GetAsyncKeyState` 的 P/Invoke 入口。

### 0.6.161

- 修复 0.6.160「游戏内选点」仍无效的根因：`Mouse.current` 与基类 `Pointer.current` 同名，反射成员解析用 `Type.GetProperty(..., FlattenHierarchy)` 读取 `current` 时会抛 `AmbiguousMatchException`；`TryReadRawInput` 会把异常当成「没有按下」，因此左 Alt 能读、鼠标左键却永远为 false。反射解析改为从具体类型逐层向上、只取本层声明的无参属性，优先使用派生类成员；静态成员、实例成员、可写成员与单例解析保持一致，使用 `declaredOnly` 的逐层 `GetProperties` 枚举。
- 「点击场上弹射点直接删除」读取的 `escapeKey` / `leftButton` 同样经过该解析器，一起恢复。
- 测试：新增派生类隐藏基类同名静态/实例属性的回归用例，防止反射解析再次抛歧义异常。

### 0.6.160

- 修复生成敌人页「游戏内选点」失效：游戏 InputManager 的只读按键快照在 `PlayerInteractionInputLock`（教程演出/观察锁）、`PointerHitScope.HasModal`（模态面板）或本帧已消费（`hasUsed`）时一律返回默认值，左 Alt 永远读不到。现在左 Alt+左键点击直接读取 Unity Input System 的 `Keyboard.current.leftAltKey` / `Mouse.current.leftButton`；命中后仍调用 `UseInputOnly` 收回游戏输入，并保留鼠标世界坐标、UI 命中判断与地图边界校验。
- 「点击场上弹射点直接删除」的 Esc/左键同样改为直接读取设备（`escapeKey` / `leftButton`），不再被同一组输入门禁屏蔽。
- 生成位置标题行的长提示不再把「显示位置」开关挤成竖排（右侧操作区不收缩、提示可换行）。
- 测试：新增生成点捕获读取原始设备的 IL 契约，并更新点击删除的输入契约。

### 0.6.159

- 修复生成敌人页左侧敌人目录为空：游戏 1.493 大改 `AI_ID`（如 `ShootingMonster` → `GunbellyFly`）并新增 108–135 后，旧的 21 个硬编码枚举名全部解析失败。目录改为读取 `AIInformationDataSO.enemyInformationData` 的显示信息，并并入当前模式 `EnemyLevelCfg.enemyDataBase` / `enemyDataBase_adaption` 中配置的敌人；两者都为空时退回 `SO_EnemyCfg.datas` 中可安全生成的敌人。只保留能解析到敌人预制体的编号，名称与图标仍取游戏配置。
- 导航入口「生成」改名为「生成敌人」；页面标题、获取按钮与搜索文案同步改成「生成敌人 / 搜索敌人 / 从左侧选择敌人」。
- 测试：敌人目录契约改为断言读取游戏数据而非硬编码名单；桌面端生成页用例与 E2E 路由名同步更新。

### 0.6.158

- 适配 1.493 的统一站点/贴膜身份：站点与站点贴膜改走 `StationItemId`（`FromKey`），`Station*` 英文特殊站点重新归入「弹射点」并可在该页直接获取；战车贴膜与弹射点贴膜保持可从「消耗品」获取。
- 道具目录改为「枚举值 ∪ 当前道具表模板键」并只保留确有可发放模板的编号：通用模板 `SpecialCatapult`/`CatapultFilm` 与 `EnergyPoint` 等无模板编号不再出现在目录（此前点击获取只会失败并给出含糊提示）。
- 模板与显示数据跟随游戏 `ForItem` 读取，旧道具经 `LegacyStationItems` 兼容库也能正常解析；获取消耗品/弹射点前先校验模板，缺失时返回明确失败原因。
- 消耗品获取容量优先读取游戏的 `CurrentSlotLimit`（正式对局投影容量与加成），界面去掉过时的「单种最多持有 5 个」拦截与文案，由游戏背包格容量决定能否继续获取。
- 测试：新增 IL 契约与桌面用例覆盖统一身份分类、模板过滤与不再限制 5 个。

### 0.6.157

- 修复正常连接即污染证据：快捷键开关与获取池模式不再算作游戏写入；未接管速度时交还游戏速度（`followGame`）不写作弊标记，只有真正改变游戏状态的写入才写入作弊标记。Host 仅在命令成功回执后记为已应用，失败或自动游玩拒绝时按节流重试；场景切换（含同名场景重载）、作弊重开或重连后重新下发常驻作弊项、游戏速度、快捷键、获取池、奖励箱旁路与受击闪白。断开连接时界面同步清除实时作弊状态。
- 修复 0.6.156 流程强制事件组：按组来源（事件库 / 流程配置）正确设置事件快照的 `flowOverride`，并兼容旧构建的 `m_entry` 字段；「触发事件组」在流程组解析失败或状态异常时清理事件流程、销毁临时对象、恢复节点快照与 UI 锁，不再留下卡死流程。含内部战斗的流程组仍通过地图事件节点上的「触发事件组」开启，「直接触发」继续拒绝含内部战斗的组。
- 修复愿望单胜利/失败分支的副作用：改走游戏 `ShowResult` 纯展示并接管返回按钮，只关闭预览、不写结算文件、不自动上传、不占用正式结算的上传机会；缺少安全预览入口时提示并拒绝，不再回退到生产结算入口。
- 读档事务新增写前日志与启动自动恢复：事务在目录替换途中被终止时，下次启动自动还原回滚目录或清理残留 staging，不在存档目录缺失的中间态留下数据丢失风险。自动备份的内容指纹增加 15 秒文件哈希缓存（复制前后与步骤/来源变化时强制重算），内容探测间隔放宽到 3 秒，保留清理与计数刷新按 30 秒节流，不再每 850ms 枚举备份根。
- Host 轮询改为关键状态变化立即推送、仅帧率/时间线等易变数据最多每 2 秒刷新一次；游戏退出、插件未启用或目录消失时立即清理连接/作弊状态并推送界面；Editor 编译或域重载期间保留选择并在心跳恢复后自动重连，不再 10 秒后清空目标。
- 自动游玩写后对账：开局弹射点确认 Pending 时拒绝开始/暂停/停止并保持只读对账；防线扩建画轨 Pending 走结构写 guard 对账、不重复画轨，无法确定结果时要求重启进程；修复背包/弹射点查询失败计数未清零；Paused 状态拒绝新的开始命令。
- 兼容性与性能：指纹或运行时契约未通过时不再安装奖励箱旁路、受击闪白、车辆升级诊断等补丁，也不在 Tick 中执行每秒探测，仅保留只读状态上报。插件缓存类型与反射成员，HUD 进度和旧存档扫描按 TTL 复用，不再每秒全程序集扫描或递归扫旧档；地图跳转纯刷新限频 10Hz 并缓存节点属性；敌人叠加关闭时跳过 OnGUI 与每帧清空；消除每帧场景名读取分配；隔离 QA 状态文件按有意义变化写入（帧统计最长 20 秒一次）。
- Unity Editor Bridge：`Assembly-CSharp.dll` 哈希按路径、长度、最后写入时间缓存，心跳复用进程 ID 与可执行文件路径；`EditorRunStatusReader` 状态读取增加 2 秒缓存并缓存反射句柄，降低 Editor / Play Mode 主线程卡顿。
- 工具容错与界面：`settings.json` 单个字段类型或枚举非法时只回退该字段并保留其余设置（JSON 语法损坏仍隔离原文件）；更新失败后更新窗口自动重新拉起原安装的 Manager；Editor 关闭作弊同步取消遗物批处理；修复对象页怪物空态误用战车筛选文案、生成位置输入 300ms 防抖、自动游玩期间禁用获取池切换并显示原因。
- 测试：.NET 896、desktop vitest 95、node:test 14、Playwright E2E 4 项通过；Release 构建 0 警告。

### 0.6.156

- 事件页同步当前流程的强制事件组：读取 `SO_PlayerFlowCfg.eventGroups` 并追加到当前事件组列表，显示/可直接触发开场的「发现受困的X副官」等救援事件；组资产名为英文时使用组内首个事件的中文标题，避免出现 `LinkRescueGroup_Test` 这类内部名。
- 触发事件组时同样会查流程事件组，不再只查事件库 `groups`；事件库原有组与显示保持不变。
- 主线流程测试补齐第 3 局丢失的抛射副官营救链检查：抛射营救战前事件 → 发现受困的抛射副官 → 战后营救事件组，含战败不解锁与营救前不提前结束整层。
- 测试：.NET 799、desktop vitest 86、node:test 10；Release 构建 0 警告；Electron 路由 smoke 通过。

### 0.6.155

- 修正事件中文名的显示范围：只有「事件组」下拉框显示中文事件组名——收起时显示中文名，展开时选项显示「中文名（枚举名）」；事件库下拉框和下方事件卡片恢复原显示，不再显示中文事件库名或隐藏事件枚举 ID。
- 插件 `cheat.queryRunEvents` 只为事件组返回 `name`（事件组配置资产名去掉 `SO_` 前缀及「事件组/组」后缀），事件库不附加 `name`。
- 测试：.NET 798、desktop vitest 86、node:test 10；Release 构建 0 警告。

### 0.6.154

- 修复 `0.6.153` 的 Release 工作流在 Electron E2E 步骤失败的问题：测试在切换“跟随系统 DPI”后立即读取 `webContents.getZoomFactor()`，此时保存/缩放 IPC 尚未完成，仍读到上一次的 1.25；改为轮询确认 1.25 与 1 都已生效，移除固定等待。
- 包含 `0.6.153` 的事件库/事件组中文名显示、下拉框中文名（枚举名）显示与滚轮切换，以及事件触发诊断文档。
- `0.6.153` 发布标签保持不变（未覆盖移动）；本版本接替发布。
- 测试：.NET 798、desktop vitest 86、node:test 10；完整 Electron Playwright E2E 4 项通过；Release 构建 0 警告。

### 0.6.153

- 事件页默认显示中文名：事件库、事件组的下拉框收起时以及下方事件卡片只显示中文名；展开下拉框时选项才显示「中文名（枚举名）」，并保留当前层、已达上限等状态。
- 插件 `cheat.queryRunEvents` 为事件库/事件组补充 `name`（读取配置资产名，事件组去掉 `SO_` 前缀和「事件组/组」后缀，事件库去掉 `SO_` 前缀）；个别无中文名的测试配置回退枚举名。
- 事件下拉框保留滚轮切换；展开时显示完整选项名，关闭后恢复中文名显示。
- 测试：.NET 798、desktop vitest 86、node:test 10；Release 构建 0 警告。

### 0.6.152

- 事件页的「事件库」和「事件组」下拉框支持鼠标滚轮逐项切换；切换事件库会按现有联动重置到有效事件组。
- 滚轮只在悬停到已启用且含多个选项的下拉框时生效，并阻止页面跟着滚动；到达首尾选项时停在边界，不循环、不带动页面。单选项或禁用下拉框保持页面正常滚动。
- 测试：.NET 797、desktop vitest 85、node:test 10；Release 构建 0 警告。

### 0.6.151

- 修复删除场上弹射点（尤其是带虚拟连线提示的能量弹射点/始发站点）后 Unity 报 `Can't set the parent of the GameObject 'Catapult_InteractionTip_VirtualLinkTip...' while activating or deactivating the parent GameObject` 的问题。
- 删除前先停用站点组件，让 `CommonCatapult.OnValidDisable` 在父物体仍激活时安全归还虚拟连线/悬停提示到 `UIAssetPool`，随后再调用游戏自己的 `DestroyStation`，不绕过其线路、Buff、位置与存档清理。
- 测试：.NET 797、desktop vitest 83、node:test 10；Release 构建 0 警告。

### 0.6.150

- 对象属性页新增「召唤物属性」分组：读取战车 `AttackSender` 中召唤生成行为（`BasicAgentCreatorBehaviour`，含无人机 `UAV_D01`–`D06`）自己的 `parameters` 字典，把召唤物的伤害、弹射次数、攻击次数、目标数、持续时间等数值单独列出，不再与战车自身黑板混淆。
- 修改召唤物属性时按行为实例写入其参数，并同步更新场上由该行为直接召唤的召唤物黑板；因此对已存在的召唤物立即生效，后续生成也使用新值。仍只修改运行时实例，不写游戏配置资产。
- 对象属性页按「战车属性 / 召唤物属性」分组显示属性下拉框；旧版游戏没有对应接口时自动跳过。
- 测试：.NET 796、desktop vitest 83、node:test 10；Release 构建 0 警告。

### 0.6.149

- 修复最新游戏源码更新后「不领奖励也能选关开战」失效：新版 `RoomMapChoosePanel.SetPendingRewards` 会在待领奖励时收起整批选关候选，原来只解除 `SetRewardChoiceBlocked` 输入锁已不足以显示选项。
- 奖励箱补丁现在同时屏蔽待领奖励导致的收起状态，开启时立即展开选关候选；仍然不领取、不清空奖励账本，也不放开待展示战斗事件；旧版游戏没有该接口时自动跳过。
- 测试：.NET 794、desktop vitest 82、node:test 10；Release 构建 0 警告。

### 0.6.148

- 对象属性页的战车与怪物列表改为显示游戏真实图标（Host 内联的 `iconDataUrl` / `iconBase64`），缺失时保留原类型图标。
- 对象属性页修改属性、设置附魔、删除对象后刷新列表时保留当前选中项和右侧编辑面板，并按最新数据回填属性值与附魔。
- 对象属性页的战车列表新增位置（全部 / 场上 / 背包）、羁绊、等级筛选；`cheat.queryVehicles` 额外返回 `initialFetters`、`familyKey`、`typeKey`、`isBackpack`，旧数据缺字段时由界面按目录或激活状态回退识别。
- 测试：.NET 794、desktop vitest 82、node:test 10；Release 构建 0 警告。

### 0.6.147

- 「打开愿望单」新增「仅打开 / 胜利 / 失败」分支切换：仅打开时关闭按钮只收起面板；选择胜利或失败后，关闭愿望单会继续展示对应结算预览。`cheat.openWishPanel` 新增可选 `outcome` 参数（`win` / `lose`，省略或 `none` 仅打开），Player 与 Unity Editor Play Mode 共用，不写入愿望单已展示标记。
- 流程对局进行中时，结算预览的返回按钮只关闭预览面板，不改动当前对局；真实流程结算等待确认时调用流程结算入口。
- 测试：.NET 794、desktop vitest 79、node:test 10；Release 构建 0 警告。

### 0.6.146

- 按最新游戏源码与飞书思维笔记更新「流程测试 → 主线流程」清单：主菜单选项默认隐藏、长按 Q 3 秒显示，正式默认勾选，完成档与自动重置默认不勾选；Demo 主入口改为 `demo-v2`，完成档使用独立 `CompletedFlow/PlayerFlow/slot_*` 目录。
- 对齐流程实现：首波胜利先发金币并只生成新站点，新站点接轨后才生成两个战车箱；正式普通层每层 +5 源液；`preview_second` 入段保底 10、选关 1→2 与炮弹副官 1→2 各 5 源液、选关 2→3 为 100 源液；`preview_projectile_join` 入段保底 20、遗物候选升级 20 源液，无尽/排行榜改为该段指定对局结算时解锁。
- 副官自动核对改用最新 `Character_*` 存档 id 并保留旧档 `character_N` 兼容：`Character_Vera`（连锁）、`Character_Rayne`（抛射）、`Character_Luca`（穿透）、`Character_Greta`（导弹）、`Character_Elaina`（无人机）、`Character_Otto`（冲击波，未接入）。
- 最新正式模式实际为 6 名副官（炮弹、连锁、抛射、穿透、导弹、无人机）、12 项全局升级；冲击波（`Character_Otto` / `preview_shockwave_join`）、近战副官、「开局 BUFF / 基础升级」与真实排行榜展示仍为阻塞项。原 `shockwave_*` 命名升级与行前宝箱归属无人机 `Character_Elaina`。
- 测试：.NET 784、desktop vitest 77、node:test 10；Release 构建 0 警告。

### 0.6.145

- 新增「打开愿望单」按钮：连接 Player 或 Unity Editor Play Mode 后，在「游戏与插件」页的启动行直接打开结算前的游戏内 WishPanel。工具打开时给 Close 绑定空结算回调，关闭面板不会继续结算，也不写入作弊标记。
- 新增 `cheat.openWishPanel`：通过 `UIManager.OpenUI("WishPanel")` 创建面板，已存在的实例直接 `OpenSelf`；UIManager 异步创建时由 Tick 等待完成并补绑关闭回调。面板已由游戏真实结算打开时保留原结算回调，不覆盖。
- 自动游玩运行或暂停期间禁止打开愿望单面板，避免全屏 UI 打断自动流程。
- 测试：.NET 784、desktop vitest 74、node:test 10；Release 构建 0 警告。

### 0.6.144

- 新增「游戏语言」卡片：连接后按游戏配置列出已启用的语言，点击即调用游戏官方 `GuiSettingSaveHandler.ChangeLanguage` 切换并写入游戏设置；Player 与 Unity Editor Play Mode 共用同一运行时桥接。
- 新增 `cheat.queryGameLanguages` / `cheat.setGameLanguage`：查询返回当前语言与启用列表，切换前校验语言枚举和启用配置，并在写入后回读 `SettingInfo.language` 确认生效。
- 语言切换属于显示设置，不写入作弊标记；自动游玩运行或暂停期间禁止切换，避免中途刷新 UI。切换失败时保留原语言并提示原因。
- 测试：.NET 777、desktop vitest 71、node:test 10；Release 构建 0 警告。

### 0.6.143

- 修复本地构建包（游戏目录不在 `steamapps` 下）无法从 Manager 启动的问题：0.6.140 改用 `steam.exe -applaunch` 拉起 Steam 库内的游戏后，`GameLauncher.Launch` 只保留了“是否走 Steam”的布尔值，非 Steam 目录拿到的是空 `ProcessStartInfo`，`Process.Start` 直接抛 `Cannot start process because a file name has not been provided.`，界面提示「无法启动游戏」。本地构建包、`Game Build` 目录与隔离 QA 启动全部受影响。
- 启动方式改由 `GameLauncher.CreateLaunchStartInfo` 统一决定：Steam 库内的玩家模式仍走 `steam.exe -applaunch`，其余情况回退到直接启动所选 exe（保留 `-logFile`、`SteamAppId`/`SteamGameId` 与激活环境变量）；`TryCreateSteamStartInfo` 改为返回可空对象，不再用空 out 参数把“不适用”当成“可直接使用”。
- 新增回归测试：本地构建包必须直接启动所选 exe，Steam 库内仍交给 Steam。实测 1.481 Beta 本地包安装插件后可从 Manager 正常启动并建立控制通道。
- 测试：.NET 773、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.142

- 修复安装/更新 Editor 桥接后 Unity 控制台反复出现的 Burst 报错：`Failed to find entry-points ... Error while hashing assembly ... 0Harmony.dll ... BadImageFormatException`。根因是游戏工程自带的 `0Harmony.dll` 元数据无效（Burst 读取类型引用时越界），而桥接程序集引用了它。
- 安装/更新 Editor 桥接时自动把 `Loopstructor.QA.EditorBridge`、`Loopstructor.AutoPlayer.EditorBridge.Runtime` 合并进 `ProjectSettings/Burst_DisableAssembliesForEditorCompilation.json`，让 Burst 跳过这两个 Editor-only 程序集；卸载时只移除本工具写入的条目，保留工程原有排除项。
- 另外两条 `The same field name is serialized multiple times ...`（`RewardUIPanel.m_contentHidden`、`UAVBullet.m_effectCreator`）是游戏脚本自身的重复序列化字段警告，与桥接无关，本工具不改动游戏代码。
- 测试：.NET 771、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.141

- 修复「不领奖励也能选关开战」在流程引导第二波触发的游戏异常：奖励箱门禁 transpiler 不再应用到 `StartWaveButton.ClickFlowGuidedWaveCore`，保留游戏自己的“第二波必须提供同节点独立且已解析战斗数据”校验；普通选关/开战和提交入口仍可跳过奖励箱。
- 该异常是插件绕过奖励门禁后进入游戏未防御的引导状态导致的；关闭该开关也可以规避。流程引导第二波现在必须先走游戏正常选关/领奖状态，不再由插件强行开始。
- 测试：.NET 770、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.140

- 修复 Steam 功能丢失的根因：玩家模式下 Manager 先直接启动 exe，Steam Overlay 未注入；且游戏内 `SteamManager` 仍按硬编码完整版 AppID 初始化，Demo 可能被 `RestartAppIfNecessary` 换回完整版。玩家模式启动 Steam 库中的游戏时改用 `steam.exe -applaunch <AppID>`，并等待所选游戏进程；隔离 QA 仍直接启动。
- 插件新增 `SteamSelectedAppIdPatch`：在 `SteamManager.EnsureInitialized` / `Awake` 前用所选构建的 AppID（env、启动参数或 `steam_appid.txt`）覆盖游戏硬编码的完整版 AppID；Manager 通过 `-loopstructor-qa-steam-appid` 传递所选值。
- 愿望单兜底改为所有模式安装，并新增直接启动标记；仅 Manager 直接启动或 Steam Overlay 不可用时用默认浏览器打开商店页，Steam 正常启动仍用原生 Overlay。
- 测试：.NET 770、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.139

- 修复 Manager 直接启动后 Steam Overlay 不注入、游戏内「加入愿望单」按钮点击无响应的问题：插件对 `URLController.OpenSteamWishListByOverlay` 加前缀，仅在 Manager 直接启动且 Steam 模式下改用默认浏览器打开愿望单；通过 Steam 启动时仍使用原生 Overlay。
- 保留 `RestartAppIfNecessary` 隔离，不把 Demo 启动替换成完整版；愿望单兜底只在 `LOOPSTRUCTOR...ENABLED=1` 的直接启动会话生效。
- 测试：.NET 766、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.138

- 修复从 Manager 启动 Steam Demo 时被替换成 `Metro TD`（完整版）的问题：启动环境不再固定写完整版 AppID `3841840`，而是按所选安装的 `steamapps/appmanifest_*.acf`（`installdir` 匹配）或 `steam_appid.txt` 解析实际 AppID。当前支持完整版 `3841840`、Demo `3841850`、Playtest `3841860`；`launch.json` 记录实际值。
- 校验不再把 Demo/Playtest AppID 当作错误；Steam 清单与 `steam_appid.txt` 不一致时按所选安装的 Steam 清单为准并给出警告。
- 测试：.NET 764、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.137

- 按最新游戏测试文档补齐主线流程清单：主菜单正式/Demo 双流程、自动重置/继续/档位隔离、首次正常结算回基地、选关与角色 1→2 免费/选关 2→3 另收 20 源液、普通层 +1 源液恢复点、营救战前→战斗→战后→正常结算、7 名副官/7 个槽位、大于 2 MiB 的合法流程档，以及基地/教学/自由战场的挂起/撤离恢复。
- 近战副官与文档「基础升级」仍未接入（`character_8` / `preview_melee_join` 不存在），清单明确标记为阻塞，不把当前 7 名副官误判成失败。
- 测试：.NET 761、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.136

- 修复「生成属性」把移动速度填 0 或负数后怪物仍会移动：正式怪物在 `BasicAIDataSO.minMoveSpeed` 上有移动下限（多数为 0.1，传送自爆怪为 0.5），只改黑板 `moveSpeed` 会被 `Mathf.Max` 抬高。生成时给该怪物换一份 `minMoveSpeed = 0` 的运行时副本，速度 ≤ 0 时再启用外部移动接管，彻底停住。
- 「生成位置」新增「显示位置」开关：在游戏画面里标出所有生成位置（手工坐标 + 游戏内选点），切到别的页面或关闭开关时自动隐藏。
- 新增 `cheat.setSpawnPointOverlay`（只读观察类），Player 插件与 Editor Play Mode 通用。
- 测试：.NET 761、desktop vitest 68、node:test 10；Release 构建 0 警告。

### 0.6.135

- 生成属性改为「生成属性」浮动面板：最大生命、移动速度、攻击力、攻击范围，不占生成页卡片高度，980×680 与 125% 缩放下不再溢出。（0.6.134 的生成属性初版因该溢出未发布，由本版取代。）
- 「生成」页新增生成属性：最大生命、移动速度、攻击力、攻击范围，留空沿用默认；生成时立即写入怪物运行时属性，最大生命会同步把当前生命补满，移动速度填 0 即可让怪物生成后原地不动。
- 新增 `cheat.spawnEnemy` 的 `attributeOverrides` 参数（只接受 `BattleMemoryEnum` 白名单属性）；某个属性在该怪物上不存在时不影响生成，结果里会列出未生效项。
- 生成属性与自定义等级、数量、散布半径、位置一样跨页面保留。
- 测试：.NET 758、desktop vitest 67、node:test 10；Release 构建 0 警告。

### 0.6.133

- 「生成」页不再默认带一个 0/0/0 生成位置：初始没有位置行，点「添加位置」后坐标留空，只有三个坐标都填全（或游戏内选点）才计入生成位置，未填完的行不会发给游戏。
- 召唤怪物时同步打开游戏内战斗状态（`BattleManager.CanBattle`），并把怪物运行时改成可交战（`NeedToBattle`、碰撞器、受击组件的无视/无敌标记）；此前在非波次/调整状态后召唤，战车武器会直接跳过攻击。
- 「生成」页的自定义等级、数量、散布半径与生成位置改为跨页面切换保留；切到别的页再回来不再把自定义等级重置为 1。
- 测试：.NET 757、desktop vitest 66、node:test 10；Release 构建 0 警告。

### 0.6.132

- 「生成」页怪物目录改为游戏内实际出场的 21 种怪物（按 `AI_ID` 白名单），不再把 `SO_EnemyCfg.datas` 里的旧怪、孵化物和调试单位混进来；Crawler、SmallFog、SkullGiantTree、CoinCarrier、TeleportExplode 与 3 个 Boss 现在都会出现。
- 放开 Boss、`NeedToBattle` / `colliderOn` 关闭以及带无敌/不可攻击受击组件的正式怪物生成；只保留预制体结构完整性检查，名单内的 3 个 Boss 可直接生成。
- 测试：.NET 756、desktop vitest 63、node:test 10；Release 构建 0 警告。

### 0.6.131

- 「战车」页目录改为每行固定两辆（原先按宽度自适应，常见宽度下会排三辆），卡片加宽后羁绊图标与星级按钮不再挤在一起；无匹配结果时提示占满整行。
- 测试：.NET 752、desktop vitest 63、node:test 10；Release 构建 0 警告。

### 0.6.130

- 修复「游戏配置池」遗漏穿透车/无人机等家族的问题：战车池改为优先读取当前局真实奖励池（`RewardManager.AllRazorRewards` 的 `vehicleType` 并集 + `CurrentRoomMapTagData.CurrentVehicle`），再回退奖励配置的 Tag 映射；目录版本升到 10。
- 「战斗」页新增「游戏速度」卡片：0.05–20 倍（预设 0.5/1/2/3/5），直接覆盖 `TimeControl.TimeSpeed`，支持「跟随游戏」还原。
- 新增 `cheat.setTimeSpeed`，Player 插件与 Editor Play Mode 通用；设置保存到 `ManagerSettings`，连接/重连后由 Host 自动下发；关闭作弊或连接中断时插件还原接管前的速度。
- 测试：.NET 752、desktop vitest 63、node:test 10；Release 构建 0 警告。

### 0.6.129

- 「战斗」页「敌人信息」新增受击闪白时长滑杆，范围 0.05–5 秒；只替换 `AISpineMaterialHandler.PlayHit` 的 0.5 秒表现 Tween，不影响伤害或死亡逻辑。
- 新增 `cheat.setEnemyHitFlashSeconds`，Player 插件与 Editor Play Mode 通用；属于只读表现调整，自动游玩期间仍可修改。设置保存到 `ManagerSettings`，连接/重连后由 Host 自动下发。
- 测试：.NET 751、desktop vitest 61、node:test 10；Release 构建 0 警告。

### 0.6.128

- 「战车」页每个星级按钮支持**双击直接获取**该星级：沿用当前数量输入，并把已选附魔一并附加；单击仍然只选择形态，不发送命令。
- 测试：.NET 747、desktop vitest 59、node:test 10；Release 构建 0 警告。

### 0.6.127

- 修复「不领奖励也能选关开战」只放开选关、开战仍被奖励箱拦截的问题：开关开启时，跳过 `StartWaveButton.ClickEvent`、`StartWaveButton.ClickFlowGuidedWaveCore` 和 `WaveProgressController.CommitPreparedWave` 中对 `HasPendingLevelRewards` 的检查；`HasPendingBattleEvent` 仍保留，奖励不领取、不清空。
- 测试：.NET 747、desktop vitest 58、node:test 10；Release 构建 0 警告。

### 0.6.126

- 「战车」页在「获取战车」旁新增「获取全部星级」：按当前选中战车所属 family 枚举全部等级（L1–L4，以游戏枚举为准），每个星级各获取 1 辆；沿用当前已选附魔，数量输入只影响「获取战车」。
- 新增 `cheat.grantVehicleAllLevels`，复用现有 `cheat.grantVehicle` 的生成与附魔入口；Player 与 Editor Play Mode 都可用，属于写入类命令，自动游玩期间不可用。
- 测试：.NET 746、desktop vitest 58、node:test 10；Release 构建 0 警告。

### 0.6.125

- 移除「不领奖励也能选关」旁边重复的「等待连接」状态和持久保存说明：连接/插件状态统一看顶栏，开关本身持久保存，鼠标悬停说明每关生效。
- 测试：.NET 742、desktop vitest 56、node:test 10；Release 构建 0 警告。

### 0.6.124

- 「战斗」页的奖励箱选关改为持久开关「不领奖励也能选关」：打开后每关的未领取奖励箱都不再阻止选关；设置保存到 ManagerSettings，连接、重连或保存设置后由 Host 自动下发。关闭开关后恢复门禁，不领取、不清空奖励箱。
- 插件与 Editor 的 `cheat.skipRewardChests` 改为带 `enabled` 的持久状态；`AutoPlayerStatus` 新增 `rewardChestBypassEnabled`，Host 在连接和轮询时同步；关闭作弊模式时自动复位。
- 测试：.NET 742、desktop vitest 56、node:test 10；Release 构建 0 警告。

### 0.6.123

- 「战斗」页新增「不领奖励，开放选关」：完成关卡后场上有未领取奖励箱时，点击后 30 秒内可直接打开地图/选择下一关。该操作只临时解除选关门禁，不领取、不清空奖励箱；30 秒后门禁自动恢复。
- 插件与 Editor Bridge 新增 `cheat.skipRewardChests`：通过 Harmony prefix 在 `RoomMapChoosePanel` / `MultiFunBtn.SetRewardChoiceBlocked` 写入前临时改为 `false`，不领取、不清空奖励；属于写入类命令，自动游玩期间不可用，关闭作弊模式时自动复位。
- 测试：.NET 741、desktop vitest 55、node:test 10；Release 构建 0 警告。

### 0.6.122

- 流程测试对照最新正式预览流程补全：副官加入改用稳定角色 id 核对（`character_2`/`Character_Vera`、`character_3`/`Character_Greta`/`Character_Elaina`、`character_4`–`character_7`），三个流程门槛升级改为精确存档键（`character_1_node_choices`、`character_1_vehicle_candidates`、`character_1_relic_candidates`），并新增「门槛未满足时不能进入下一段」检查。
- 每个流程阶段补充当前实现段：`preview_first` → `preview_second` → `preview_link_join` → `preview_projectile_join` → `preview_pierce_join` → `preview_missile_join` → `preview_drone_join` → `preview_shockwave_join`；同时标注无尽/排行榜在抛射段出发时提前解锁、冲击波新增升级、`character_8`/近战副官与「基础升级」未接入。
- 新增营救战前/救援/战后事件组顺序检查、无尽/排行榜解锁对白检查、出发宝箱与文档「基础升级」对齐检查；流程测试验收点 76 → 88。
- 测试：.NET 735、desktop vitest 52、node:test 10；Release 构建 0 警告。

### 0.6.121

- 侧边栏新增「流程测试」分类，首项「主线流程」按飞书思维笔记《玩个Gui2:天脊之下流程整理》拆成 17 个阶段，覆盖开局/教程、首轮两种失败分支、九局副官解锁、无尽与排行榜。
- 流程测试支持只读当前流程存档自动核对：教程死亡、副官解锁、角色等级、设施升级、源液、最高完成层、无尽/排行榜解锁与介绍状态，并显示当前流程段。Host 新增 `flow.readProgress`，路径只取自已校验的运行状态。
- 验收状态与备注保存在本机，可一键导出 Markdown 报告；存档无法自动证明的文案、播片和交互仍由人工确认。
- 测试：.NET 735、desktop vitest 51、node:test 10；Release 构建 0 警告。

### 0.6.120

- 诊断再补一层：除组件替换入口外，同时记录 `VehicleManager.TryUpgradeEventVehicle` 的调用结果与当下的 `CanUpgradeEventVehicle`，避免「失败发生在替换之前」时日志空白。
- 配合 0.6.119 的 5/6 参兼容，现在无论失败在资格检查还是组件替换，日志都会有一行明确记录。
- 测试：.NET 728、desktop vitest 45、node:test 10；Release 构建 0 警告。

### 0.6.119

- 修复 0.6.118 诊断日志不生成：1.460 的 `TryReplaceVehicleComponentWithSnapshot` 比 1.449 多一个 `verifyEventUpgrade` 参数（6 参），按 5 参找不到方法，补丁静默未安装。现在 5/6 参都识别，安装失败也会写一行日志，不再无声失败。
- 复现一次灰市升级失败后，`%LOCALAPPDATA%\LoopstructorAutoPlayer\logs\vehicle-swap-diagnostic.log` 会记录替换入口、组件卸载/重装异常与羁绊列表。
- 测试：.NET 728、desktop vitest 45、node:test 10；Release 构建 0 警告。

### 0.6.118

- 灰市升级「只有带加速羁绊的战车报错」的定位补丁：`TryReplaceVehicleComponentWithSnapshot` 内部 `catch {}` 吞掉了组件卸载/重装异常。新增只读诊断补丁，挂 `BasicVehicleComponent.OnInit`、`VehicleController.RemoveBasicRazorComponent` 的 finalizer 与替换入口的 prefix/postfix，把异常堆栈、车辆类型/等级/ID、升级前后羁绊列表写入 `%LOCALAPPDATA%\LoopstructorAutoPlayer\logs\vehicle-swap-diagnostic.log`；只记录，不改变游戏行为。
- 复现一次灰市升级失败后，日志会直接指出是卸载旧组件还是重装新组件时抛的异常、当时在应用哪组羁绊。
- 测试：.NET 728、desktop vitest 45、node:test 10；Release 构建 0 警告。

### 0.6.117

- 修复「直接触发」在 Editor 下报「当前游戏版本缺少地图节点类型」：`LevelNodeEnum` 在游戏程序集里是全局命名空间（`LevelNodeEnum`，不在 `MetroTD.RoomSystem` 下），按拼好的全名找不到类型。现在改为从 `LevelNodeData.levelNodeEnum` 字段的声明类型解析，跨版本更稳。
- 同一处修复：地图冻结用的 `DefaultUIInteraction` 不再按名字猜，而是从事件流程的 `m_uiLock` 字段类型取，避免 Editor / Player 程序集布局不同导致解冻失效。
- 测试：新增契约断言，禁止再按 `MetroTD.RoomSystem.LevelNodeEnum` / `MetroTD.Tutorial.DefaultUIInteraction` 拼名字；.NET 727、desktop vitest 45、node:test 10；Release 构建 0 警告。

### 0.6.116

- 「直接触发」改为真正的任意节点触发：不再自动挑事件节点，而是在当前对局里用沙盒流程直接开启事件组，不需要地图节点、也不消耗当前节点；事件结束后不会改变当前波次、奖励或地图进度。
- 沙盒通过 Harmony 补丁屏蔽事件的波次/奖励/节点收尾与事件组次数记录（Player 与 Editor 共用同一份运行时），补丁安装失败时直接触发会明确报错，不影响其它功能。
- 含内部战斗选项的事件组不能沙盒触发（没有真实节点无法开战），按钮会禁用并提示改用「触发事件组」；「触发事件组」仍只认手动选中的新版事件节点。
- 测试：.NET 727、desktop vitest 45、node:test 10；Release 构建 0 警告。

### 0.6.115

- 「事件」页新增「直接触发」：自动从当前层可选节点里挑一个新版事件节点并替你选中，再按选中的事件组开启，不用先在地图上点节点；原来的「触发事件组」仍只使用你手动选中的节点。
- 触发命令 `cheat.triggerRunEvent` 新增 `direct` 参数；查询命令回报 `direct.available/position`，页面据此启用按钮并提示将自动选中的节点位置。当前层没有可用事件节点时明确返回 `EVENT_DIRECT_NODE_UNAVAILABLE`。
- 测试：.NET 727、desktop vitest 45、node:test 10；Release 构建 0 警告。

### 0.6.114

- 修复「在 Unity Editor Play Mode 里玩，自动备份一直停在旧日期」：自动备份服务需要「存档根 + 当前章 + 当前关卡」，此前只有 Player 插件上报这三项，Editor 连接从不报，备份服务每次都在门槛处跳过。现在 Editor Bridge 在 `/api/status` 里回报 Play Mode 的存档根（PlayerFlow 与旧存档目录按写入时间择新）和游戏底部面板的「章-关」，Host 每次轮询写入运行状态，Editor 下也会自动生成备份与星标存档。
- Editor 下的「一键读档」明确禁用：读档会覆盖真实存档，而且无法像 Player 那样关闭游戏再重启 Play Mode；存档页会禁用按钮并提示改用 Player 连接。星标创建不受影响。
- 新增 4 项 Host 侧测试（Editor 状态映射、`/api/status` 解析、Editor 形状状态落快照）与存档页/源码契约断言。
- 测试：.NET 725、desktop vitest 44、node:test 10；Release 构建 0 警告。

### 0.6.113

- 修复 0.6.111 起「事件」页在 980×680 / 125% 下被桌面端 smoke test 判定「内容溢出机械边框」：`.page-grid` 的隐式行会被拉伸成等高行，卡片内容被压缩进更矮的行里。给页面网格加 `grid-auto-rows: max-content`，卡片按内容自适应高度，超出部分由页面整体滚动。
- 本地用无头浏览器在 980×680 / 125%、980×680、1280×860 三档视口验证：无横向溢出、无被裁切的机械边框、无卡片内容溢出。
- 测试：.NET 720、desktop vitest 43、node:test 10；Release 构建 0 警告。

### 0.6.112

- 修正「事件」页在只有运行中节点（`runningNode`）时把节点显示成已选中：按钮看似可点，实际触发会被拒绝「请先在地图上选中事件节点」。现在只有真正选中的 `chooseNode` 才算已选，「当前层事件库」标记也只跟随它。
- 测试：.NET 720、desktop vitest 43、node:test 10；Release 构建 0 警告。

### 0.6.111

- 新增「事件」页：按事件库 / 事件组一键开启新版白盒事件（RunEvent），不用再走地图找节点；页面只读列出该组的事件、选项与条件文案，方便对照复现。前提是对局中、并已在游戏地图上选中一个事件节点。
- 新增命令 `cheat.queryRunEvents`（只读，自动游玩期间仍可用）与 `cheat.triggerRunEvent`（写操作，进入作弊审计）。触发前校验：对局中、已选中事件节点、事件面板空闲、无进行中波次/待领奖励、事件组未达本局次数上限；并复用游戏自身的 `ValidateGraph` / `CanEnterEventGroup`，写入节点快照后调用 `RunEventFlowController.Begin`。
- 强制触发绕过「事件预抽/存档门」，只用于当前对局内的内容验证；流程状态异常时返回明确错误码，不静默成功。
- 兼容性：新版事件类型全部惰性反射解析，没有加入插件的初始化硬契约；旧版本游戏缺少这些类型时只是事件页不可用，其他作弊命令不受影响。
- 测试：.NET 720、desktop vitest 43、node:test 10；Release 构建 0 警告。

### 0.6.110

- 修复「游戏里显示 2-2、备份名却是 3-14」：章节/关卡编号改为**直接读游戏底部关卡面板上的文字**（`MultiFunBtn.m_roomText` 的 `章-关`），与玩家看到的完全一致；面板尚未刷新时退回面板自己的 `MultiFunBtn.GetLayerProgress(layer)` 换算（教学局/流程局的 Boss 分层规则不同，不能用 `层号 / StageStep` 自己算），最后才退到阶段步长切块。
- `AutoPlayerStatus.CurrentChapter` 不再使用流程大段序号：`CurrentFlowChapter` 保留为诊断字段，不参与备份命名与状态显示。
- 新增 `HudStageProgressContractTests`（面板文字读取、GetLayerProgress 回退、章节换算），并更新插件/状态契约测试；`CurrentChapter` 在已有地图阶段时恒等于「面板章号」。
- 测试：.NET 714、desktop vitest 39、node:test 10；Release 构建 0 警告。

### 0.6.109

- 战车类型页签补全中文名：之前插件里只硬编码了 `Shell/Link/Penetrate/Missile` 四项，其余类型（UAV、Melee、Support…）直接显示枚举前缀。现在覆盖 `VehicleType` 全部族：炮弹 / 连锁 / 穿透 / 导弹 / 近战 / 无人机 / 抛射 / 冲击 / 支援 / 两仪 / 召唤 / 怪物 / 列车 / 无；战车页的兜底翻译表同步更新（并把 `Link` 的旧译「链接」统一成「连锁」）。
- 说明：游戏本身没有这些分类的中文表（它的自动化接口同样只给 `attackFamily:Melee` 这类英文标签），分类是工具侧的概念，中文名取自游戏内同一概念的现有用词（近战攻击、释放无人机、抛射/冲击/召唤羁绊等）。
- 新增 desktop vitest 1 项（目录缺 `typeName` 时页签显示中文）与 IL 断言（中文表覆盖近战/无人机/抛射/冲击/支援/两仪/召唤/怪物）。
- 测试：.NET 706、desktop vitest 39、node:test 10；Release 构建 0 警告。

### 0.6.108

- 战车卡片右侧的初始羁绊改为**图标**（不再显示文字）：插件从 `SO_FetterInfoCfg → FetterDetailData.icon` 导出 22×22 PNG（`cheat-icons/2/<sha256>.png`），Host 校验哈希后内联成 `iconDataUrl`；`initialFetters` 现在带 `iconFile`/`iconSha256`，`catalogVersion` 8 → 9。
- 图标缺失时退回显示羁绊名（短标签），不会出现空白格；每个图标都有 `title`（羁绊名），整块仍有按星级明细的 `title`，不靠颜色表达状态。
- 新增 desktop vitest 1 项（无图标时退回文字）与图标渲染断言；IL 契约补 `ExportCatalogIcon`/`iconFile`/`iconSha256` 断言。
- 测试：.NET 706、desktop vitest 38、node:test 10；Release 构建 0 警告。

### 0.6.107

- 战车卡片最右侧直接显示该家族自带的**初始羁绊**（`initialFetters` 小标签，如「高爆」「暴击」），不用再靠搜索或悬停才发现；没有初始羁绊的车不显示标签，不占位。
- 标签按星级合并展示，悬停可看到每个星级各自的羁绊（`一星：高爆；二星：高爆、暴击`）；名称列仍按省略号截断，标签靠右换行，不撑高卡片。
- 新增 desktop vitest 1 项（右边缘标签与按星级明细），原按羁绊搜索的测试改为检查标签文本。
- 测试：.NET 706、desktop vitest 37、node:test 10；Release 构建 0 警告。

### 0.6.106

- 修复 0.6.105 的 GitHub Release 流水线失败：`PipeControlClientTests.HealthCheck_ResponseLossReturnsAtSingleAttemptDeadline` 只给了 180 ms **连接**超时，CI 机器繁忙时请求还没写进管道就超时，`RequestMayHaveExecuted=false` 让断言假失败。现在连接给 5 s、只把响应等待设 180 ms，并断言错误确实是「响应超时」；另一项健康检查计时断言从 1 s 放宽到 2 s（仍能证明没被 700 ms 长命令阻塞）。
- 产品行为与 0.6.105 完全相同（存档选根、备份时间排序、列表自动刷新、游戏目录失效提示都在 0.6.105），0.6.106 只为重新发布并让流水线稳定。
- 本地连跑 15 次 `PipeControlClientTests` 全过。
- 测试：.NET 706、desktop vitest 36、node:test 10；Release 构建 0 警告。

### 0.6.105

- 修复「备份列表一直停在 15:02、看不到新备份、回档无效」，两处原因：
  1) 列表按**目录名**倒序（`第04章…` 永远排在新生成的 `第03章…` 前面），新备份被压在旧章节下面，界面第一条始终是旧档；现在按 `createdAt` 倒序，只把最新一条标为最新。
  2) 0.6.101 只在 `RunModeRuntime.Active` 为真时用 PlayerFlow，基地/过场阶段会回退到已经停写的 `Gui2_Test`，备份内容一直是 11/17 的旧档；现在比较两边「对局存档」的最后写入时间（PlayerFlow 的 `profile.json` 对比旧目录 `Game_*`；`User`/`Setting`/`saveVersion` 每次启动都写，不算进度），谁新用谁。
- 存档页在 Host 报告新的 `backupCount`/`latestBackup` 时自动刷新列表，不再依赖手动点刷新。
- 游戏目录被移动或删除时（例如换 1.458 构建），Host 主动失效缓存的验证结果并提示「请重新选择游戏目录」，不再把不存在的目录显示成「已验证」。
- 新增 5 项 Core 测试（选根规则、旧目录只认 `Game_*`）、1 项列表排序测试、1 项存档页自动刷新测试；IL 契约更新为按写入时间选择。
- 测试：.NET 706、desktop vitest 36、node:test 10；Release 构建 0 警告。

### 0.6.104

- 战车目录补上「战车自带羁绊」（`BasicVehicleComponent.InitFetterModule`）：每辆车现在带 `initialFetters: [{ id, name }]`，名称与附魔目录同源（`SO_FetterInfoCfg` 详情；实测 1.457 里 `Explode` 的详情名就是「高爆」）。搜索框之前只匹配车名/枚举/家族，所以按初始羁绊名搜不到车，现在可以。
- 战车卡片 `title` 显示该家族的初始羁绊；「本次装配」标题在选中后追加「· 初始羁绊 …」。
- `catalogVersion` 7 → 8。
- 新增 desktop vitest 1 项（按「高爆」搜索只剩对应家族）与 IL 契约断言（读取 `InitFetterModule`、名称解析走附魔详情、目录版本 8）。
- 测试：.NET 700、desktop vitest 35、node:test 10；Release 构建 0 警告。

### 0.6.103

- 存档页新增「读档后重启游戏」开关（默认开）：关掉后读档只关闭游戏、替换存档文件，不再自动启动游戏构建，方便在 Unity Editor 里验档或自己决定什么时候启动。
- `ManagerSettings.RestartGameAfterRestore`（默认 true）持久化到本机设置；`DesktopHostEngine` 读档成功后按它决定是否 `LaunchGame()`，未重启时返回「已恢复 …，按当前设置没有重启游戏」。
- 存档页的读档说明同步为「Manager 会关闭游戏并替换存档」，开关 title 说明两种行为。
- 新增 desktop vitest 1 项（开关默认值、切换即持久化）与 .NET 1 项（缺省 true、设置往返）。
- 测试：.NET 700、desktop vitest 34、node:test 10；Release 构建 0 警告。

### 0.6.102

- 修复「存档备份名出现不存在的第 04 章」：游戏 1.457 只有 3 个流程大段（`preview_first` / `preview_second` / `demo_free`），工具却把 `RoomMapSpawner.CurrentStage`（地图分页块，35 层 ÷ `mapStageStep` 10 = 4 块）+1 当章节，于是生成「第04章-第034关」。游戏本体与本地化表里也没有「第几章」这个数字文本（含「章」的字符串 0 条）。
- 新增 `Core/FlowSegmentChapterResolver` 与插件 `FlowChapterReader`：反射 `RunModeRuntime.Instance → Session.GetFlowDocument().context.segmentId`，再按 `Session.m_entry.flowConfig.definition.segments` 的顺序取章节号（1..3）；流程档解析不到时回退原来的地图阶段编号，不影响旧模式。
- 状态新增 `CurrentFlowChapter`，播放时序与备份命名统一使用它；`Tick` 每秒刷新，`Snapshot` 输出，控制台不再出现第 4 章。
- 新增 5 项 `FlowSegmentChapterResolverTests` 与 2 项 IL 契约测试（Tick 取值、Snapshot 输出、反射链成员）。
- 测试：.NET 699、desktop vitest 33、node:test 10；Release 构建 0 警告。

### 0.6.101

- 修复「游戏更新到 1.457 后回档无效、自动备份一直在备份旧目录」：游戏把白模对局存档从 `SaveManager` 的 `%APPDATA%\PoneGames\Gui2_Test` 迁到 `%USERPROFILE%\AppData\LocalLow\PoneGames\Loopstructor 2_ Skyspine\PlayerFlow\slot_<slot>\profile.json`（`FlowSessionFactory.ResolvePath`，是否启用由 `RunModeRuntime.Active` 决定）。插件仍按 `SaveManager.GetSaveFolderPath()` 解析，备份到的 `Game_0/Game` 停在 11/17 的旧内容，回档自然不生效。
- `SaveIsolationPatch.TryResolveRuntimeSaveFolder` 在 `RunModeRuntime.Active` 为真时优先用新的 PlayerFlow 约定解析当前流程档目录：新增 `Core/FlowSaveSlotResolver`，扫描 `PlayerFlow/slot_*/profile.json` 并取最新写入的那个；旧的 SaveManager 路径保留为回退。
- QA 隔离模式同时给 `FlowSessionFactory.ResolvePath` 加前缀挂钩，把流程档重定向进隔离根（`<profileRoot>/PlayerFlow/slot_<slot>/profile.json`），避免隔离运行写进真实 LocalLow 存档。
- 新增 11 项 `FlowSaveSlotResolverTests`（路径约定、slot 合法性、取最新档）与 3 项 IL 契约测试（流程档优先于旧路径、PlayerFlow 布局、隔离挂钩）。
- 测试：.NET 692、desktop vitest 33、node:test 10；Release 构建 0 警告。

### 0.6.100

- 「游戏与插件」页把启动条也并进同一张卡：连接状态与「启动游戏」放在插件块下方的分隔行里，页面只剩「游戏与插件 / Unity Editor」两段，不再有独立的底部吸附启动条。
- 删除不再使用的 `.launch-band` 样式与吸顶规则，启动行改用 `.launch-row`，分隔线随插件启用状态转绿。
- desktop vitest 更新为：启动按钮必须位于 `.game-location` 卡内、插件未启用时保持禁用、页面只剩 2 个直接 section。
- 测试：.NET 678、desktop vitest 33、node:test 10；Release 构建 0 警告。

### 0.6.99

- 「游戏与插件」页把 AutoPlayer 插件并入游戏构建卡片：游戏目录、构建校验、插件版本/BepInEx/控制通道、安装修复与启停都在同一张卡里，插件不再被 Unity Editor 卡片隔开。
- 去掉重复的插件说明文案，插件状态徽章的 `title` 直接显示插件详情；页面从 4 段收敛为 3 段（游戏与插件 / Unity Editor / 启动）。
- 新增 desktop vitest：插件块必须位于 `.game-location` 卡片内，且页面只剩 3 个直接 section。
- 测试：.NET 678、desktop vitest 33、node:test 10；Release 构建 0 警告。

### 0.6.98

- 修复「关闭工具后 Host 仍在后台、多次启动会累积多个 Host」：Host 增加父进程每秒轮询看门狗，在 `WaitForExitAsync` 之外再检查一次父进程是否存活；父进程消失、句柄失效或 PID 被复用时 1 秒内自行退出，不会留下常驻进程。
- Manager 启动时清理上次运行遗留的孤儿 Host：只处理与本安装 `manager` 目录相同、且父进程已不存在的 `Loopstructor.AutoPlayer.Host.exe`，强杀并写入诊断日志，避免反复打开工具时后台进程叠加。
- `host-client` 新增 2 项 node:test：PowerShell 进程列表解析（单个对象与数组两种形状）、孤儿筛选（仅同目录且父进程已退出）。
- 测试：.NET 678、desktop vitest 32、node:test 10；Release 构建 0 警告。

### 0.6.97

- 修复「自动备份在 0.6.95 之后完全停止、存档页一直显示 0 / 20、保存好的存档为空」：0.6.95 为消除 1% low，把存档路径解析改成「隔离补丁未安装就直接返回」，而玩家模式（ResidentPlayer）本来就不安装补丁，导致状态里的 `ActiveSaveRoot` 永远为空，`SaveBackupService` 每次观察都直接跳过，不再产生任何自动备份。
- `SaveIsolationPatch.TryResolveRuntimeSaveFolder` 不再依赖 `Installed`：玩家模式也解析真实存档目录；`SaveManager` 的 `Instance`/`GetSaveFolderPath` 仍然只解析一次并缓存（失败写负缓存），每秒调用的成本只是一次缓存命中。
- `ProbeRuntimeSaveFolder`（隔离目录校验）仍只在 QA 模式运行；玩家模式不安装任何存档重定向挂钩，存档写入路径不会被改写。
- `SaveIsolationPatchContractTests` 更新为玩家模式回归契约：路径解析不依赖 `Installed`、玩家模式分支只跳过隔离探测、解析结果写回 `_activeSaveRoot`；`SaveBackupServiceTests` 新增 1 项：`ActiveSaveRoot` 为空时等待、解析后立刻补出快照。
- 测试：.NET 678、desktop 32、node:test 8；Release 构建 0 警告。

### 0.6.96

- 修复「工具一启动就满屏红色 ERROR」：启动游戏时会话目录里上一局遗留的 `game-errors.log` 被 Host 当成新日志整份回放；现在启动前把它轮转为 `game-errors.previous.log`，新会话只显示本次运行产生的错误。
- 轮转与 `Player.log` 的轮转（`Player.previous.log`）在同一步完成，artifact 目录始终只保留当前局的 `game-errors.log`。
- 新增 `GameLauncherTests` 两项轮转测试：旧文件存在时改名覆盖、没有旧文件时不产生任何文件。
- 测试：.NET 677、desktop 32、node:test 8；Release 构建 0 警告。

### 0.6.95

- 修复「安装 QA 工具后游戏 1% low 帧很低」：常驻玩家模式下运行时每秒调用一次存档路径探测，其中的 `AccessTools.TypeByName("ActFramework_ByHZR.Save.SaveManager")` 没有缓存，每次都要枚举全部装配件并扫描数万个类型；实测主线程单次约 93–108ms、探测期间 0 帧渲染，10 秒窗口累计约 0.8–1.0 秒尖峰，1% low 因此被拉到 15fps 上下（无工具时该图 121 FPS / Low 90）。
- `SaveIsolationPatch.TryResolveRuntimeSaveFolder` 现在在补丁未安装时立即返回、零反射；玩家模式从不安装存档隔离补丁，这条路径此前等于每秒空烧一次全类型扫描。
- `SaveManager` 的 `Instance`/`GetSaveFolderPath` 只在首次调用时解析并缓存，解析失败也写负缓存，不再重复全类型扫描；`ProbeRuntimeSaveFolder` 复用同一份缓存。
- 自动游玩控制器在玩家模式跳过每秒存档探测；该结果只进入状态快照，玩家模式没有实际用途。
- 新增 `SaveIsolationPatchContractTests`（4 项 Mono.Cecil IL 契约）：未安装时提前返回、探测函数不再直接调用 `AccessTools`、契约只解析一次并缓存、`Tick` 先判 `IsPlayerMode` 再探测。
- 测试：.NET 675、desktop 32、node:test 8；Release 构建 0 警告。

### 0.6.94

- 星标存档改为**所有游戏版本共用**：统一存放在 `save-backups\starred\<32 位十六进制 id>`，不再按游戏版本或安装目录分开；普通自动备份仍按游戏版本隔离。
- 自动迁移：首次读取星标列表时，把旧版本存放在 `save-backups\<game-id>\starred\` 下的星标目录移动到共用目录（重名跳过、空目录清理），原有名称与元数据不变。
- 星标名称、重命名、删除与读档流程不变；读档仍走「正常关闭游戏 → 事务替换存档 → 自动重启」。
- 界面文案与确认提示标注「所有游戏版本共用」；README 的存档备份章节同步路径与迁移说明。
- 测试：.NET 671、desktop 32、node:test 8、E2E 4；Release 构建 0 警告。

### 0.6.93

- 星标存档：存档页新增「星标存档」区域，提供两种入口——自动备份列表每行可一键加星标；也可以点「立即保存当前存档为星标」直接保存当前进度。
- 星标存档独立保存在 `save-backups\<game-id>\starred\<32 位十六进制 id>`，不匹配自动备份的目录命名规则，因此不会被保留份数轮换清理。
- 创建星标时给出默认名称并允许自定义；之后可重命名或删除。读取星标存档与普通备份共用同一安全流程：正常关闭游戏 → 事务替换存档目录 → 自动重启游戏。
- 新增通用输入对话框（Esc 取消、Enter 提交、焦点恢复），删除与读档等危险操作带确认。
- 存档页改为单列可滚动布局：宽窗口下限制存档列表高度，窄窗口（980×680）下卡片按内容自然展开、整页滚动，避免卡片内部裁切。
- 放宽 RailJointLayoutPlanner 的墙钟断言范围：切片算法本身用状态与计数断言校验，避免高负载机器上 3ms 预算偶发超出导致测试不稳定。
- .NET 测试 669 项、桌面单元测试 32 项、Playwright E2E 4 项，Release 构建 0 警告。
### 0.6.92

- 功能平台对齐：此前有三个功能被 Editor Play Mode 显式拒绝，只在 BepInEx Player 插件中可用。现在 Unity Editor Play Mode 运行层也支持地图自由跳转、游戏内 `F`/`F1` 快捷键与获取池切换：
  - 地图自由跳转：Editor 运行层用工程自带的 `0Harmony 2.4.1.0` 安装同一份 `MapSkipPatch`，进入/退出 Play Mode 时安装与撤销，场景切换时复位；
  - 游戏内快捷键：Editor 运行层链接同一份 `GameHotkeyReader`，在 Play Mode 内轮询 Unity Input System 的 `F`/`F1`，分别触发清怪与结束波次；
  - 获取池切换：Editor 运行层直接复用 Player 的 `ConfiguredVehicleValues`/`ConfiguredRelicValues`/`ConfiguredDisposableValues` 读取逻辑，切换后目录立即按配置池过滤。
- Host 作弊设置下发改为按当前通道选择目标：连接 Player 插件时走命名管道，连接 Unity Editor Bridge 时走回环 HTTP；自动开启作弊、游戏内快捷键、获取池模式与常驻作弊项在两种通道下都会生效，通道变化或重连后自动重新同步。
- 修复「遗物配置池与全部池一模一样」：根因是 Editor 模式下 `SetCatalogPoolMode` 被拒绝，Editor 运行控制始终停留在全部池；现在 Editor 也会真正切换到配置池（`catalogVersion` 仍为 7）。
- Editor 运行层退出或重新进入 Play Mode 时会撤销 Harmony 补丁、关闭快捷键并复位获取池模式，避免遗留状态。
- 自动游玩仍只在 Player 插件模式提供（依赖 BepInEx 的运行时宿主与存档隔离链路）。
- .NET 测试 665 项、桌面单元测试 31 项、Playwright E2E 4 项，Release 构建 0 警告。

### 0.6.91

- Manager 界面可用性修复（沿用 0.6.83 起的煤矿／铜／黄铜配色与扁平面板，不更换视觉语言）：新增统一空状态组件（图标＋短标题＋一句提示，未连接时提供「去选择游戏」），替换各目录页顶部悬浮的虚线圈与 2.4–2.9:1 的灰字；空态说明、导航分组、时间戳与输入占位改用新的元信息色 `#8f806b`（对比度 ≥4.5:1）；恢复诊断日志的错误／警告／成功三级语义色（此前被皮肤规则整片覆盖成铜色）。
- 布局修复：战车页「数量」标签不再断成两行；战斗页动作网格按可用宽度自适应（原先固定 220px，右侧约 2/3 空白）；设置页「应用界面设置」不再拉满整行；自动游玩页删除唯一的页面标题并把「刷新可玩内容」并入运行配置标题行（980×680＠125% 下表单不再被卡片裁切）；游戏页「启动游戏」改为吸底操作条；toast 移到右下角，不再遮挡页面首个控件。
- 交互与结构：战车页左栏与附魔栏补标题与空状态；对象属性、日志、生成、遗物、道具、存档等页的批量／清空／选点按钮在未连接时禁用；目录卡支持键盘 `Delete` 移除（此前右键操作无法用键盘完成）；未连接文案统一为「等待选择游戏」；战车类型与对象类型切换改用 `role="group"` + `aria-pressed`。
- 无协议、命令集与打包格式变化；.NET 测试 665 项、桌面单元测试 31 项、Playwright E2E 4 项，Release 构建 0 警告。

### 0.6.90

- 修正「游戏配置池」的判定口径：0.6.85 起战车取 `CheatVehiclePanelCfg`（开发者作弊面板配置）再与运行时可用战车取交集，实际只显示少量家族（用户实测 3 个家族）；遗物只读 `RewardManager.AllSuperModuleRewards` 主池，漏掉可重复获取的备用池与 BOSS/精英关掉落。现在战车改为读取奖励配置 `SO_RewardCfg.tagMappingVehicleType` 的 Tag 映射并按其家族展开到各星级（当前版本 14 个可获取家族，与游戏内一致）；遗物取奖励主池 `AllSuperModuleRewards` + 备用池 `m_backupSuperModuleRewards` + `SO_RewardCfg.bossRewardCfg` 的并集（覆盖商店、精英关与可无限叠加遗物）。旧版作弊面板列表保留为战车读取失败时的兜底。
- `QueryCatalog` 的 `catalogVersion` 升到 7；池开关的提示文案与切换提示同步说明新口径。
- .NET 测试 665 项、桌面单元测试 31 项、Playwright E2E 4 项，Release 构建 0 警告。

### 0.6.89

- 修复切换获取池、游戏内快捷键或常驻作弊开关时可能弹出 `An object could not be cloned.` 的问题：这些操作会把界面状态直接交给 Electron 主进程，而当 `persistentCheats` 等数组已被 Vue 响应式代理包裹时，序列化会失败。现在所有设置写入都先转成普通对象再发送（`saveSettings` 与页面切换的 `saveSettings` 两条路径），设置可以正常保存到磁盘并回读。
- 行为不变，仅修复设置持久化路径；.NET 测试 665 项、桌面单元测试 31 项、Playwright E2E 4 项，Release 构建 0 警告。

### 0.6.88

- 修复 0.6.87 的存档内容指纹判定：改为对存档内容做 SHA-256（0.6.87 用的是最后写入时间），同一章节步骤里内容改变但长度不变的写法也能可靠触发备份；纯元数据变化（例如只更新时间戳）仍不会产生重复快照。0.6.87 的 CI 曾在同长度用例上偶发失败，此版一并修正。
- 无界面、协议与命令集变化；.NET 测试 665 项、桌面单元测试 30 项、Playwright E2E 4 项，Release 构建 0 警告。

### 0.6.87

- 问题修复（全项目审计，均为低风险局部改动）：存档页路由 `saves` 被 `NormalizeRoute` 丢弃，重启后回不到存档页；日志尾读会跳过超长文件的较早行、把 EOF 半行当成整行（改为字节级逐行解析，只前进到完整换行）；存档指纹只含路径与长度，同长度内容变化会漏备份（加入最后写入时间）；损坏的 `settings.json` 会被默认值静默覆盖（现隔离为 `settings.json.bad-<时间戳>` 并告警）；Host 进程启动失败时界面无兜底（现弹出错误并退出）、子进程错误事件不再悬挂请求；选择合法游戏目录时因 Host 的 `{ validation, plugin }` 返回结构未解包而抛 `TypeError`；Host 退出后界面仍显示已连接（现重置连接与目录、作弊状态）；非法路由名补默认页兜底；复选框命令失败时回滚选中态；批量删除/清空前增加二次确认；读档按钮忙碌时禁用；备份上限收敛到 1–100；模态框支持 Esc 取消、初始焦点、Tab 焦点陷阱与关闭后焦点恢复；虚拟目录列表裁剪越界起始行、切换数据重置滚动并显示空状态；诊断日志只在接近底部时自动跟随；自动游玩状态、阶段与结果中文化；更新器收到错误事件时进入失败态。
- 打包与 CI：7-Zip 压缩 `-mpass` 由 15 降为 3（本机 449 MB staging 实测 402 s → 68.5 s，包体 +0.25%）；Release workflow 在解析版本时校验四份版本号一致（`Directory.Build.props`、`desktop/package.json`、Unity bridge `package.json`、`PluginInfo.cs`）；CI 把 PowerShell 脚本语法校验前移到安装依赖之前，构建复用已安装依赖（`-SkipPnpmInstall`），E2E 不再重复执行 `pnpm build`；BepInEx 下载增加超时与三次重试；Electron 仅打包 `zh-CN` / `en-US` 语言包；发行校验改用本地打包 staging，去掉 189 MB 产物上传后再下载的重复步骤；新增 `.gitattributes` 与 `.gitignore` 规则，抑制 CRLF 转换噪音并忽略编辑器临时文件。
- 文档：真实包验证基线更新为 Skyspine `1.419`（实机冒烟）与 `1.423_Beta`（运行时反射契约核对）。
- 协议与命令集无变化；.NET 测试 665 项、桌面单元测试 30 项、Playwright E2E 4 项，Release 构建 0 警告。

### 0.6.86

- 依赖升级（安全与兼容性范围内）：`@iconify/vue` 5.0.3 → 5.0.4、`typescript-eslint` 8.71.2 → 8.72.0、pnpm `packageManager` 11.19.0 → 11.28.5（`desktop/pnpm-lock.yaml` 同步，CI 与 Release workflow 的 `pnpm/action-setup` 版本一并更新）。
- .NET SDK 由 8.0.423 升到 8.0.426（.NET 8 维护线最新版本，2026-10-13 发布，含缺陷与安全修复）：`global.json`、`scripts/bootstrap.ps1` 的固定版本与安装包 SHA-512 同步更新，README 与本文档的固定依赖表同步。
- 暂不升级项：TypeScript 7.0.2（`typescript-eslint` 8.72 的 peer 仍要求 `typescript <6.1.0`，`vue-tsc` 也尚未支持）、`@types/node` 26.x（本机与 CI 的 Node 运行时为 24，类型包主版本应保持一致）；游戏侧 `UnityEngine.Modules` 2022.3.62 与 `Newtonsoft.Json` 13.0.2 属游戏运行时对齐项，保持不动。
- 无功能、协议与界面变化；.NET 测试 658 项、桌面单元测试 29 项、Playwright E2E 4 项，Release 构建 0 警告。

### 0.6.85

- 新增「获取池」双池切换：战车、消耗品、遗物目录可在「全部池」（枚举全集）与「游戏配置池」之间切换。游戏配置池与游戏开发者作弊面板同源——战车取 `CheatVehiclePanelCfg.vehicleTypes`，消耗品取 `RewardManager.AllDisposableRewards`，遗物取 `RewardManager.AllSuperModuleRewards`（列表为空时先反射调用 `UpdateAllRewards()`）；某类别读取失败时回退全部池，并在插件返回的 `poolWarnings` 中说明。
- Core `CheatCommands` 新增 `cheat.setCatalogPoolMode`（`All` 37 项 / `Mutations` 27 项），插件 `QueryCatalog` 的 `catalogVersion` 升到 6 并返回 `poolMode` / `poolWarnings`；`StartGrantAllRelics` 在游戏配置池下只启用配置中的遗物；Editor Bridge 对该命令返回 `EDITOR_POOL_MODE_UNAVAILABLE`，Editor 运行控制沿用全部池。
- Manager 设置新增 `catalogPoolMode`（默认 `all`）与 `persistentCheats`；「战斗」页新增「常驻启动」卡片，可保存基地无敌、地图自由跳转、显示敌人 ID、显示 Buff 四项，连接游戏并启用作弊后由 Host 自动下发未恢复项，失败按项节流重试。
- 战车、道具、遗物页加入「全部池 / 游戏配置池」两段开关与生效状态徽标；切换会随 Manager 设置持久化，并在连接时下发给插件。
- .NET 测试 658 项、桌面单元测试 29 项，Release 构建 0 警告；目标游戏 Skyspine `1.423_Beta`（`CheatVehiclePanelCfg`、`RewardManager` 字段已核对）。
### 0.6.84

- 新增游戏内快捷键：在「战斗」页的「游戏内快捷键」卡片开启后，不用切回工具，在游戏窗口内按 `F` 清除场上所有怪物、`F1` 结束当前波次，行为与游戏开发者模式的同名按键一致（分别对应 `AgentCreator.ClearAllEnemy` / `WaveDurationController.WaveOver`）。
- 插件 `CheatController` 通过反射轮询 Unity Input System 的 `Keyboard.fKey` / `f1Key`（不新增程序集引用，找不到输入系统时按 2 秒节流重试）；快捷键只在作弊模式已启用、工具与游戏保持连接、且自动游玩未运行时响应，触发的动作复用现有作弊命令执行管线，因此同样标记作弊存档、写入 `cheat-actions.jsonl` 审计并遵守自动游玩写锁。
- 新增设置项 `gameHotkeysEnabled`（默认关闭，随 Manager 设置持久化）：Host 在自动开启作弊模式后、会话重连后以及保存设置后把开关下发给插件；插件状态新增 `hotkeysEnabled` / `hotkeysAvailable`，战斗页徽标显示「游戏中已生效 / 正在下发到游戏 / 等待作弊连接 / 未启用」。
- Core `CheatCommands` 新增 `cheat.setHotkeysEnabled`（`All` 36 项 / `Mutations` 26 项），Plugin 与 Editor Bridge 分发分支同步；插件反射读取失败只记录告警，不影响其他作弊功能。
- 目标游戏版本 Skyspine `1.423_Beta`（`Assembly-CSharp.dll` 4113 类，存在 `Unity.InputSystem.dll`）；.NET 测试保持 657 项、桌面单元测试 27 项，Release 构建 0 警告。

### 0.6.83

- 重做 Manager 界面：删除右侧机械背景（`station.png`）、铜管边框（`console-frame.png`）、齿轮传动轴与全部 `clip-path` 切角，改为扁平化仪表盘布局；重写页面边距与间距（标题栏 52px、侧栏 232px、内容区内边距 20px 24px、卡片内边距 16px、圆角 10–12px）。
- 配色沿用 0.6.82 的煤矿／铜／黄铜体系：交互强调色使用黄铜，在线与成功信号保持绿色，危险操作保持暗红；不使用冷蓝灰主题。
- 删除 5 张机械贴图与 `Skyspine Data` 字体（约 2.4 MB 源资源），移除唯一皮肤的皮肤选择入口与 `theme/skins.ts`，避免「选了也没用」的设置项。
- 桌面单元测试保持 26 项、.NET 测试保持 657 项，Release 构建 0 警告；本版只改 Manager 界面视觉与静态资源，不改变游戏内插件运行时契约与作弊命令。

### 0.6.82

- 消除 Manager 注入 Unity Editor 连接组件后 Console 反复出现的两条 `.meta` 报错（`The .meta file ... does not have a valid GUID and its corresponding Asset file will be ignored.`）：这两条错误由工程内 GUID 非法的资源 `.meta` 引起，每次 AssetDatabase 全量刷新（切出/切回 Unity）都会重新打印，与连接组件本身无关。
- 新增 `UnityAssetMetaGuidRepairer`（`src/Loopstructor.AutoPlayer.Manager/Services/UnityAssetMetaGuidRepairer.cs`）：安装/更新连接组件成功后扫描工程 `Assets`、`Packages` 下的 `*.meta`，把非 32 位十六进制的 `guid:`（含缺失 guid 行）替换为新的合法 GUID，保留原编码（UTF-8 BOM）、其余内容与文件原子写；逐文件失败计入 `FailedCount` 而不阻塞安装，跳过 reparse point 与 UTF-16 文件。
- 安装/更新结果消息追加修复数量，Manager 直接以 toast 显示，例如「已修复 N 个 Unity 会报错的无效 .meta GUID。」；工程本身无坏 `.meta` 时消息与之前完全一致。
- 新增测试：`UnityAssetMetaGuidRepairerTests`（只改非法 GUID、保留 BOM 与内容、缺失 guid 行时插入、幂等）与 `UnityProjectBridgeInstallerTests` 的安装自愈用例；解决方案测试 653 → 657，桌面单元测试保持 26，Release 构建 0 警告。
- 本版不改变游戏内插件运行时契约与作弊命令。

### 0.6.81

- 修复增量更新包体积过大的问题。此前每次 patch 发布都会重新分发约 247 MB 的 Electron 主程序与约 35 MB 的 `app.asar`：`0.6.79 → 0.6.80` 的增量包为 115.8 MB，其中压缩后的主程序 104.6 MB、`app.asar` 9.3 MB，合计约占增量包的 98%。放大体积的原因与对应处理：
  - `build.disableAsarIntegrity: true`：electron-builder 原先把 `app.asar` 的 SHA-256 完整性清单写进主程序资源，`app.asar` 每版变化都会改写整个主程序；Windows 默认不启用该完整性校验，关闭嵌入后不影响启动（已用打包产物实测）。
  - `build.extraMetadata.shortVersion` / `shortVersionWindows` 固定主程序文件版本元数据为 `0.6.0` / `0.6.0.0`，patch 版本升级不再改写主程序字节（连续两次打包的主程序 SHA-256 完全一致）。代价是 Windows 文件属性里的“文件版本”固定为 0.6.0，应用界面显示的版本仍取自 `package.json`；升级到 0.7 时需同步调整这两个字段。
  - `build.files` 排除 `node_modules/**`：界面代码由 Vite 打包、主进程只依赖 Electron 与 Node 内置模块，产物运行时不需要 `node_modules`；`app.asar` 从 35.3 MB 降到约 0.5 MB，整包也随之变小，并避免把开发依赖打进发布包。
  - `build.asarUnpack` 将图片/字体等静态资源解包到 `resources\app.asar.unpacked\`：静态资源跨版本不变时不再进入增量包。
- 效果（本地实测）：整包 zip 从 197.8 MB 降到 191.3 MB（314 个文件）；用 `0.6.81 → 0.6.82` 的模拟发布实测增量包，只有 17/313 个文件变化、增量包 2.67 MB（主程序不再进入增量包）。`0.6.80 → 0.6.81` 这一次的增量包仍会偏大，因为主程序字节首次切换为稳定值。
- `desktop/tests/dependency-contract.spec.ts` 新增打包契约守护：固定版本元数据必须跟随 `major.minor`、必须排除 `node_modules`、静态资源必须解包，防止后续改动把增量包重新撑大。
- `scripts/package.ps1` 对 Electron 主程序的版本校验改为读取并校验打包配置里固定的 `shortVersionWindows`（其余发布二进制仍要求等于产品版本）。
- 桌面单元测试 25 → 26；.NET 测试数保持 653；Release 构建 0 警告，全部测试与 e2e 通过。本版不改变游戏内插件运行时契约与作弊命令。

### 0.6.80

- 图标体系改为离线 Iconify（Material Design Icons）：移除 `@lucide/vue`，恢复 `@iconify/vue` 5.0.3 + `@iconify-icons/mdi` 2.0.0 依赖与 `desktop/src/icons.ts` 门面（按需静态导入，无 Iconify API/网络请求）；17 个组件与页面统一从 `../icons` 导入，`desktop/tests/dependency-contract.spec.ts` 守护该约定。
- 新增一键删除全部战车，分「删除场上全部战车」（`cheat.clearFieldVehicles`）与「删除背包全部战车」（`cheat.clearBackpackVehicles`）：战车页“本次装配”卡片新增批量删除行，一次点击生效（自动游玩运行或暂停期间受写锁保护）。
- 插件按游戏 `GuiGameMcpVehicleRuntime.ResolveVehicleRole` 的规则分类——激活中的战车属于场上，未激活的（含旧存档残留）属于背包；逐辆调用 `VehicleManager.DeleteVehicle`，删除前先快照车辆状态，单辆失败不中断整批并返回部分失败明细与剩余场上/背包数量。
- 命令注册在 Core `CheatCommands`（`All` 35 项 / `Mutations` 25 项），Plugin 与 Editor Bridge 分发分支同步。
- 在 Skyspine `1.419` 打包版上实机验证两条新命令：开局防御部署后 `cheat.clearFieldVehicles` 删除场上 1 辆战车、`cheat.clearBackpackVehicles` 删除背包 1 辆战车；删除后 `queryVehicles` 为 0，重复执行返回“场上/背包中没有可删除的战车”。
- 测试数 652 → 653；Release 构建 0 警告、全部测试通过，桌面 typecheck/lint/单元测试与 e2e 通过。
- 本版插件只新增作弊命令，游戏运行时契约与 0.6.79 相同。

### 0.6.79

- 修复 Manager 在更新交接阶段偶发不退出、更新窗口长时间停在“等待进程退出”的问题：
  - Manager 收到 `updateStarted` 后隐藏窗口并退出；若 8 秒内仍未退出，强制 `app.exit(0)`。Host 停止后的最终退出再加 2 秒兜底，交接各阶段写入 `%APPDATA%\loopstructor-autoplayer-desktop\update-handoff.log` 便于诊断。
  - 更新器等待逻辑改为轮询：每 5 秒报告仍在运行的 PID 与已等待/剩余时间；默认等待上限从 600 秒降为 180 秒；超时信息直接列出仍存活的 PID 与处理建议。
  - Host 通过 `--desktop-pid` 显式传入 Manager PID；更新器在 Manager 20 秒仍未退出时主动结束该进程并继续安装，避免无响应的 Manager 永久阻塞更新。
- 新增 `ProcessWaiterTests`、`UpdaterCommandOptionsTests` 覆盖已退出进程跳过、轮询进度、超时信息与强制结束无响应 Manager 等场景；测试数 645 → 652。
- 本版只调整 Manager/Updater 的更新交接逻辑，游戏内插件运行时契约与 0.6.78 相同。
- 已知限制：`0.6.78 → 0.6.79` 这次更新仍由 0.6.78 自带的更新器执行。若更新窗口停在“等待进程退出”，手动结束 `Loopstructor-2-QA-Tool` 进程即可让更新继续完成；0.6.79 起该场景会自动处理。

### 0.6.78

- 以 Skyspine `1.419` 打包版做隔离 QA 实机验证，修复该版本暴露的四个阻断问题：
  - Unity 侧工程（Core、Plugin、EditorBridge.Runtime）的 Newtonsoft.Json 编译引用回退到 `13.0.2`，与游戏/Unity 自带 Json.NET 的 API 面一致；`13.0.3+` 新增的单参数 `JToken.ToString(Formatting)` 在游戏运行时不存在，已实机复现 `MissingMethodException`。Host 与测试工程继续使用 `13.0.4`。
  - 关卡奖励收集界面：奖励轻量反射契约支持 `RewardUIPanel.DisplayedRewards` / `RewardCollectionItemUI.Data` 与卡片 `Claim()`，按卡片逐项领取（批量领取在游戏侧被禁止），旧版队列面板路径保留。
  - 地图界面：1.419 已无独立地图面板（旧地图按钮实际会打开设置面板），暂时禁用地图界面交互、只保留节点选择，避免等待不存在的“地图关闭”。
  - 开局防御闭环：站点布局无法组成严格均衡闭环时不再直接失败，依次降级为“排除非必需站点后保持均衡”→“接受可用的非均衡闭环”，降级原因写入运行警告与时间线；绘制出的开局闭环按“合法简单闭环”校验，只有选择器仍拿到严格均衡计划时才要求均衡圆环，未纳入站点仍交由开波前轨道门禁处理。
- 轨道闭环门禁：扩建材料（`FreePoint_Attribute` 弹射点道具）确认耗尽且连续 2 次无法完成闭环对账时，解除门禁继续流程并告警；非法闭环、站点读取超时等安全门禁保持失效即关闭。`docs/safety.md` 补充该例外。
- 测试数 630 → 645（新增关卡奖励契约 8 项、开局闭环降级选择 7 项，并更新性能契约断言），全部通过；Release 构建 0 警告。
- 发布包内容与发布流程不变（整包 + 相对 0.6.77 的增量包）。

### 0.6.77

- .NET 依赖升级：Newtonsoft.Json 13.0.3 → 13.0.4、Mono.Cecil 0.11.4 → 0.11.6、xunit 2.9.2 → 2.9.3、xunit.runner.visualstudio 2.8.2 → 4.0.1、Microsoft.NET.Test.Sdk 17.11.1 → 18.11.0。BepInEx.Core 5.4.21、UnityEngine.Modules 2022.3.62、BepInEx.Analyzers 1.0.8 保持不变（Unity 2022.3 兼容上限）。
- 桌面端依赖整体升级（Electron、Vue、Vite、Pinia、Tailwind、daisyUI、Playwright 等），`pnpm audit` 高危清零；仅剩 1 个 electron-builder 传递依赖的中危项（sprintf-js，advisory 要求的修复版本 1.1.4 尚未发布），该链路只参与本地打包工具，不进入发布产物。锁文件同步。
- 图标体系移除 Iconify：删除 `@iconify/vue`、`@iconify-icons/mdi` 依赖与 `desktop/src/icons.ts`，全部改用 `@lucide/vue` 1.59.0 按需导入（不走已废弃的 `lucide-vue-next`），无运行时图标告警。
- Updater 可靠性修复（均有回归测试）：清理目录的最终重试不再逃逸异常，使“新版已安装但临时回滚目录未清理”的提示可达；安装应用失败后不再遗留 `.LoopstructorAutoPlayer-staging-*` 临时目录（最大约 2 GiB）；进程在事务中途被终止后，崩溃恢复会清理遗留 staging 目录。测试数 627 → 630，全部通过。
- 游戏运行时契约修复（对照 Skyspine 1.385 游戏源码审计）：奖励弹窗跳过改为委托原生 `skipReward` 命令并把游戏侧“奖励跳过流程已移除”的提示如实返回，不再静默返回 `REWARD_POPUP_NOT_OPEN`；奖励轻量契约移除游戏中已删除的队列成员后，查询/选择/领取重新可用，跳过保持明确不可用；`independentVehicleMode` 不再返回误导性的 `false`，改为 `null` + 不可用原因；平台写入隔离补丁改为按参数类型解析目标方法，未来出现重载不再抛 `AmbiguousMatchException` 而跳过补丁。
- 发布包：`payload/plugin` 不再携带 `.pdb` / `.xml`；`verify-release-assets.ps1` 增加 `payload/plugin` 与 `payload/bepinex` 必需文件校验，并拒绝插件符号与文档文件。
- QA 脚本：`run-autoplay-qa.ps1` 异常中止或超时后结束游戏进程、不再泄漏；截图前尝试前置游戏窗口，窗口未被前置时写出 `qa-screenshot-occluded.txt`；.NET SDK 版本探测失败不再被空值异常掩盖。
- CI / 发布：`release.yml` 的标签与输入版本号改为经 `env` 传值并用 `scripts/common.ps1` 校验，消除直接拼接 PowerShell 的注入风险；CI 与 Release 都预检全部 `scripts/*.ps1` 语法；`actions/cache` v5 → v6（其余 action 已是最新主版本）。
- 文档：重写 README 与 `docs/architecture.md`、`docs/safety.md`、`docs/release.md`；删除过期的 `docs/codex-handoff.md` 与 AGENTS 模板；校验链接、命令与路径。

### 0.6.76

- 游戏包报错日志：插件订阅 Unity 线程日志，把 Error/Exception/Assert 写入 `game-errors.log`；Host 按 ERROR 级别并入运行日志，5 秒内相同错误合并计数，文件 8 MiB 轮转。

### 0.6.75

- 战车目录获取重写，改为从运行时目录数据构建，不再依赖旧反射路径。

### 0.6.74

- 修复游戏重载后插件启动失败；重载后重新建立管道会话并重新激活校验。

### 0.6.73

- 统一桌面入口标识为装甲车头徽章（Manager、更新窗口、确认弹窗、Launcher/Host/Updater 程序图标）。

### 0.6.72

- 修复 Unity Editor 目录图标获取。

### 0.6.71

- Unity Editor 连接：Editor-only UPM 桥接包、实例登记、Host 回环访问、Edit/Play 两阶段校验。

### 0.6.70

- 更新关闭确认与 Host 完整退出：更新前等待 Manager 与游戏进程退出。

### 0.6.69

- 迁移到 Tailwind + daisyUI，修复工作台布局。

### 0.6.68

- 发布命名、界面精简与更新窗口握手；引入根目录启动器与 `manager\` 布局，作为当前发布布局基线。

更早版本见 git 历史与对应 `v*` 标签。
