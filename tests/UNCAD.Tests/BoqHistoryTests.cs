using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NPOI.SS.UserModel;
using NPOI.XSSF.UserModel;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Submission;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class BoqHistoryTests : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(),
            "boq-history-" + Guid.NewGuid().ToString("N") + ".xlsx");
        private static MachineRow Pump(string feed, string name = "Pump")
            => new MachineRow { MachineId = "M01", CircuitName = name, Fr = feed };
        private readonly MachineRow _a = Pump("P1"), _b = Pump("P2");

        public BoqHistoryTests()
        {
            var book = new XSSFWorkbook();
            try
            {
                IRow item = book.CreateSheet("Sheet1").CreateRow(6);
                item.CreateCell(0).SetCellValue("1.1");
                item.CreateCell(5).SetCellFormula("70+3");
                item.GetCell(5).SetCellValue(73d);
                item.CreateCell(7).SetCellValue(45d);
                item.CreateCell(9).SetCellValue("品牌");
                item.CreateCell(10).SetCellValue("备注");
                using (var stream = File.Create(_path)) book.Write(stream);
            }
            finally { book.Close(); }
        }

        public void Dispose() => File.Delete(_path);

        private static SubmissionRecord Frame(MachineRow m, string value) =>
            new SubmissionRecord
            {
                MachineId = m.MachineId, DeviceName = m.CircuitName,
                CircuitKey = CircuitIdentityKey.Of(m), Fr = m.Fr, CableMeters = value,
                Materials = { new SubmissionMaterial { Code = "1.1", Quantity = value } }
            };

        private void Book(Action<ISheet, ISheet> check, bool edit = false)
        {
            XSSFWorkbook book;
            using (var stream = File.OpenRead(_path)) book = new XSSFWorkbook(stream);
            try
            {
                check(book.GetSheet("Sheet1"), book.GetSheet("DATA"));
                if (edit)
                    using (var stream = File.Create(_path)) book.Write(stream);
            }
            finally { book.Close(); }
        }

        private void Seed(params MachineRow[] rows)
        {
            var records = rows.Select((m, i) => Frame(m, i == 0 ? "10" : "20")).ToArray();
            BoqDeviceLabels.Apply(records, rows, true, null);
            BoqWorkbookWriter.Write(_path, _path, records);
        }

        private void Reject(MachineRow[] rows, params SubmissionRecord[] records)
        {
            byte[] before = File.ReadAllBytes(_path);
            for (int i = 0; i < 2; i++)
            {
                var progress = new BoqWorkbookWriteProgress();
                var error = Assert.Throws<InvalidDataException>(() =>
                {
                    BoqDeviceLabels.Apply(records, rows, false, null);
                    BoqWorkbookWriter.WriteTracked(_path, _path, records, false, progress,
                        () => Assert.Fail("不得到达替换阶段"), null, null);
                });
                Assert.Contains("请", error.Message);
                Assert.Equal(BoqWorkbookWriteState.Untouched, progress.State);
                Assert.Equal(before, File.ReadAllBytes(_path));
            }
        }

        private static string OfficialTemplate => Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
            "Fixtures", "BOQ_Template.xlsx");

        private void SubmitWithoutSnapshot(string template, params SubmissionRecord[] records)
        {
            BoqDeviceLabels.Apply(records, Array.Empty<MachineRow>(), false, null);
            var progress = new BoqWorkbookWriteProgress();
            BoqWorkbookWriter.WriteTracked(_path, template, records, false, progress, null, null, null);
            Assert.Equal(BoqWorkbookWriteState.Replaced, progress.State);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OfficialTemplate_NoSnapshotCreatesAndUpdatesOneVerifiedFeeder(bool existing)
        {
            File.Delete(_path);
            if (existing)
            {
                var seed = new[] { Frame(_a, "10") };
                BoqDeviceLabels.Apply(seed, new[] { _a }, true, null);
                BoqWorkbookWriter.Write(_path, OfficialTemplate, seed);
            }
            for (int i = 0; i < 2; i++)
            {
                SubmitWithoutSnapshot(File.Exists(_path) ? null : OfficialTemplate, Frame(_a, "11"));
                Book((sheet, data) =>
                {
                    Assert.Equal("Pump", sheet.GetRow(4).GetCell(11).StringCellValue);
                    Assert.Equal("SUM(L7:L7)", sheet.GetRow(6).GetCell(4).CellFormula);
                    Assert.Equal(11d, sheet.GetRow(6).GetCell(4).NumericCellValue);
                    Assert.Equal(11d, sheet.GetRow(6).GetCell(11).NumericCellValue);
                    Assert.Equal("20A", sheet.GetRow(88).GetCell(12).StringCellValue);
                    Assert.Equal("16A", sheet.GetRow(89).GetCell(12).StringCellValue);
                    Assert.Equal(1, data.LastRowNum);
                    Assert.Equal("P1", data.GetRow(1).GetCell(15).StringCellValue);
                    Assert.Equal(11d, data.GetRow(1).GetCell(5).NumericCellValue);
                });
            }
            Reject(Array.Empty<MachineRow>(), Frame(_b, "50"));
        }

        [Fact]
        public void OfficialTemplate_NotesAreNeitherAllocatedNorSummed()
        {
            File.Delete(_path);
            SubmitWithoutSnapshot(OfficialTemplate, Frame(_a, "11"), Frame(Pump("P3", "Fan"), "7"));
            Book((sheet, data) =>
            {
                Assert.Equal("20A", sheet.GetRow(88).GetCell(12).StringCellValue);
                Assert.Equal("16A", sheet.GetRow(89).GetCell(12).StringCellValue);
                Assert.Equal("Fan", sheet.GetRow(4).GetCell(13).StringCellValue);
                Assert.Equal("SUM(L7:L7,N7:N7)", sheet.GetRow(6).GetCell(4).CellFormula);
                Assert.Equal(18d, sheet.GetRow(6).GetCell(4).NumericCellValue);
                Assert.Equal(2, data.LastRowNum);
            });
        }

        [Theory]
        [InlineData("number")]
        [InlineData("numeric-text")]
        [InlineData("formula")]
        [InlineData("wrong-rating")]
        [InlineData("different-item")]
        [InlineData("different-column")]
        [InlineData("changed-feature")]
        [InlineData("price")]
        public void OfficialTemplate_NoSnapshotRejectsUnknownContentBeforeReplace(string edit)
        {
            File.Copy(OfficialTemplate, _path, true);
            Seed(_a);
            Book((sheet, data) =>
            {
                ICell note = sheet.GetRow(88).GetCell(12);
                switch (edit)
                {
                    case "number": note.SetCellValue(73d); break;
                    case "numeric-text": note.SetCellValue("73"); break;
                    case "formula": note.SetCellFormula("70+3"); break;
                    case "wrong-rating": note.SetCellValue("16A"); break;
                    case "different-item": sheet.GetRow(6).CreateCell(12).SetCellValue("20A"); break;
                    case "different-column": sheet.GetRow(88).CreateCell(13).SetCellValue("20A"); break;
                    case "changed-feature": sheet.GetRow(88).GetCell(2).SetCellValue("自定义"); break;
                    case "price":
                        sheet.GetRow(4).CreateCell(12).SetCellValue("人工单价");
                        sheet.GetRow(6).CreateCell(12).SetCellValue(73d);
                        break;
                    default: throw new ArgumentException(edit);
                }
            }, true);
            Reject(Array.Empty<MachineRow>(), Frame(_a, "11"));
            if (edit != "price") return;
            var updated = new[] { Frame(_a, "11") };
            BoqDeviceLabels.Apply(updated, new[] { _a }, true, null);
            BoqWorkbookWriter.WriteTracked(_path, null, updated, false, new BoqWorkbookWriteProgress());
            Book((sheet, data) =>
            {
                Assert.Equal(73d, sheet.GetRow(6).GetCell(12).NumericCellValue);
                Assert.Equal(11d, sheet.GetRow(6).GetCell(4).NumericCellValue);
                Assert.Equal(11d, data.GetRow(1).GetCell(5).NumericCellValue);
            });
        }

        [Theory]
        [InlineData(89, "4.11", "2", "")]
        [InlineData(90, "4.12", "3", "")]
        [InlineData(89, "4.11", "2", "4.x")]
        [InlineData(90, "4.12", "3", "  ")]
        [InlineData(141, "8.5", "4", "8")]
        [InlineData(141, "8.5", "4", "99.999")]
        [InlineData(8, "1.2", "5", null)]
        public void InvalidItem_RepeatedUpdateCannotStrandQuantity(int number, string code,
            string quantity, string damaged)
        {
            File.Delete(_path);
            var initial = Frame(_a, "10");
            initial.Materials.Add(new SubmissionMaterial { Code = code, Quantity = quantity });
            SubmitWithoutSnapshot(OfficialTemplate, initial);
            Book((sheet, data) =>
            {
                IRow item = sheet.GetRow(number - 1);
                Assert.Equal(double.Parse(quantity), item.GetCell(11).NumericCellValue);
                Assert.Equal(double.Parse(quantity), item.GetCell(4).NumericCellValue);
                if (damaged == null) item.RemoveCell(item.GetCell(0));
                else item.GetCell(0).SetCellValue(damaged);
            }, true);
            byte[] original = File.ReadAllBytes(_path);
            Assert.All(new[] { 1, 2 }, attempt =>
            {
                var records = new[] { Frame(_a, "11") };
                BoqDeviceLabels.Apply(records, Array.Empty<MachineRow>(), false, null);
                var progress = new BoqWorkbookWriteProgress();
                bool staged = false;
                var error = Record.Exception(() => BoqWorkbookWriter.WriteTracked(
                    _path, null, records, false, progress, () => staged = true, null, null));
                if (error == null)
                    Book((sheet, data) =>
                    {
                        IRow row = sheet.GetRow(number - 1);
                        Assert.Fail($"#{attempt} BOQ/DATA={sheet.GetRow(6).GetCell(4).NumericCellValue}/"
                            + $"{data.GetRow(1).GetCell(5).NumericCellValue}, L{number}/E{number}="
                            + $"{row.GetCell(11).NumericCellValue}/{row.GetCell(4).NumericCellValue}");
                    });
                Assert.IsType<InvalidDataException>(error);
                Assert.Contains("A" + number, error.Message);
                Assert.Contains("项目编码", error.Message);
                Assert.False(staged);
                Assert.Equal(BoqWorkbookWriteState.Untouched, progress.State);
                Assert.Null(progress.WrittenFingerprint);
                Assert.Equal(original, File.ReadAllBytes(_path));
            });
        }

        [Theory]
        [InlineData("device")]
        [InlineData("far-text")]
        [InlineData("zero")]
        [InlineData("formula")]
        [InlineData("total")]
        [InlineData("cached-total")]
        [InlineData("false-subtotal")]
        [InlineData("details")]
        [InlineData("formula-code")]
        public void InvalidItem_EvidenceDoesNotRequireARecognizedCodeOrRowPosition(string evidence)
        {
            Seed(_a);
            Book((sheet, data) =>
            {
                IRow row = sheet.CreateRow(evidence == "device" ? 0 : 198);
                switch (evidence)
                {
                    case "device": row.CreateCell(11).SetCellValue(2d); break;
                    case "far-text": row.CreateCell(32).SetCellValue("2"); break;
                    case "zero": row.CreateCell(11).SetCellValue(0d); break;
                    case "formula": row.CreateCell(11).SetCellFormula("1+1"); break;
                    case "total": row.CreateCell(4).SetCellValue(2d); break;
                    case "false-subtotal":
                        row.CreateCell(1).SetCellValue("小计");
                        goto case "cached-total";
                    case "cached-total":
                        row.CreateCell(4).SetCellFormula("SUM(L199:L199)");
                        row.GetCell(4).SetCellValue(2d);
                        break;
                    case "details":
                        row.CreateCell(1).SetCellValue("电缆");
                        row.CreateCell(2).SetCellValue("规格");
                        row.CreateCell(3).SetCellValue("m");
                        break;
                    case "formula-code":
                        row.CreateCell(0).SetCellFormula("1.2");
                        row.CreateCell(11).SetCellValue(2d);
                        break;
                    default: throw new ArgumentException(evidence);
                }
            }, true);
            Reject(Array.Empty<MachineRow>(), Frame(_a, "11"));
            Reject(new[] { _a }, Frame(_a, "11"));
            Reject(new[] { _a, _b }, Frame(_a, "11"));
        }

        [Theory]
        [InlineData("removed", "明细行位置")]
        [InlineData("formula", "E89")]
        [InlineData("cache", "E89")]
        public void ItemReadback_DetectsExternalChangeAndPreservesIt(string edit, string detail)
        {
            File.Delete(_path);
            var records = new[] { Frame(_a, "11") };
            BoqDeviceLabels.Apply(records, Array.Empty<MachineRow>(), false, null);
            byte[] external = null;
            var conflict = Assert.Throws<BoqExternalModificationException>(() =>
                BoqWorkbookWriter.WriteTracked(_path, OfficialTemplate, records, false,
                    new BoqWorkbookWriteProgress(), afterReplace: () =>
                    {
                        Book((sheet, data) =>
                        {
                            IRow row = sheet.GetRow(88);
                            if (edit == "removed") sheet.RemoveRow(row);
                            else if (edit == "formula") row.GetCell(4).SetCellFormula("SUM(L89:M89)");
                            else row.GetCell(4).SetCellValue(2d);
                        }, true);
                        external = File.ReadAllBytes(_path);
                    }));
            Assert.Contains(detail, conflict.ToString());
            Assert.Equal(external, File.ReadAllBytes(_path));
        }

        [Fact]
        public void ValidItems_ClearOldQuantitiesAndKeepTemplateStructureAndManualFields()
        {
            File.Delete(_path);
            var initial = Frame(_a, "10");
            foreach (string code in new[] { "4.11", "4.12", "8.5" })
                initial.Materials.Add(new SubmissionMaterial { Code = code, Quantity = "3" });
            SubmitWithoutSnapshot(OfficialTemplate, initial);
            Book((sheet, data) =>
            {
                IRow blank = sheet.CreateRow(199);
                blank.CreateCell(4).SetCellValue("  ");
                blank.CreateCell(11);
                IRow row = sheet.GetRow(88);
                row.CreateCell(5).SetCellFormula("70+3");
                row.GetCell(5).SetCellValue(73d);
                row.CreateCell(7).SetCellValue(45d);
                row.CreateCell(9).SetCellValue("品牌");
                row.CreateCell(10).SetCellValue("备注");
            }, true);
            for (int i = 0; i < 2; i++)
            {
                SubmitWithoutSnapshot(null, Frame(_a, "11"));
                Book((sheet, data) =>
                {
                    Assert.Equal(11d, sheet.GetRow(6).GetCell(4).NumericCellValue);
                    Assert.Equal(11d, data.GetRow(1).GetCell(5).NumericCellValue);
                    foreach (int number in new[] { 89, 90, 141 })
                    {
                        IRow item = sheet.GetRow(number - 1);
                        Assert.Equal(0d, item.GetCell(11).NumericCellValue);
                        Assert.Equal($"SUM(L{number}:L{number})", item.GetCell(4).CellFormula);
                        Assert.Equal(0d, item.GetCell(4).NumericCellValue);
                    }
                    IRow row = sheet.GetRow(88);
                    Assert.Equal("70+3", row.GetCell(5).CellFormula);
                    Assert.Equal(73d, row.GetCell(5).NumericCellValue);
                    Assert.Equal(45d, row.GetCell(7).NumericCellValue);
                    Assert.Equal("品牌", row.GetCell(9).StringCellValue);
                    Assert.Equal("备注", row.GetCell(10).StringCellValue);
                    Assert.Equal("20A", row.GetCell(12).StringCellValue);
                    Assert.Equal("16A", sheet.GetRow(89).GetCell(12).StringCellValue);
                    Assert.Equal("SUM(E79:E94)", sheet.GetRow(94).GetCell(4).CellFormula);
                    Assert.Equal(0d, sheet.GetRow(135).GetCell(4).NumericCellValue);
                    Assert.Equal("  ", sheet.GetRow(199).GetCell(4).StringCellValue);
                });
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void EmptyFeeder_IsNotAConfirmedIdentityInEitherOrder(bool reverse)
        {
            Seed(_a, _b);
            var rows = new[] { Pump(""), _b };
            var selected = rows.Select(m => new CircuitSelection
            {
                MachineId = "M01", CircuitName = m.CircuitName,
                UpstreamId = m.Fr, CircuitKey = CircuitIdentityKey.Of(m)
            }).ToArray();
            Assert.True(CircuitCoverage.Evaluate("M01", selected, selected).Complete);
            var records = new[] { Frame(rows[0], "10"), Frame(_b, "12") };
            if (reverse) Array.Reverse(records);
            Reject(rows, records);
            foreach (var record in records) record.UpstreamId = record.Fr;
            var book = new XSSFWorkbook();
            try
            {
                Assert.Throws<InvalidDataException>(() =>
                    BoqDataSheet.Write(book, records, DateTime.UtcNow));
                Assert.Null(book.GetSheet("DATA"));
            }
            finally { book.Close(); }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ConfirmedFeeders_AreDistinctInBothOrders(bool reverse)
        {
            var rows = new[] { _a, _b };
            var records = new[] { Frame(_a, "10"), Frame(_b, "12") };
            if (reverse) Array.Reverse(records);
            BoqDeviceLabels.Apply(records, rows, true, null);
            BoqWorkbookWriter.Write(_path, _path, records);
            Book((sheet, data) =>
            {
                Assert.Equal(22d, sheet.GetRow(6).GetCell(4).NumericCellValue);
                var byFeed = Enumerable.Range(1, data.LastRowNum).Select(data.GetRow)
                    .ToDictionary(r => r.GetCell(15).StringCellValue, r => r.GetCell(5).NumericCellValue);
                Assert.Equal(10d, byFeed["P1"]);
                Assert.Equal(12d, byFeed["P2"]);
            });
        }

        [Fact]
        public void UnselectedChangedFeeder_IsNotEvidenceOfRehoming()
        {
            Seed(_a, Pump("P3", "Fan"));
            Reject(new[] { _a, Pump("P4", "Fan") }, Frame(_a, "11"));
        }

        [Fact]
        public void LegacyUnboundFrame_CannotClaimSurvivorByName()
        {
            Seed(_a, _b);
            var old = Frame(_b, "50");
            old.CircuitKey = old.Fr = "";
            Reject(new[] { _a }, old);
            Reject(Array.Empty<MachineRow>(), old);
            var identity = new ExistingFillIdentity { MachineId = "M01", DeviceName = "Pump" };
            Assert.Null(ExistingFillIdentityResolver.MatchMachine(identity, new[] { _a },
                true, out var choices, out _, confirmChangedUpstream: true));
            Assert.Equal("P1", Assert.Single(choices).Fr);
        }

        [Fact]
        public void PhysicalFeederConflict_RequiresRebinding()
        {
            Seed(_a);
            var frame = Frame(_a, "50");
            frame.Fr = "P2";
            Reject(new[] { _a }, frame);
            Reject(Array.Empty<MachineRow>(), frame);
        }

        [Fact]
        public void BareAndQualifiedHistory_NeverSelectsOneOfTwoQuantities()
        {
            Seed(_a, _b);
            Book((sheet, data) =>
            {
                sheet.GetRow(4).CreateCell(13).SetCellValue("Pump");
                var item = sheet.GetRow(6);
                item.CreateCell(13).SetCellValue(11d);
                item.GetCell(4).SetCellFormula("SUM(L7:N7)");
                item.GetCell(4).SetCellValue(41d);
                data.GetRow(1).GetCell(5).SetCellValue(11d);
            }, true);
            Reject(new[] { _a, _b }, Frame(_b, "22"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void LegacyMergedQuantity_CannotBeSplitByPartialSelection(bool missingData)
        {
            Seed(_a);
            Book((sheet, data) =>
            {
                sheet.GetRow(6).GetCell(11).SetCellValue(30d);
                data.GetRow(1).GetCell(5).SetCellValue(30d);
                data.GetRow(1).GetCell(15).SetCellValue("");
                if (missingData) data.RemoveRow(data.GetRow(1));
            }, true);
            Reject(new[] { _a, _b }, Frame(_a, "11"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void UnselectedLegacyFan_IsNotDeletedOrRelabelled(bool missingData)
        {
            var fan = Pump("P3", "Fan");
            Seed(_a, fan);
            Book((sheet, data) =>
            {
                sheet.GetRow(6).GetCell(12).SetCellValue(7d);
                data.GetRow(2).GetCell(5).SetCellValue(7d);
                data.GetRow(2).GetCell(15).SetCellValue("");
                if (missingData) data.RemoveRow(data.GetRow(2));
            }, true);
            Reject(new[] { _a, fan }, Frame(_a, "11"));
        }

        [Fact]
        public void NoSnapshot_UnknownExtensionIsNotQuantity_RefreshPreservesManualCells()
        {
            Seed(_a);
            Book((sheet, data) =>
            {
                sheet.GetRow(4).CreateCell(12).SetCellValue("人工单价");
                sheet.GetRow(6).CreateCell(12).SetCellValue(73d);
            }, true);
            Reject(Array.Empty<MachineRow>(), Frame(_a, "11"));
            var records = new[] { Frame(_a, "11") };
            BoqDeviceLabels.Apply(records, new[] { _a }, true, null);
            BoqWorkbookWriter.Write(_path, _path, records);
            Book((sheet, data) =>
            {
                var item = sheet.GetRow(6);
                Assert.Equal("SUM(L7:L7)", item.GetCell(4).CellFormula);
                Assert.Equal(11d, item.GetCell(4).NumericCellValue);
                Assert.Equal(11d, data.GetRow(1).GetCell(5).NumericCellValue);
                Assert.Equal(73d, item.GetCell(12).NumericCellValue);
                Assert.Equal("70+3", item.GetCell(5).CellFormula);
                Assert.Equal(73d, item.GetCell(5).NumericCellValue);
                Assert.Equal(45d, item.GetCell(7).NumericCellValue);
                Assert.Equal("品牌", item.GetCell(9).StringCellValue);
                Assert.Equal("备注", item.GetCell(10).StringCellValue);
            });
        }

        [Fact]
        public void NoSnapshot_OnlyAnExactInPlaceUpdateIsUnambiguous()
        {
            Seed(_a);
            var records = new[] { Frame(_a, "11") };
            BoqDeviceLabels.Apply(records, Array.Empty<MachineRow>(), false, null);
            BoqWorkbookWriter.Write(_path, _path, records);
            Book((sheet, data) =>
            {
                Assert.Equal(11d, sheet.GetRow(6).GetCell(4).NumericCellValue);
                Assert.Equal(11d, data.GetRow(1).GetCell(5).NumericCellValue);
                Assert.Equal("P1", data.GetRow(1).GetCell(15).StringCellValue);
            });
            Seed(_a, Pump("P3", "Fan"));
            Reject(Array.Empty<MachineRow>(), Frame(_a, "12"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void NoSnapshot_UnlabelledValuesAndOrphanColumnsAreNotOverwritten(bool orphan)
        {
            Seed(_a);
            Book((sheet, data) =>
            {
                if (orphan) data.RemoveRow(data.GetRow(1));
                else sheet.GetRow(6).CreateCell(12).SetCellValue(73d);
            }, true);
            Reject(Array.Empty<MachineRow>(), Frame(_a, "11"));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        public void ProductionScope_BindsExplicitIntent(bool complete, bool force)
        {
            Seed(_a, _b);
            var rows = new[] { _a, _b };
            var before = File.ReadAllBytes(_path);
            for (int i = 0; i < 2; i++)
            {
                var records = new[] { Frame(_a, "11") };
                if (complete && !force)
                {
                    Assert.Throws<InvalidDataException>(() =>
                        BoqDeviceLabels.Apply(records, rows, true, null));
                    Assert.Equal(before, File.ReadAllBytes(_path));
                    continue;
                }
                BoqDeviceLabels.Apply(records, rows, complete,
                    force ? new HashSet<string> { "M01" } : null);
                BoqWorkbookWriter.WriteTracked(_path, _path, records, false,
                    new BoqWorkbookWriteProgress(), null, null, null);
                Book((sheet, data) =>
                {
                    double expected = force ? 11 : 31;
                    Assert.Equal(expected, sheet.GetRow(6).GetCell(4).NumericCellValue);
                    Assert.Equal(expected, Enumerable.Range(1, data.LastRowNum)
                        .Sum(r => data.GetRow(r)?.GetCell(5)?.NumericCellValue ?? 0));
                    Assert.Equal(force, data.GetRow(0).GetCell(17)?.ToString()
                        .Contains("部分清单") == true);
                });
            }
        }
    }
}
