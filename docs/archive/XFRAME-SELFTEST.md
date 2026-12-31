# UNCAD_XFRAME_SELFTEST 修复与真机证据（Issue #38）

基线：`01f68ddcaf3e4c9d65b8b50f25baa294d24ec19c`（2026-12-15）。本文件记录
`tests/UNCAD.CadIntegration/XFrameMigrationSelfTestCommand.cs` 按当前迁移契约重写后的
判定口径与实机结果；`docs/KNOWN-ISSUES.md` 由维护者更新（建议文本见文末）。

## 背景与复现

原 `UNCAD_XFRAME_SELFTEST` 断言的是旧迁移行为：既有 BOQ 表必须被替换/删除，且
`XFrameMigrationService.Migrate` 返回的 `BoqTables` 必须为 1。现行
`XFrameMigrationService` 只在选集缺表时克隆，既有用户表原样保留；因此旧断言在
`result.BoqTables != 1` 处抛异常，且命令没有 try/catch/结果文件写入，控制台也无异常文本，
外部只看到非 PASS。

复现步骤（真实 AutoCAD 2022 Core Console）：

1. `run.ps1 -Command UNCAD_XFRAME_FIXTURE_SAVE`（环境变量
   `UNCAD_XFRAME_FIXTURE_OUT` 指定输出）生成只含"旧图框 `frame_20260812` +
   既有 13×6 用户 BOQ 表"的合成 DWG（由 `XFrameMigrationFixture` 构造，无客户数据）。
2. 用修复前的 `UNCAD_XFRAME_SELFTEST`（commit `01f68dd` 版本）对上述 DWG 运行：
   `run.ps1 -Command UNCAD_XFRAME_SELFTEST -InputDrawing <fixture.dwg>`。

实测结果：`AutoCAD integration test UNCAD_XFRAME_SELFTEST did not report PASS (exit code 1)`，
`结果文件内容：[]`，保留的 cadlog 在命令名之后无输出；与 `KNOWN-ISSUES` 记录一致。

## 重写后的断言（当前契约）

`XFrameMigrationFixture` 在模板副本的远端坐标带（6000000, 6000000）构造三张旧图框：

| 图框 | 定义 | 夹具 | 覆盖 |
| --- | --- | --- | --- |
| A | `frame_20260812` | 既有 13×6 用户 BOQ 表 + 既有 6 列制图信息表 + 旧属性 | 已有表保留、属性迁移、绘图信息写入、幂等 |
| B | `xframe_v2` | 无表、缺 `PROJECT_NAME` | 缺表才克隆、默认项目名、克隆表落位 |
| C | `xframe` | 无表 | 未提交事务回滚 |

逐项断言（23 条，正常模式全部 PASS）：

- `F0`/`F1`：三张夹具图框都被 `IsLegacyFrame` 识别；既有 BOQ 表 13×6 且不是制图信息表。
- `M1`：迁移计数 = 图框 2、新克隆 BOQ 表 1（仅 B）、新克隆制图信息表 1（仅 B）。
- `M2`/`M3`：A/B 升级为 `FRAME_20261119`、不再是旧图框、插入点与块变换不变。
- `M4`–`M6`：A 保留 `MACHINEID-DEVICE/POWER`、`CABLE_INFO` 与自定义 `PROJECT_NAME`；
  补齐 `INFO2`/`FRAMEINFO`；移除 `FRAMEINFO_JSON`/`BRIDGE_FRAME_INFO`，不出现新定义外属性。
- `M7`：B 保留属性值、补齐新属性、清理旧属性；`PROJECT_NAME` 缺失时回落默认名。
- `M8`/`M9`：A 的既有 BOQ 表保持同一句柄、未删除、行列数/行高/列宽/位置/全部 78 个单元格
  内容不变；选集仍指向该表。
- `M10`/`M11`：A 的既有制图信息表保持同一句柄，迁移本身不改其内容/几何。
- `M12`–`M15`：B 各克隆 1 张表；克隆表沿用模板行列几何并按图框变换落位；当前空间只新增
  这 2 张表。
- `M16`/`M17`：`CadDrawingInfoTableWriter.Write` 后 A/B 两表均写入楼层 `3F/2F`、日期
  `2026-09-03`；A 的手工列（制图/审核/版本）保留；两表行列几何与位置不变。
