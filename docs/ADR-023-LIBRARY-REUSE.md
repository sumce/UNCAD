# ADR-023: SQLite 与 JSON 库复用边界（#23）

- 状态：**accepted（2026-12-15，保留现状，不迁移）**。决定：继续使用
  `WindowsSqlite` 手写 P/Invoke（Windows `winsqlite3.dll`）和
  `JavaScriptSerializer`；不新增生产依赖、不改生产 SQL、协议、CAD、授权或发布
  包内容；`Microsoft.Data.Sqlite.Core`、`SQLitePCLRaw`、`Newtonsoft.Json` 仅作为
  `tools/LibraryReusePoc` 的研究候选保留。
- 审计基线：`32aa2a1`（原研究）；定稿证据基于 `01f68dd`（2026-12-15）。后续
  docs-only `main` 不影响本决定。
- 范围：AutoCAD 2022 / .NET Framework 4.8 / x64。本 ADR 不替换工程规则、图框
  识别、CAD 事务、几何容差或授权边界，也不把领域 codec 强行抽成通用框架。
- 证据性质：PoC 在 Windows x64 / net48 实测 + 历史形状 golden fixtures +
  生产 codec 回归（`LibraryReuseHistoricalFixturesTests`）+ 依赖图/大小实测 +
  未实测项的明确 reasoning。未实测项列在第 4 节，不当作已验收。

## 1. SQLite

|候选|增量及维护|风险与结论|
|---|---|---|
|现有 `WindowsSqlite`|零额外托管库；Windows 维护 `winsqlite3`；自维护 14 个 P/Invoke 声明和两类句柄|当前实现：无自动池、UTF-16、错误及释放行为由本仓库控制；已在生产与快照一致性（#10/#11）上使用。**保留。**|
|`SQLitePCLRaw.core` + `provider.winsqlite3` 3.0.5|两个托管包；netstandard2.0，可供 net48 解析；同一 Windows SQLite，无需额外 native SQLite|可复用安全句柄及 UTF-8 封送；仍需管理返回码、SQL、绑定及事务；provider 是进程级静态状态，版本冲突必须实测。**本次不采用。**|
|`Microsoft.Data.Sqlite.Core` 10.0.13 + 上述 provider|多一个托管 ADO.NET 驱动；含 netstandard2.0 资产；依赖 SQLitePCLRaw.core|能减少连接/命令/读者样板；默认池、超时、事务、参数、异常及空值语义不同。**本次不采用。**|

版本为研究钉住值，不是“最新版本”声明或生产批准。SQLitePCLRaw 及
Newtonsoft.Json 的维护/SLA、NuGet 漏洞、传递依赖版本、许可和 Windows 支持
矩阵若将来迁移须单独复核。不得引入默认 `Microsoft.Data.Sqlite` 包（默认
`bundle_e_sqlite3`），亦不得向生产目录复制另一份 SQLite native DLL。

源码依据（仍成立）：

- `src/UNCAD/Core/Excel/WindowsSqlite.cs`：open16/prepare16/bind_text16 保留
  Unicode；busy timeout 5000ms；null 文本为 ""；Int64 保留；Reset 同时清参数；
  sqlite3_finalize 错误会抛出；close_v2 返回码未检查。ADO.NET 默认异常及池化
  不同，不能无测试替代。open16 并非显式只读打开；候选 `ReadOnly` 是独立能力
  实验，不能改变现有业务读取/迁移行为。
- `MachineWorkbookSnapshotStore.cs`：ReadTransaction 的 BEGIN/COMMIT/ROLLBACK；
  Refresh/Remove 的 BEGIN IMMEDIATE 与写门禁、schema 初始化及分批绑定。#10/#11
  的读取代次一致性及最后成功快照语义优先于 API 简化；不以两条独立连接替换
  同一事务。
- `build.ps1`：显式 bundle payload 文件清单；引入托管包也会影响复制、安装、
  许可与回滚。不能按 nupkg 下载大小当作真实产品增量。

### 1.1 PoC 实测（Windows x64 / net48）

