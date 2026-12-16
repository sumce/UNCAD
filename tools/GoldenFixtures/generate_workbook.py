"""Generate the synthetic golden machine ledger workbook (Issue #33).

No customer data: every machine, circuit, axis and cable below is invented for
the golden reconciliation tests. The generated file is committed at
tests/Fixtures/Golden/workbooks/machine-ledger.xlsx and is byte-stable enough
for deterministic fixtures (same content each run; zip timestamps are the only
variance, so re-run only when the scenario rows change).

Usage:
    python tools/GoldenFixtures/generate_workbook.py
"""
from pathlib import Path

from openpyxl import Workbook
from openpyxl.styles import Font

HEADERS = [
    "U_区域", "U_机台ID", "回路名称", "U_批次", "U_序号", "U_电缆型号",
    "U_上游编号", "U_配电信息", "U_软管直径", "U_上游类型", "U_设备楼层",
    "U_设备轴位", "U_上游轴位", "U_上游楼层", "U_厂务开关", "U_电缆长度",
]

# Same order as HEADERS. The last row carries a strikethrough circuit name
# (D-002), which the reader must exclude from the parsed rows.
ROWS = [
    ["LAB", "G-STD", "C-01 主电源", "B1", "01", "ZB-YJV-4*2.5",
     "3N-11B1A-PP-02", "N480 3P4W 3P200A", "", "I-Line盘", "3F",
     "3/T", "2/T", "2F", "QF-01", "32.5"],
    ["LAB", "G-STD", "C-02 插座箱", "B1", "01", "ZB-YJV-3*4",
     "3N-11B1A-PP-02", "N208 3P4W 3P20A", "", "插座盘", "2F",
     "2/A", "1/A", "1F", "QF-02", ""],
    ["LAB", "G-STD", "C-03 母线回路", "B1", "01", "ZB-YJV-4*16",
     "3N-21C3A-PP-05", "N100 3P100A", "", "母线插接口", "3F",
     "3/B", "2/B", "2F", "QF-03", ""],
    ["LAB", "G-STD", "C-04 接地", "B1", "01", "BVR-1*16",
     "3N-11B1A-PP-02", "N208 3P4W 3P20A", "", "配电盘", "3F",
     "3/T", "2/T", "2F", "QF-04", ""],
    ["LAB", "G-STD", "C-STRUCK 已删除", "B1", "01", "ZB-YJV-3*4",
     "3N-11B1A-PP-02", "N208 3P4W 3P20A", "", "配电盘", "2F",
     "2/A", "1/A", "1F", "QF-05", ""],
    ["AMHS", "G-MULTI", "M-01 一层设备", "B2", "02", "ZB-YJV-4*4",
     "3N-31D2A-PP-03", "N208 3P4W 3P20A", "", "配电盘", "2F",
     "2/A", "1/A", "1F", "QF-11", ""],
    ["AMHS", "G-MULTI", "M-02 二层设备", "B2", "02", "ZB-YJV-4*16",
     "3N-31D2A-PP-03", "N480 3P4W 3P200A", "", "I-Line盘", "3F",
     "3/B", "2/B", "2F", "QF-12", ""],
    ["AMHS", "G-MULTI", "M-03 三层设备", "B2", "02", "ZB-YJV-3*6",
     "3N-41E4A-PP-07", "N208 3P4W 3P25A", "", "插座盘", "4F",
     "4/C", "3/C", "3F", "QF-13", ""],
    ["FAB", "G-SAME", "AC Rack", "B3", "03", "ZB-YJV-4*2.5",
     "3N-11B1A-PP-02", "N480 3P4W 3P200A", "", "I-Line盘", "3F",
     "3/T", "2/T", "2F", "QF-21", ""],
    ["FAB", "G-SAME", "AC Rack", "B3", "03", "ZB-YJV-4*2.5",
     "3N-31D2A-PP-03", "N480 3P4W 3P200A", "", "I-Line盘", "3F",
     "3/T", "2/T", "2F", "QF-22", ""],
    ["FAB", "G-SAME", "LP", "B3", "03", "ZB-YJV-3*4",
     "3N-LP-01", "N208 3P4W 3P20A", "", "配电盘", "2F",
     "2/A", "1/A", "1F", "QF-23", ""],
]


def main() -> None:
    root = Path(__file__).resolve().parents[2]
    target = root / "tests" / "Fixtures" / "Golden" / "workbooks" / "machine-ledger.xlsx"
    target.parent.mkdir(parents=True, exist_ok=True)

    workbook = Workbook()
    sheet = workbook.active
    sheet.title = "机台数据"
    sheet.append(HEADERS)
    struck = Font(strike=True)
    for index, row in enumerate(ROWS, start=2):
        sheet.append(row)
        if row[2].startswith("C-STRUCK"):
            sheet.cell(row=index, column=3).font = struck
    workbook.save(target)
    print("wrote", target, "rows:", len(ROWS) + 1)


if __name__ == "__main__":
    main()
