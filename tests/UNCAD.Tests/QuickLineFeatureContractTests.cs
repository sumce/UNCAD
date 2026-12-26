using System;
using System.IO;
using System.Linq;
using UNCAD.Features.Unl;
using Xunit;

namespace UNCAD.Tests
{
    public class QuickLineFeatureContractTests
    {
        [Fact]
        public void LegacyNamesShareTheCanonicalFlow()
        {
            Assert.Contains("Unl() => UncadLine()", File.ReadAllText(
                RepoFile("src", "UNCAD", "Features", "Unl", "UnlFeature.cs")));
            Assert.Contains("QuickLineAlias() => new QuickLineFeature().QuickLine()", File.ReadAllText(
                RepoFile("src", "UNCAD", "Features", "Unl", "QuickLineAliasCommand.cs")));
            Assert.Contains("Unr() => UncadArch()", File.ReadAllText(
                RepoFile("src", "UNCAD", "Features", "Unr", "UnrFeature.cs")));
        }

        [Fact]
        public void DrawingUsesWorldCoordinates()
        {
            string draw = File.ReadAllText(RepoFile("src", "UNCAD", "Cad", "InteractiveDrawer.cs"));
            Assert.Contains("p1res.Value.TransformBy(ctx.Ed.CurrentUserCoordinateSystem)", draw);
            Assert.Contains("pr.Value.TransformBy(ctx.Ed.CurrentUserCoordinateSystem)", draw);
            Assert.Contains("BasePoint = pPrev.TransformBy(ctx.Ed.CurrentUserCoordinateSystem.Inverse())", draw);
            Assert.Contains("pPrev.DistanceTo(p2) <= 1e-9", draw);
            string annotate = File.ReadAllText(RepoFile("src", "UNCAD", "Features", "Unl", "QuickLineFeature.cs"));
            string arch = File.ReadAllText(RepoFile("src", "UNCAD", "Features", "Unr", "UnrFeature.cs"));
            Assert.Contains("selected.PickedPoint.TransformBy(ctx.Ed.CurrentUserCoordinateSystem)", annotate);
            Assert.Contains("sel.PickedPoint.TransformBy(ed.CurrentUserCoordinateSystem)", arch);
            Assert.Contains("TryReplaceLine(ctx, tr, line, picked", arch);
            Assert.Contains("TryInsertIntoPolyline(polyline, picked", arch);
        }

