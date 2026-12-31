# Golden Fixture 库与逐回路对账（Issue #33）

基线：`01f68ddcaf3e4c9d65b8b50f25baa294d24ec19c`（2026-12-15）。本文件说明
`tests/Fixtures/Golden/` 合成样本库、对账引擎、覆盖矩阵、变异验证与未验证项。
所有机台、回路、轴位、长度和预留都是为测试虚构的，**不含任何客户图纸/台账数据**。

## 1. 组成

| 路径 | 作用 |
| --- | --- |
| `tests/Fixtures/Golden/workbooks/machine-ledger.xlsx` | 合成台账：3 台机台 11 个数据行（其中 1 行回路名带删除线，按 D-002 被忽略），统一 `U_*` 表头 + `回路名称`，仅使用 `G-*` 机台命名空间 |
| `tools/GoldenFixtures/generate_workbook.py` | 上述工作簿的确定性生成脚本（openpyxl；需重新生成时运行 `python tools/GoldenFixtures/generate_workbook.py`） |
| `tests/Fixtures/Golden/golden-library.json` | 场景清单：每个场景的配置、CAD 事实（实测/预留/桥架/线管）、逐回路预期（身份、BOQ 材料、电缆预留拆分、DATA 字段、制图信息、设备列名）、整机覆盖预期、输出清单；可选旧记录/重复 U1U/手工表格对账段 |
| `tests/UNCAD.Tests/GoldenFixtureLibrary.cs` | JSON 的强类型视图（手写字段，随 JSON 同步） |
| `tests/UNCAD.Tests/GoldenFixtureTests.cs` | 对账引擎与测试（见 §4） |
| `tests/Fixtures/BOQ_Template.xlsx`（由 `BOQ_Template.xlsx` 随测试输出复制） | 真实 BOQ 模板，供端到端写盘/回读；`UNCAD.Tests.csproj` 把 Golden 目录与模板复制到测试输出 `Fixtures/` 下 |

预期值来源：原基线按 `AGENTS.md` / `docs/PROJECT_CONTEXT.md` 的已接受规则手算（电缆总长 =
实测 + 盘内/箱内 + 设备内 + 业主 3000；I-Line 3400/盘内、插座盘 1000/盘内、母线插接箱
500/箱内；设备内预留 <100mm 只提醒不阻断；固定清单映射；同名回路按身份键分列/分文件；
`U_` 台账解析与删除线排除；整机覆盖由 `CircuitMatcher` 判定）。预期不是从实现输出
自动快照生成；每次运行都做真实对账，失配即失败。

## 2. 场景覆盖矩阵

| 场景 id | 覆盖 | 关键断言 |
| --- | --- | --- |
| `standard-machine` | 标准机台 | 4 回路：I-Line 电盘 4.8 + 断路器 6.6、插座 8.3、母线插接箱 5.14、接地线 8.5；桥架 2.6 / 线管 3.3 / 软管 3.5·3.6；实测+盘内/箱内+设备+业主预留拆分与总长；BOQ/DATA 写盘回读；输出清单 |
| `multi-floor` | 多楼层 | 2F/1F、3F/2F、4F/3F 的制图信息「楼层」拼接与轴位；三回路 BOQ/DATA/输出 |
| `same-name-circuits` | 同名回路/不同上游 | `AC Rack` 两条上游分别成列 `AC Rack（上游 …）`、DATA 分行、PDF 名带上游；`LP` 保持唯一列名；BOQ 回读逐列核对 |
| `copied-frame-rebound` | 复制/搬场重绑 | 唯一回路名图框无可用身份键时按名称配对（`pairsByName=1`），整机仍完整；BOQ/PDF 正常 |
| `copied-stale-identity` | 复制框携带过期身份键 | 同名回路过期键不按名猜、不凑数：`complete=false`、`unresolvedCount=1`、`provisional=1`、`missingCount=0`；待确认框不进入 PDF 清单 |
| `ambiguous-label` | 同名旧框缺上游编号 | 待确认：`unresolvedCount=1`、`provisional=1`、`missingCount=1`；唯一 `LP` 正常配对/出 PDF；不猜测 |
| `missing-circuit` | 整机缺回路 | `M-03` 未画：`complete=false`、`certainMissing=["M-03 三层设备"]`、`missingCount=1`；U1PDF 按已画图框出 2 份 PDF，无 BOQ/DWG |
| `reserve-and-minimum` | 预留与设备内预留下限 | 母线插接箱 500 箱内；设备内 0 → 提醒、100 → 不提醒；总长 6.5 / 8.1；未画回路不靠预留“补齐” |
| `old-frame-v1` | 旧图框 v1 记录 | `FrameInfoJsonCodec.Parse` 读出 v1 身份/电缆/预留/软管字段不丢；身份键与台账行一致；序列化回读为 v2（`schemaVersion=2`）且身份不变。v1 的 `totalM` 不迁移（由下次写入按预留重算），因此 v1 解析后 `totalCableM` 为空 |
| `repeated-u1u` | 重复 U1U | `FrameInfoJsonRecordUpdater.Update`：`FilledUtc` 保留、`lastCommand=U1U`、设备内 2000→2500 重算总长 21.4、变更历史新增 `DeviceReserveMm`/`TotalCableM` 两条、旧 `substitutions[]` 保留；再次 U1U 身份与创建时间稳定 |
| `manual-table` | 手工表格 | `FillRowDiffBuilder.Build`：改量（1.2: 19.9→20.9）、保留（2.6、6.6）、新增（3.3/3.5/4.8）、移除手工行（`CUSTOM-01`）；手工行不被静默丢弃 |
| `batch` | 批量 | `G-STD`+`G-MULTI` 两台 7 回路一起规划；每机台独立 BOQ 文件与 DATA 行；输出清单按机台文件夹；两台整机状态均完整 |