2026-12-15 在本机（Windows 10.0.26300 x64，AutoCAD 2022 已安装，.NET SDK
11.0.100，PowerShell 7.7.1）重新运行扩展后的 PoC：`SQLite version number:
3053004`（Windows `winsqlite3.dll` 3.53.4）。SQLite 探针全部 **MATCH**：

- raw Unicode、raw 只读写入拒绝；ADO.NET Unicode/整数、ADO.NET null 适配；
- ADO.NET 回滚对旧连接不可见；busy 写入拒绝（约 1.1 s）；失败后行数一致；
- ADO.NET 只读连接写入拒绝；
- 旧 schema 探针（无 `batch` 列，由 baseline 写入、候选读取）：Unicode/列值、
  “无 batch 列”识别、`ALTER TABLE ... ADD COLUMN batch` 默认值均 MATCH。
  真实 `MachineWorkbookSnapshotStore` 的迁移语义由
  `MachineWorkbookSnapshotStoreTests.RefreshRows_MigratesLegacySnapshotWithoutBatchColumn`
  在完整 xUnit 套件中验证（本轮全量 2126 通过）。

### 1.2 依赖与大小实测（2026-12-15）

`dotnet list tools/LibraryReusePoc/LibraryReusePoc.csproj package --include-transitive`：

- 候选直接包：`Microsoft.Data.Sqlite.Core` 10.0.13、`SQLitePCLRaw.core` 3.0.5、
  `SQLitePCLRaw.provider.winsqlite3` 3.0.5、`Newtonsoft.Json` 13.0.3；
- 候选传递包：`System.Buffers` 4.6.1、`System.Memory` 4.6.3、
  `System.Numerics.Vectors` 4.6.1、`System.Runtime.CompilerServices.Unsafe` 6.1.2。
- 生产当前解析：`System.Buffers` 4.5.1、`System.Memory` 4.5.5、
  `System.Numerics.Vectors` 4.5.0、`System.Runtime.CompilerServices.Unsafe` 4.5.3；
  `Newtonsoft.Json` 13.0.3 已在生产依赖图中（Docnet/BatchPlot 等），不是新增
  程序集。
- 新增托管程序集（未压缩，netstandard2.0）：`Microsoft.Data.Sqlite.dll`
  175,968 B、`SQLitePCLRaw.core.dll` 51,712 B、
  `SQLitePCLRaw.provider.winsqlite3.dll` 40,448 B，合计 **268,128 B（约
  262 KiB）**。provider 包只有 `lib/netstandard2.0` 托管 DLL，**没有**
  `e_sqlite3`/`sqlite3` native 资产；PoC 输出目录仅这 3 个 SQLite 相关 DLL。
- 传递包版本上移（net461/net462 资产）：System.Memory 142,240 → 145,200 B
  (+2,960)；System.Buffers 20,856 → 23,816 B (+2,960)；System.Numerics.Vectors
  115,856 → 110,344 B (−5,512)；System.Runtime.CompilerServices.Unsafe
  16,768 → 19,256 B (+2,488)；净约 **+2,896 B**。
- 合计粗略未压缩增量约 **271,024 B（约 265 KiB）**；这是按当前资产估算的
  研究值，不是安装包/压缩后增量。实际 net48 资产选择、ZIP 压缩增量、是否
  需要 app.config binding redirect 以及与其他插件的版本统一，均未在真实
  AutoCAD 宿主中验证（见第 4 节）。

## 2. JSON

限定统计范围为 #23 指出的三个位置（非全仓）。

|低层重复点|数量|差异|
|---|---:|---|
|`JavaScriptSerializer` 实例 / 序列化 / 反序列化入口|各 3|ConfigShare 设置 `MaxJsonLength=8 Mi` 字符；其余默认|
|同策略整数读取 `ReadInt`|2（ConfigShare、OperationLog）|缺失/null/转换失败为 0，InvariantCulture，可单独评估共享|
|字符串读取/转换 helper|2 个（ConfigShare.ReadString、FrameInfo.Get），另 OperationLog 有 4 个内联必需文本字段|ConfigShare exact key + invariant；FrameInfo OrdinalIgnoreCase + 当前 culture + fallback；OperationLog 必需键缺失时整行丢弃、null 转空|
|专用转换 helper|4 类（FrameInfo.Raw/FirstOf、OperationLog.ReadLong/ReadStrings）|大小写别名顺序、64 位整数、数组/单值回退均有独立语义，不属于同策略重复|

