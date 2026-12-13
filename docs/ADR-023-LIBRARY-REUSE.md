# ADR 提案：SQLite 与 JSON 库复用边界（#23）

- 状态：提议，保留现状；PoC 已在维护者本机运行（2026-12-14，Windows x64 / net48：SQLite 探针全部 MATCH，JSON 有 6 项兼容差异），迁移仍未通过验收，禁止据此宣称可迁移；历史 fixtures、依赖大小/性能与 AutoCAD 宿主装载待补。
- 审计基线：`32aa2a1c76dbbf7a2e3ec943e59b3775ca0fb029`。
- 范围：AutoCAD 2022 / .NET Framework 4.8 / x64；不变更生产 SQL、协议、CAD、授权、发布依赖。

## 1. SQLite

|候选|增量及维护|风险与结论|
|---|---|---|
|现有 WindowsSqlite|零额外托管库；Windows 维护 winsqlite3；自维护 14 个 P/Invoke 声明和两类句柄|当前默认，已服务快照；无自动池，UTF-16，错误及释放行为由本仓库控制|
|SQLitePCLRaw.core + provider.winsqlite3 3.0.5|两个包及其传递依赖；netstandard2.0，可供 net48 解析；同一 Windows SQLite，无需额外 native SQLite|可复用安全句柄及 UTF-8 封送；仍需管理返回码、SQL、绑定及事务；provider 为进程共享状态，版本冲突必须实测|
|Microsoft.Data.Sqlite.Core 10.0.13 + 上述 provider|多一个托管 ADO.NET 驱动；该包含 netstandard2.0 资产、依赖 SQLitePCLRaw.core >=2.1.13；显式选择 3.0.5|能减少连接、命令、读者管理；默认池、超时、事务、参数、异常及空值语义不同；禁用池并验证，不因可恢复 NuGet 就认定宿主可装载|

版本为研究钉住值，不是最新版本声明或生产批准。EF Core 10 发布系列的维护窗口至 2028-11-10；这不等同于对 SQLitePCLRaw 3.x 或 net48 宿主的支持承诺。Windows SQLite 版本和安全更新由目标 OS 决定。SQLitePCLRaw 及 Newtonsoft.Json 的维护/SLA、NuGet 漏洞、传递依赖版本、许可和 Windows 支持矩阵在迁移 PR 中单独复核。不得引入默认 Microsoft.Data.Sqlite 包（默认 bundle_e_sqlite3），亦不得向生产目录复制另一份 SQLite native DLL。

源码依据：

- `src/UNCAD/Core/Excel/WindowsSqlite.cs`：open16/prepare16/bind_text16 保留 Unicode；busy timeout 5000ms；null 文本为 ""；Int64 保留；Reset 同时清参数；sqlite3_finalize 错误会抛出；close_v2 返回码未检查。ADO.NET 默认的异常及池化不同，不能无测试替代。open16 并非显式只读打开；候选 ReadOnly 是独立能力实验，不能改变现有业务读取/迁移行为。
- `MachineWorkbookSnapshotStore.cs`：ReadTransaction 的 BEGIN/COMMIT/ROLLBACK；Refresh/Remove 的 BEGIN IMMEDIATE 与写门禁、schema 初始化及分批绑定。#10/#11 的读取代次一致性及最后成功快照语义优先于 API 简化；不以两条独立连接替换同一事务。
- `build.ps1`：明确 bundle payload 文件清单；引入托管包也会影响复制、安装、许可与回滚。不能按 nupkg 下载大小当作真实产品增量。

## 2. JSON

限定统计范围为 #23 指出的三个文件（非全仓）。