## 3. 端到端输出与稳定契约

- 对 `writeOutputs` 场景，测试用真实 `BoqWorkbookWriter.Write` + `BOQ_Template.xlsx`
  在临时目录写出 `<root>/<machine>/[BOQ]<machine>.xlsx`，再回读：
  - `Sheet1`：设备列名集合、逐材料编码工程量（禁止计划外列/列缺失）；
  - `DATA`：逐回路 `电缆型号/电缆长度/软管直径/软管长度/材料行数/上游轴位/设备轴位/上游编号/领线长度`，
    并核对 DATA 行数。
- 输出清单由 `OutputLayout` + `BoqWorkbookWriter.BuildFileName` + `PdfExportNaming`
  计算：`<machine>/[BOQ]<machine>.xlsx`、`<machine>/<machine>.dwg`、
  `<machine>/<machine>_<回路>[_<上游>].pdf`。PDF 只核对**命名/数量/落位**等稳定契约，
  不比较二进制；真实 PDF 的 `%PDF-`/`%%EOF`、A3 页面、颜色与页数由 AutoCAD 真机
  `UNCAD_U1PDF_SELFTEST` 覆盖（见 `tests/UNCAD.CadIntegration/PdfExportSelfTestCommand.cs`）。
- 重复执行确定性由 `GoldenRun_RepeatingTheSameInputsIsStable` 验证（同一输入两次运行
  的对账序列化结果一致）。

## 4. 变异/反例与结果

`GoldenMutations_AreDetectedByReconciliation` 对基线结果注入 8 类偏差，均必须被对账
捕获（断言失配文本包含回路与字段）：

1. 工程量偏差：电缆 20.9→21.9；
2. 单位错误：插座 8.3 的 `个`→`套`；
3. 漏回路：删除 `C-03 母线回路` 的对账结果；
4. 身份错误：`C-01` 的身份键指向 `WRONG-UPSTREAM`；
5. 输出清单缺项：移除 `G-STD_C-01 主电源.pdf`；
6. DATA 漂移：`cableMeters` 写成 99.9；
7. 设备列名错误：`C-01 主电源（上游 错）`；
8. 整机状态翻转：`complete` 改为 `false`。

本机执行（Debug，Windows 10.0.26300，.NET Framework 4.8）：

```text
dotnet test tests\UNCAD.Tests\UNCAD.Tests.csproj --filter "FullyQualifiedName~GoldenFixtureTests"
已通过! - 失败: 0，通过: 7，已跳过: 0，总计: 7
```

7 项为：工作簿合成/解析、场景覆盖、逐回路对账、确定性、变异、同名分列/PDF 名、
同名待确认。该测试类只依赖 Core + 文件 I/O（不加载 AutoCAD 运行时），候选加入
`docs/HOSTED-TESTS.md` 的 PureBehavior tier；本轮**未改** `scripts/ci-local.ps1` 或
workflow（由 #21 工作包/维护者决定准入；需同步扩展允许列表并复跑 hosted 证据）。

后续分类见 [测试清单](../tests/test-tiers.json)。`GoldenFixtureTests` 已列入 `PureBehavior`。上面的候选说明和 7 项结果仅属原基线，不能作为新提交的托管运行记录。

## 5. 实际执行与未验证项（如实）

已执行：上述 7 项 xUnit；真实 `BOQ_Template.xlsx` 写盘/回读（标准、多楼层、同名、重绑、
批量场景）。

未在本轮由本项执行/验证：

- 真实 DWG 端到端（图框识别→统计文字→U1F/U1U 写表→U1S 导出）与 PDF 出图内容：
  由 AutoCAD 真机自检覆盖（`UNCAD_MIGRATION_SELFTEST`、`UNCAD_XFRAME_SELFTEST`、
  `UNCAD_U1DWG_SELFTEST`、`UNCAD_U1PDF_SELFTEST`；见 [图框自检记录](archive/XFRAME-SELFTEST.md)）；
  Golden 库提供的是同一批业务规则的纯 Core 对账与预期清单，不把 xUnit 通过冒充宿主通过。
- 宿主 GUI 交互（审阅窗口勾选、U1U 强制部分 BOQ 确认窗口、批量结果窗口）不在本项范围。
- `old-frame-v1` 的 v1 `totalM` 不迁移是当前实现的既成口径；本 Golden 明确锁定该行为，
  如产品希望 v1 总长进入历史，需要维护者新决定后再改预期。