仅 `ReadInt` 这一对可视为直接同策略重复；三个 serializer 不等于三个领域
codec 可以合并。应保持协议：

- **ConfigShare**：按 Ordinal 排序 `items`，固定字段构造顺序、UTF-8 无 BOM，
  SHA-256 计算的是序列化字节；Unicode 转义、空值、日期、数字和字段次序变化
  可使旧码校验失败。保留 v1 已知版本及限制、ConfigShareService 白名单，不
  改变授权数据边界。
- **FrameInfo**：v1/v2、大小写兼容、别名、全键输出、字符串数字、6000 字符
  上限与裁剪顺序（20 条 history、12 条 substitution）。不改变 D-040/D-056/
  D-057/D-060。
- **OperationLog**：JSONL、ISO 时间、必需键缺失/损坏行跳过、可选数值默认、
  路径数组兼容单值、UTF-8 无 BOM；日志失败不得影响命令。
- **Newtonsoft.Json 13.0.3** 已用于 BatchPlot；候选须 `DateParseHandling.None`，
  不能假定默认日期解析、数字类型或转义等价；不得启用 `TypeNameHandling`；
  需要限制输入深度/大小并保持既有安全边界。生产主项目若采用需显式声明依赖，
  并测试 acad.exe 与其他插件的同名程序集版本及加载次序；独立 exe 的 binding
  redirects 不是宿主证据。

### 2.1 JSON 兼容性实测（2026-12-15，退出码 2）

PoC 以同一批 JSON 文本比较旧 `JavaScriptSerializer` 与新 `Newtonsoft.Json`
（`DateParseHandling.None`）的规范表示与旧 reader roundtrip。**8 项 DIFF**
（均为“迁移阻断”而非测试设施错误）：

- ConfigShare 规范化 SHA-256 不同（合成与历史 golden 各 1 项）：新 writer
  生成的 checksum 与旧解码器期望不一致；新 code 不能被旧解码器接受；
- JSONL 字节表示不同（合成 1 项 + 历史 golden row 1 1 项；`<`/`>` 等转义）；
- `number-null-case` 的字节表示及旧 reader roundtrip 不同；
- `escaping` 的字节表示不同；
- 其余探针 MATCH：`frame-v1`/`frame-v2` 字节及 roundtrip；`escaping`/`jsonl`
  的旧 reader roundtrip；历史 ConfigShare v1 解码/校验/items；历史
  `frameinfo` v1 flat、v1 casefold、v2（无 `substitutions`）的字节表示与
  roundtrip；历史 JSONL row 2 字节/roundtrip；损坏 JSONL 行被双方拒绝。

结论：即使底层解析能力可复用，ConfigShare 的字节级 checksum 契约和 JSONL
字节表示并不能由 Newtonsoft.Json 无改动替代；迁移必须重写 writer 的字节
契约并逐项验证，收益不足以支撑风险。

### 2.2 历史 golden fixtures（2026-12-15 冻结）

位于 `tools/LibraryReusePoc/fixtures/`，来源与“合成/非客户数据”声明见该目录
`README.md`：

|文件|内容|来源|
|---|---|---|
|`configshare-v1-historical.json`|冻结的 Base64 v1 分享码 + 期望 items/checksum|用 `41cc20e`（2.10.0，引入 Base64 分享）的 `ConfigShareCodec` 编码；编码器字节在 `01f68dd` 未变，仅 3.2.0.6 放宽旧版本接受|
|`frameinfo-v1-flat-historical.json`|v1 扁平载荷（旧 `timestampUtc/command/before/after/note`）|仓库历史兼容测试载荷|
|`frameinfo-v1-casefold-historical.json`|仅 PascalCase 键的最小 v1 载荷|仓库历史兼容测试载荷|
|`frameinfo-v2-pre-substitutions-historical.json`|无 D-060 `substitutions` 的 v2 全段载荷|按 3.6.0 文档化形状重构（合成值）|
|`operationlog-historical.jsonl`|2 条有效行（含旧单值 `outputPaths`）+ 1 条损坏行|JSONL 契约自 2.10.0 未变（`OperationLog.cs` 无 diff）；合成值|