|低层重复点|数量|差异|
|---|---:|---|
|JavaScriptSerializer 实例 / 序列化 / 反序列化入口|各 3|ConfigShare 设置 MaxJsonLength=8 Mi 字符；其余默认|
|同策略整数读取 ReadInt|2（ConfigShare、OperationLog）|缺失/null/转换失败为 0，InvariantCulture，可单独评估共享|
|字符串读取/转换 helper|2 个（ConfigShare.ReadString、FrameInfo.Get），另 OperationLog 有 4 个内联必需文本字段|ConfigShare exact key + invariant；FrameInfo OrdinalIgnoreCase + 当前 culture + fallback；OperationLog 必需键缺失时整行丢弃、null 转空|
|专用转换 helper|4 类（FrameInfo.Raw/FirstOf、OperationLog.ReadLong/ReadStrings）|大小写别名顺序、64 位整数、数组/单值回退均有独立语义，不属于同策略重复|

仅 ReadInt 这一对可视为直接同策略重复；三个 serializer 不等于三个领域 codec 可以合并。应保持协议：

- ConfigShare：按 Ordinal 排序 items，固定字段构造顺序、UTF-8 无 BOM，SHA-256 计算的是序列化字节；Unicode 转义、空值、日期、数字和字段次序变化可使旧码校验失败。保留 v1 已知版本及限制、ConfigShareService 白名单，不改变授权数据边界。
- FrameInfo：v1/v2、大小写兼容、别名、全键输出、字符串数字、6000 字符上限与裁剪顺序（20 条 history、12 条 substitution）。不改变 D-040/D-056/D-057/D-060。
- OperationLog：JSONL、ISO 时间、必需键缺失/损坏行跳过、可选数值默认、路径数组兼容单值、UTF-8 无 BOM；日志失败不得影响命令。
- Newtonsoft.Json 13.0.3 已用于 BatchPlot，build.ps1 已列 Newtonsoft.Json.dll；候选采用 DateParseHandling.None，不能假定默认日期解析、数字类型或转义等价。不要启用 TypeNameHandling；需要限制输入深度/大小并保持既有安全边界。生产主项目若采用需显式声明依赖，并测试 acad.exe 与其他插件的同名程序集版本及加载次序；独立 exe 的 binding redirects 不是宿主证据。

## 3. 隔离 PoC

见 `tools/LibraryReusePoc/`（不加入 slnx、生产项目或发布流程）。Windows x64 安装 .NET Framework 4.8 Developer Pack 与支持 C# 13 的 SDK 后，在仓库根目录执行：

```powershell
dotnet restore tools/LibraryReusePoc/LibraryReusePoc.csproj
dotnet build tools/LibraryReusePoc/LibraryReusePoc.csproj -c Release --no-restore
& .\tools\LibraryReusePoc\bin\Release\net48\LibraryReusePoc.exe
$LASTEXITCODE
dotnet list tools/LibraryReusePoc/LibraryReusePoc.csproj package --include-transitive
dotnet list tools/LibraryReusePoc/LibraryReusePoc.csproj package --vulnerable --include-transitive
```

0 表示本次有限探针未观察到差异；2 表示发现兼容差异（不得忽略）；1 或其他非零表示环境/执行失败。不得把 0 当成迁移验收。程序只在随机临时目录写入合成数据库并删除；链接真实 baseline SQLite 和 ConfigShare 源码；不访问客户数据、不上传、不接触 CAD。合成 frame/JSONL 仅比较 JSON 表示与旧 parser roundtrip，不调用领域 codec，不是假冒历史 golden fixtures。