- `M18`/`M19`：重复迁移计数全 0，自定义 `PROJECT_NAME`、表句柄集合、既有 BOQ 表内容均不变。
- `M20`/`M21`：回滚事务内迁移确实执行（图框 1、BOQ 1、制图信息 1），回滚后 C 仍为旧定义、
  无残留表/属性。

## 实机结果

环境：Windows 10.0.26300，AutoCAD 2022 `24.1.0.0`，`accoreconsole.exe`；
输入图纸 `src/UNCAD/bin/Release/net48/Resources/XFrameTemplate.dwg`。

正常模式：`UNCAD AutoCAD integration: PASS`，`PASS 23 / FAIL 0`，结果
`=== 结果: PASS（23 条断言通过） ===`。

失败路径自证（`%UNCAD_XFRAME_SELFTEST_SABOTAGE%`；每次实际退出码 1、结果文件非 PASS）：

| 破坏模式 | 触发的 FAIL 断言 | 说明 |
| --- | --- | --- |
| `StaleRule` | `STALE-boq-must-be-replaced` | 追加 Issue #38 旧断言（既有表必须被替换/删除），按现行为 FAIL |
| `DropAttributeValue` | `M4-attributes-preserved-A` | 迁移后清空 `MACHINEID-DEVICE`，属性保留断言 FAIL |
| `SkipInfoWrite` | `M16-info-write-values` | 跳过制图信息写入，楼层/日期仍为夹具原值，写入断言 FAIL |
| `ResizeTable` | `M17-info-write-keeps-geometry` | 写后把列宽 9000 改为 9500，几何不变断言 FAIL |
| `MoveTable` | `M9-existing-boq-geometry`（并连带 `M19`） | 迁移后平移既有 BOQ 表 1000，位置不变断言 FAIL |

`StaleRule` 同时给出 `PASS 23 / FAIL 1`，即其余当前契约断言全部成立，仅旧断言失败。

复跑命令：

```powershell
# 正常（应 PASS）
powershell -NoProfile -ExecutionPolicy Bypass -File tests\UNCAD.CadIntegration\run.ps1 -Command UNCAD_XFRAME_SELFTEST
# 反例（应 FAIL，退出码 1；报告写到 UNCAD_XFRAME_SELFTEST_REPORT）
$env:UNCAD_XFRAME_SELFTEST_SABOTAGE = 'StaleRule'
$env:UNCAD_XFRAME_SELFTEST_REPORT = 'D:\wt\qa-golden\tmp\xframe-sabotage-StaleRule.txt'
powershell -NoProfile -ExecutionPolicy Bypass -File tests\UNCAD.CadIntegration\run.ps1 -Command UNCAD_XFRAME_SELFTEST
```

`run.ps1` 的默认输入图纸对 `UNCAD_XFRAME_SELFTEST` / `UNCAD_XFRAME_FIXTURE_SAVE` 改为
`Resources\XFrameTemplate.dwg`（与其他自带合成夹具的自检一致；不再依赖客户图纸
`UNCAD.dwg`）。该自检不是发布门禁；发布门禁仍为 `UNCAD_PERF_SMOKE` 与
`UNCAD_MIGRATION_SELFTEST`（本次基线运行 `UNCAD_MIGRATION_SELFTEST` 为 PASS）。

## 建议的 `KNOWN-ISSUES` 修改文本（由维护者落盘）

删除 `docs/KNOWN-ISSUES.md` 中 `Deferred` 下以
"`UNCAD_XFRAME_SELFTEST` (tests/UNCAD.CadIntegration, not a release gate)" 开头的整段
（第 19–28 行），因为过时断言已按当前迁移契约重写并在 AutoCAD 2022 真机复验通过；
可替换为一句指向本文件的说明：

> `UNCAD_XFRAME_SELFTEST` is not a release gate; it now verifies the current migration
> contract (existing user tables retained, tables cloned only when missing, frame identity
> and attribute migration, drawing-info write) and its negative paths were re-run on
> AutoCAD 2022. See [docs/XFRAME-SELFTEST.md](https://github.com/sumce/UNCAD/blob/c3bcfb89bb78cfe76852c87041bdc345ac78d1b8/docs/XFRAME-SELFTEST.md). Release gates remain `PERF_SMOKE` and
> `MIGRATION_SELFTEST`.