`tests/UNCAD.Tests/LibraryReuseHistoricalFixturesTests.cs` 用真实生产
`ConfigShareCodec`、`FrameInfoJsonCodec`、`OperationLog` 读取同一批 fixture
（5 项测试通过）；PoC 只做 JSON 表示/往返与提供者行为比较。历史真实客户
DWG 中提取的 v1/v2 载荷**没有**获得（客户数据不可提交），以仓库历史兼容
载荷冻结 fixture + 现有 v1/v2 测试 + release 真机自检代替（见第 4 节）。

## 3. 隔离 PoC 与运行方式

见 `tools/LibraryReusePoc/`（不加入 slnx、生产项目或发布流程；fixtures 随
构建输出复制）。Windows x64 安装 .NET Framework 4.8 Developer Pack 与支持
C# 13 的 SDK 后，在仓库根目录执行：

```powershell
dotnet restore tools/LibraryReusePoc/LibraryReusePoc.csproj
dotnet build tools/LibraryReusePoc/LibraryReusePoc.csproj -c Release --no-restore
& .\tools\LibraryReusePoc\bin\Release\net48\LibraryReusePoc.exe
$LASTEXITCODE
dotnet list tools/LibraryReusePoc/LibraryReusePoc.csproj package --include-transitive
dotnet list tools/LibraryReusePoc/LibraryReusePoc.csproj package --vulnerable --include-transitive
```

0 表示本次有限探针未观察到差异；2 表示发现兼容差异（不得忽略）；1 或其他
非零表示环境/执行失败。不得把 0 当成迁移验收。程序只在随机临时目录写入
合成数据库并删除；链接真实 baseline SQLite 和 ConfigShare 源码；不访问客户
数据、不上传、不接触 CAD。PoC 结果不是 AutoCAD 宿主证据。

运行记录：

- 2026-12-14（维护者本机，原 PoC）：restore/build 0 错误；运行退出码 **2**；
  SQLite 全部 MATCH；JSON 6 项 DIFF；frame v1/v2 与多数历史 JSONL 往返 MATCH。
- 2026-12-15（本轮，扩展 PoC）：restore/build 0 错误；运行退出码 **2**；
  SQLite 含旧 schema 探针全部 MATCH（第 1.1 节）；JSON 8 项 DIFF（第 2.1 节）；
  历史 fixtures 结果见第 2.1/2.2 节；`dotnet list ... --vulnerable` 未在本轮
  执行（迁移前置条件，见第 4 节）。

## 4. 验收状态与未实测项

|验收项目|本轮证据|状态|
|---|---|---|
|Unicode 路径/参数、读取旧格式、null/Int64、只读、回滚、busy、旧 schema|PoC 全部 MATCH；`MachineWorkbookSnapshotStoreTests` 全量通过|**已实测**|
|错误/释放|busy/回滚/只读/失败后行数/临时文件删除可测部分已覆盖；prepare/bind/step/finalize 多故障路径、反复开关连接未穷举|部分实测；余项 acceptance reasoning（保留现状，不迁移）|
|真实旧快照及并发一致性|旧 schema 提供者级迁移 MATCH；既有迁移测试通过；同代多线程读/刷新、真实旧版本 DB 副本未在 PoC 重测|部分实测；余项 acceptance reasoning + 保留 #10/#11 实现与现有测试|
|依赖/大小|包图、DLL 字节与传递版本上移已实测（第 1.2 节）；压缩包增量、net48 实际选型、binding redirect 未测|部分实测；压缩/宿主部分 acceptance reasoning|
|性能|仅 baseline 指示值（1000 插入约 35 ms；busy 约 1.1 s）；候选同机基准、1k/10k/100k 分布、峰值内存未测|**未实测**；保留现状不需要候选基准；迁移前置条件|
|JSON golden|仓库历史形状 fixtures + 生产 codec 测试 + PoC 表示/往返已实测；真实客户 DWG 提取物、真实配置码/JSONL 采集未获得|已用可提交历史形状实测；真实客户样本 acceptance reasoning|
|宿主|AutoCAD 2022 已安装但未把候选装入 acad.exe；clean profile/插件先后加载/程序集版本与绑定/包体/自检未执行|**未实测**；保留现状无新增宿主风险；迁移前置条件|
|迁移 writer 契约|ConfigShare 规范 SHA-256、JSONL 字节表示已确认会变|**已证明不兼容**；若迁移需先重写并验证 writer|