|验收项目|PoC / 后续验证|当前状态|
|---|---|---|
|Unicode 路径/参数、读取旧格式、null/Int64、只读、回滚、busy|合成库由 baseline 写、两候选读；ADO.NET 回滚/锁竞争、只读测试；候选显式关闭池|代码已提供，未执行|
|错误/释放|失败后再读、临时文件删除；补 prepare/bind/step/finalize 多故障路径与反复打开关闭；保留原异常信息|部分探针，未执行|
|真实旧快照及并发一致性|用脱敏旧版本数据库副本（含缺列升级）和现有 MachineWorkbookSnapshotStoreTests；两线程/进程重复刷新与读取同代 header/aliases/rows；刷新失败保留原快照|待补/待执行|
|依赖/大小|保存各独立候选的 project.assets.json、DLL/许可证清单、压缩及解压增量；以干净基线 build.ps1 产物对比；确认无 e_sqlite3 或其他 native SQLite|待执行；本 PoC 合并候选依赖，不能用其总大小归因|
|性能|同机同 OS/SQLite 版本，独立目录、禁池/相同超时、相同 SQL/参数、预热后分别重复 30 次；1k/10k/100k 行批写与查询，报告中位数/p95/峰值内存；现有探针只输出 baseline 耗时和 busy 等待，不是候选基准|待执行|
|JSON golden|固定历史分享码及 SHA256、脱敏 DWG 提取的 v1/v2 FRAMEINFO、历史 JSONL；双方读写、字段顺序、Unicode/大小写、缺失/null、日期、数字、超限及损坏数据；zh-CN/en-US 两 culture，已有 ConfigShareTests、FrameInfoJsonCodecTests、OperationLogTests|合成样例及 baseline config 往返已编码，历史数据/执行待补|
|宿主|AutoCAD 2022 clean profile 及常用插件先/后加载，记录实际程序集位置/版本；U1DATA/U1SET/U1F/U1U/U1S/XSTS/XLAYOUT 和迁移自检；验证包内容/大小、全量测试与回滚|待真机执行|

### PoC 运行记录（2026-12-14，维护者 Windows x64 / net48）

`dotnet restore` / `dotnet build tools/LibraryReusePoc` 均通过（0 错误），随后运行
`LibraryReusePoc.exe`，退出码 **2**（按程序约定：发现兼容差异，不得忽略）：

- SQLite：Unicode 读写、只读写入拒绝、ADO.NET 整数/NULL 适配、回滚可见性、busy 写入
  拒绝（约 1.1 s）及失败后行数一致，全部 MATCH；
- JSON：config 规范化 SHA-256、旧 decoder 读取新 config、JSONL 字节表示、number/null
  等 6 项 DIFF（合成样例）；
- frame v1/v2 与多数 JSONL 历史读取往返 MATCH。

结论不变：保留现有 WindowsSqlite / JavaScriptSerializer，不迁移；上述差异说明即使
低层能力可复用，领域 codec 的字节级契约仍需逐项验证。

## 4. 决策与复审门槛

目前保留 WindowsSqlite 和 JavaScriptSerializer；不新增生产依赖，不改领域 codec。原因：可直接复用的 JSON 转换仅一对，SQLite 业务 SQL/快照一致性仍需本仓库维护，而依赖装载/协议兼容与收益尚未用实测证明。此为保守提案，不代表现有实现无缺陷或候选不可用。

只有在全部契约（特别是 SHA-256 与 #10/#11）零回退、真实 AutoCAD 装载/包验证及全量测试通过后，再由维护者评估可量化的维护收益、增量大小及性能预算；无充分收益则继续保留。候选迁移必须独立 PR、可回滚、不引入默认 native bundle。未完成项不关闭 #23。

D-032 对 docs/工具变更也要求第四段推进。本研究 PR 暂为 draft，不触碰共享版本文件；由维护者协调下一次补丁推进或明确批准例外，避免与 #20 等并发任务冲突。

## 参考

- [Microsoft.Data.Sqlite 自定义 SQLite](https://learn.microsoft.com/zh-cn/dotnet/standard/data/sqlite/custom-versions)
- [Microsoft.Data.Sqlite.Core 10.0.13](https://packages.nuget.org/packages/Microsoft.Data.Sqlite.Core/10.0.13)
- [SQLitePCLRaw provider 3.0.5](https://packages.nuget.org/packages/SQLitePCLRaw.provider.winsqlite3/3.0.5)
- [SQLitePCLRaw core 3.0.5](https://www.nuget.org/packages/SQLitePCLRaw.core/3.0.5)
- [Newtonsoft.Json 13.0.3](https://www.nuget.org/packages/Newtonsoft.Json/13.0.3)
- [EF Core 发布及支持规划](https://learn.microsoft.com/en-us/ef/core/what-is-new/index)