        [Fact]
        public void AlignmentChecksTheSelectedLabel()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "Unl", "QuickLineLabelAlignFeature.cs"));
            Assert.Contains("selectedLabels.TryGetValue(item.LabelId", source);
            Assert.Contains("string.Equals(owner, item.LineId.Handle.ToString()", source);
            Assert.Contains("selectedLines.Contains(item.LineId)", source);
        }

        [Fact]
        public void CancelledCommandsRecordTheirOutcome()
        {
            foreach (string path in new[]
            {
                "Cad/InteractiveDrawer.cs", "Features/Unl/QuickLineFeature.cs",
                "Features/Unr/UnrFeature.cs", "Features/Unl/QuickLineLabelAlignFeature.cs",
                "Features/Unl/QuickLine3dPreviewFeature.cs", "Features/Dimension/DimensionTextFeature.cs",
                "Features/XAuto/XAutoFeature.cs"
            })
            {
                string source = File.ReadAllText(RepoFile("src", "UNCAD", path));
                Assert.Contains("ctx.Operation?.Cancel(", source);
                Assert.Contains("ctx.Operation?.Transaction(", source);
                Assert.Contains("ctx.Operation?.Complete(", source);
            }
        }

        [Fact]
        public void RetainedDimensions_AreNotCountedAsWrites()
        {
            Assert.Equal("\n[U1LX] 已填写 0 / 2 段，另有 2 段保留原尺寸。",
                QuickLineFeature.CompletionMessage(0, 2, 2));
            Assert.Equal("\n[U1LX] 已填写 2 / 4 段，另有 1 段保留原尺寸。",
                QuickLineFeature.CompletionMessage(2, 1, 4));
            Assert.Equal("\n[U1LX] 已填写 1 / 2 段。",
                QuickLineFeature.CompletionMessage(1, 0, 2));
        }

        [Fact]
        public void FastAnnotate_IsCommandLineOnlyAndTraversalDriven()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "Unl", "QuickLineFeature.cs"));

            // 无 GUI:不允许任何窗体/Web 依赖;逐段填写走遍历计划。
            Assert.DoesNotContain("ShowDialog", source);
            Assert.DoesNotContain("QuickLine3dEditorForm", source);
            Assert.DoesNotContain("WebView2", source);
            Assert.DoesNotContain("OpenTK", source);
            Assert.Contains("QuickLineTraversal.CreatePlan", source);
            Assert.Contains("QuickLineCadService.TryWriteSegmentMillimetre", source);
            Assert.Contains("QuickLineCadService.TryCenterView", source);
            Assert.Contains("GetEntity(", source);
            Assert.Contains("GetDouble(", source);

            // 顺序契约:先选实体,再写标注(计划经 BuildPlan 构建)。
            int pick = source.IndexOf("ctx.Ed.GetEntity(", StringComparison.Ordinal);
            int plan = source.IndexOf("BuildPlan(graph, startId", StringComparison.Ordinal);
            int create = source.IndexOf("QuickLineTraversal.CreatePlan", StringComparison.Ordinal);
            int write = source.IndexOf("TryWriteSegmentMillimetre", StringComparison.Ordinal);
            Assert.True(pick >= 0 && plan > pick);
            Assert.True(create >= 0 && write > 0);
        }

        [Fact]
        public void InteriorClick_AsksUserWhichDirectionBeforeTraversal()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "Unl", "QuickLineFeature.cs"));
            int interior = source.IndexOf("ClickRegion != QuickLineClickRegion.Interior",
                StringComparison.Ordinal);
            int keywords = source.IndexOf("GetKeywords(", StringComparison.Ordinal);
            Assert.True(interior >= 0 && keywords > interior,
                "An interior click must prompt for the direction before building the plan.");
        }

        [Fact]
        public void NoThreeDimensionalQuickLineRemnantsInProject()
        {
            string project = File.ReadAllText(RepoFile("src", "UNCAD", "UNCAD.csproj"));
            Assert.DoesNotContain("OpenTK", project);
            string feature = File.ReadAllText(RepoFile("src", "UNCAD", "Features",
                "Unl", "QuickLineFeature.cs"));
            Assert.DoesNotContain("WebView2", feature);
            Assert.DoesNotContain("Line3d", feature);
            Assert.DoesNotContain("IsometricScene", feature);
            Assert.DoesNotContain("SchematicLayout", feature);
        }

        [Fact]
        public void CenterView_UsesTargetTwistAndInverseDisplayTransform()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "QuickLine", "QuickLineCadService.cs"));
            Assert.Contains("center.TransformBy(CadDisplayCoordinates.WorldToDisplay(view))", source);
            string method = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "CadDisplayCoordinates.cs"));
            int targetTranslation = method.IndexOf(
                "Matrix3d.Displacement(target - Point3d.Origin)",
                StringComparison.Ordinal);
            int twist = method.IndexOf(
                "Matrix3d.Rotation(-viewTwist, viewDirection, target)",
                StringComparison.Ordinal);
            int inverse = method.IndexOf("displayToWorld.Inverse()",
                StringComparison.Ordinal);

            Assert.True(targetTranslation >= 0,
                "View conversion must use the non-zero WCS target.");
            Assert.True(twist > targetTranslation,
                "View twist must be applied after target translation.");
            Assert.True(inverse > twist,
                "The assembled DCS-to-WCS transform must be inverted.");
        }

        [Fact]
        public void LabelFallback_OnlyEnumeratesLinesPresentInCandidateMap()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "QuickLine", "QuickLineCadService.cs"));
            int methodStart = source.IndexOf(
                "private static void AssignRemainingLabels(",
                StringComparison.Ordinal);
            int methodEnd = source.IndexOf(
                "private static bool TryAssignLine(", methodStart,
                StringComparison.Ordinal);
            Assert.True(methodStart >= 0 && methodEnd > methodStart,
                "AssignRemainingLabels was not found.");

            string method = source.Substring(methodStart, methodEnd - methodStart);
            // 3.8.0.2：线段身份从 ObjectId 换成 LineKey（实体 + 多段线拆出的段序号），
            // 契约不变——回退只遍历候选表里有的线。
            Assert.Contains(
                "foreach (KeyValuePair<LineKey, List<LabelMatch>> candidate in candidates",
                method);
            Assert.DoesNotContain("candidates[item.Id]", method);
            Assert.DoesNotContain("candidates[line.Id]", method);
        }

        [Fact]
        public void BatchWrite_ValidatesAndOpensEveryLabelBeforeMutation()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "QuickLine", "QuickLineCadService.cs"));
            int methodStart = source.IndexOf(
                "public static bool TryUpdateMillimetreLabels(",
                StringComparison.Ordinal);
            int methodEnd = source.IndexOf(
                "public static string FormatMillimetres(", methodStart,
                StringComparison.Ordinal);
            Assert.True(methodStart >= 0 && methodEnd > methodStart,
                "The batch update method was not found.");

            string method = source.Substring(methodStart, methodEnd - methodStart);
            int valueValidation = method.IndexOf("double.IsNaN(update.Millimetres)",
                StringComparison.Ordinal);
            int transaction = method.IndexOf("StartTransaction()",
                StringComparison.Ordinal);
            int collected = method.IndexOf("mutations.Add(mutation)",
                StringComparison.Ordinal);
            int mutation = method.IndexOf("mutation.Apply()",
                StringComparison.Ordinal);
            int commit = method.IndexOf("tr.Commit()", StringComparison.Ordinal);

            Assert.True(valueValidation >= 0 && valueValidation < transaction);
            Assert.True(collected > transaction && mutation > collected);
            Assert.True(commit > mutation);
        }

        [Fact]
        public void ScannerSupportsNativeDimensionsMTextAndBlockAttributes()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "QuickLine", "QuickLineCadService.cs"));

            Assert.Contains("entity as MText", source);
            Assert.Contains("entity as Dimension", source);
            Assert.Contains("entity as BlockReference", source);
            Assert.Contains("block.AttributeCollection", source);
            Assert.Contains("dimension.Measurement", source);
            Assert.Contains("label.WithObservation(dimension)", source);
        }

        [Fact]
        public void BatchWriteSupportsEveryScannedLabelKind()
        {
            string source = File.ReadAllText(RepoFile("src", "UNCAD", "Cad",
                "QuickLine", "QuickLineCadService.cs"));
            int start = source.IndexOf("private static bool TryPrepareLabelUpdate(",
                StringComparison.Ordinal);
            Assert.True(start >= 0);
            string method = source.Substring(start);

            Assert.Contains("entity as AttributeReference", method);
            Assert.Contains("entity as DBText", method);
            Assert.Contains("entity as MText", method);
            Assert.Contains("entity as Dimension", method);
            Assert.Contains("dimension.DimensionText = formatted", method);
        }

        private static string RepoFile(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return Path.Combine(root, Path.Combine(parts));
        }
    }
}