明确列为 **acceptance reasoning（接受为推理/保留，不声称实测）** 的残留项：
真实客户历史 DWG 载荷、acad.exe 宿主装载与插件版本冲突、同代并发/真实旧
快照压力、多故障 SQLite 异常路径、完整性能基准、压缩后包增量、NuGet 漏洞
扫描。它们不是“已通过”，只是对“保留现状”的决定不构成新增风险；若将来
提出迁移，必须逐项实测通过。

## 5. 决策与复审门槛

**决定：保留 `WindowsSqlite` 和 `JavaScriptSerializer`；不新增生产依赖，不改
领域 codec，不迁移业务 SQL。** 理由：

1. 真正可直接复用的 JSON 低层转换仅 `ReadInt` 一对；三个领域 codec 的协议
   与字节契约（尤其 ConfigShare SHA-256 与 JSONL 字节）已被实测证明不能由
   Newtonsoft.Json 直接替换。
2. SQLite 的收益是连接/命令样板减少，但业务 SQL、快照一致性和旧 schema 迁移
   仍由本仓库维护；候选还带来传递依赖版本上移（System.* 4 个包）与宿主
   版本冲突的未知量。
3. 未证明可量化的维护收益；依赖与兼容风险（真实 acad.exe 加载、包增量、
   绑定重定向）尚未实测；保留现状是保守且可回滚成本最低的选择。
4. 本决定不表示现有实现无缺陷或候选不可用；若未来有明确维护收益，按第 5.1
   节门槛单独评估。

### 5.1 重新评估/迁移前置条件

- 维护者明确认为维护收益可量化，并接受增量大小与性能预算；
- 全部契约（尤其 ConfigShare SHA-256、JSONL 字节、frameinfo v1/v2 与
  #10/#11）零回退；必要时重写兼容 writer；不得启用 `TypeNameHandling`；
- 真实 AutoCAD 2022 clean profile 及常用插件先/后加载，记录实际程序集
  位置/版本；U1DATA/U1SET/U1F/U1U/U1S/XSTS/XLAYOUT 与迁移自检通过；
- 全量 xUnit、包内容/大小、安装/许可/回滚、压缩增量、性能基准与 NuGet 漏洞
  扫描通过；独立 PR、可回滚；不引入默认 native bundle。

### 5.2 流程

原研究 PR #26 已合并；本 ADR 由 2026-12-15 的复核 PR 定稿。该 PR 修改
`tools/LibraryReusePoc`、`tests` 与 docs；按 D-032，版本推进由维护者在集成
时统一处理（本任务不触碰共享版本文件），文档/工具改动是否单独推进第四段
由维护者按 D-064 判断。本文不关闭 #23 之外的事项；#23 的关闭与发布证据由
维护者确认。

## 参考

- [Microsoft.Data.Sqlite 自定义 SQLite](https://learn.microsoft.com/zh-cn/dotnet/standard/data/sqlite/custom-versions)
- [Microsoft.Data.Sqlite.Core 10.0.13](https://packages.nuget.org/packages/Microsoft.Data.Sqlite.Core/10.0.13)
- [SQLitePCLRaw provider 3.0.5](https://packages.nuget.org/packages/SQLitePCLRaw.provider.winsqlite3/3.0.5)
- [SQLitePCLRaw core 3.0.5](https://www.nuget.org/packages/SQLitePCLRaw.core/3.0.5)
- [Newtonsoft.Json 13.0.3](https://www.nuget.org/packages/Newtonsoft.Json/13.0.3)
- [EF Core 发布及支持规划](https://learn.microsoft.com/en-us/ef/core/what-is-new/index)
