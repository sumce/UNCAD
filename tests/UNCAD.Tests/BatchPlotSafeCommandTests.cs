using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// D-062 compatibility commands. Check the command wiring without opening a
    /// drawing or touching a signature library. Actual prompts need a CAD host.
    /// </summary>
    public sealed class BatchPlotSafeCommandTests
    {
        [Fact]
        public void RectangleVerification_UsesIsolatedDatabaseAndNeverClearsDrawingLayers()
        {
            string body = CommandSource("RectangleBatchVerifyCommands.cs");
            body = body.Substring(body.IndexOf("static void RunDrawingScanCases(", StringComparison.Ordinal));
            Assert.DoesNotContain("MdiActiveDocument", body);
            Assert.DoesNotContain("ClearLayerEntities", body);
            Assert.DoesNotContain(".Erase(", body);
            Assert.DoesNotContain(".SaveAs(", body);
            Assert.Contains("using var db = new Database(true, true)", body);
            Assert.Contains("db.TransactionManager.StartTransaction()", body);
            Assert.Equal(3, Regex.Matches(body, @"AddContentRectangle\(tr,").Count);
            Assert.DoesNotContain("SetDatabaseDefaults()", body);
            Assert.Matches(@"RectangleFrameScanner\.ScanDatabase\(\s*db,", body);
            Assert.Contains("scan_finds_at_least_A3_and_A2", body);
            Assert.Contains("scan_rejects_or_ignores_noniso_square", body);
        }

        [Fact]
        public void Import_CancelBeforeProcessingDoesNotWriteImageOrIndex()
        {
            string body = CommandSource("SignatureCommands.cs");
            string beforeImport = Between(body, "var backgroundResult =", "SignatureLibraryStore.ImportImage(");
            AssertKeywordCancelReturns(beforeImport, "backgroundResult");
            Assert.Contains("backgroundResult.Status == PromptStatus.None", beforeImport);
            Assert.Contains("SignatureLibraryStore.Save(library)", body);
        }

        [Fact]
        public void Slots_CancelDiscardsDraftAndEnterMayLeaveBindingEmpty()
        {
            string body = CommandSource("SignatureCommands.cs");
            string draft = Between(body, "var slotNameResult =", "transaction.Commit()");
            Assert.Contains("slotNameResult.Status == PromptStatus.None", draft);
            foreach (string prompt in new[] { "slotNameResult", "firstResult", "secondResult" })
            {
                Assert.Matches(@"if\s*\(" + prompt + @"\.Status != PromptStatus\.OK\)\s*\{\s*return;", draft);
            }
            Assert.Matches(@"if\s*\(signatureId == null\)\s*\{\s*return;", draft);
            AssertKeywordCancelReturns(draft, "moreResult");
            Assert.Contains("moreResult.Status == PromptStatus.None", draft);
            Assert.DoesNotContain("TitleBlockLibraryStore.Upsert", draft);
            Assert.Contains("TitleBlockLibraryStore.Upsert(definition)", body);
            string binding = body.Substring(body.IndexOf("private static string? PromptSignature(", StringComparison.Ordinal));
            Assert.Matches("PromptStatus.None\\)\\s*\\{\\s*return \"\";", binding);
            Assert.Matches(@"!= PromptStatus\.OK\)\s*\{\s*return null;", binding);
        }

        [Fact]
        public void Renumbering_OnlyCommittedCadChangesAdvanceTheScannedBaseline()
        {
            string form = CommonSource("Views", "BatchPlotForm.xaml.cs");
            var draft = Between(form, "private static void ApplyRenumbering(", "private static string DetectCommonDrawingNumberPrefix(");
            Assert.Contains("sorted[i].DrawingNumber =", draft);
            Assert.DoesNotContain("CadDrawingNumber", draft);
            Assert.Matches(@"(?s)if \(!dialog\.Accepted\).*?kv\.Key\.DrawingNumber = kv\.Value;.*?return;.*?"
                + @"CadTextUpdater\.UpdateDrawingNumbers\(.*?SortAndRefreshOutputPaths\(\);", form);
            string body = CommonSource("Services", "Scanning", "CadTextUpdater.cs");
            string apply = Between(body, "public static int UpdateDrawingNumbers(", "return updated;");
            Assert.Matches(@"(?s)item\.Commit\(\);\s*pending\.Add\(job\);.*?tr\.Commit\(\);\s*"
                + @"foreach \(var job in pending\) job\.CadDrawingNumber = job\.DrawingNumber;\s*updated \+= pending\.Count;", apply);
            Assert.DoesNotContain("job.CadDrawingNumber =", Between(apply, "using var tr", "tr.Commit();"));
        }

        [Fact]
        public void SinglePrintAndManualAliases_ConfirmChangesWithNoAsDefault()
        {
            string form = CommonSource("Views", "SinglePlotForm.xaml.cs");
            string print = Between(form, "private void PrintButton_Click(", "IsPreview = false;");
            Assert.Matches(@"(?s)RequirePdfPath\(.*?File\.Exists\(target\).*?MessageBoxResult\.No\) != MessageBoxResult\.Yes.*?return;", print);
            string settings = CommandSource("BatchPlotCommands.cs");
            Assert.Matches(@"(?s)CommandAliasManager\.Apply\(settings\.CommandAliases,.*?BatchPlotHost\.HostedByUncad.*?"
                + @"MessageBoxResult\.No\) == MessageBoxResult\.Yes.*?AppSettingsStore\.Save\(settings\)", settings);
        }

        [Fact]
        public void ConfigurationAndDiagnosticsHandleLocalFailureAfterCheckingAuthorization()
        {
            var commands = CommandSource("BatchPlotCommands.cs");
            Assert.Equal(2, Regex.Matches(commands, @"OpenConfigDirectoryCore\(\);").Count);
            Assert.Contains("无法打开批打配置目录", commands);
            foreach (var name in new[] { "RectangleBatchVerifyCommands.cs", "RectangleScanProfileCommands.cs" })
            {
                var source = CommandSource(name);
                Assert.Contains("BatchPlotHost.EnsureAllowed(", source);
                Assert.Contains("if (!BatchPlotHost.TryWriteReport(", source);
                Assert.Contains("WriteDiagnosticWarning(", source);
                Assert.DoesNotContain("File.WriteAllText(", source);
            }
        }

        private static void AssertKeywordCancelReturns(string body, string result)
        {
            Assert.Matches(@"if\s*\(" + result + @"\.Status != PromptStatus\.OK\s*&&\s*" +
                result + @"\.Status != PromptStatus\.None\)\s*\{[^{}]*return;", body);
        }

        private static string Between(string text, string start, string end)
        {
            int index = text.IndexOf(start, StringComparison.Ordinal);
            return text.Substring(index, text.IndexOf(end, index, StringComparison.Ordinal) - index);
        }

        private static string CommandSource(string file) => CommonSource("Commands", file);

        private static string CommonSource(params string[] segments)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            return File.ReadAllText(Path.Combine(root, "vendor", "la-batchplot", "src", "Common", Path.Combine(segments)));
        }
    }
}
