using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using UNCAD.ArchitectureGuard.Gate;
using Xunit;

namespace UNCAD.ArchitectureGuard.Tests;

public class SemanticGuardTests
{
    private static async Task<Diagnostic[]> Analyze(params (string Path, string Source)[] sources)
    {
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(s.Source,
            path: "/repo/src/UNCAD/" + s.Path));
        var compilation = CSharpCompilation.Create("UNCAD", trees,
            new[]
            {
                MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
                StubReference()
            },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        var diagnostics = await compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new LayerDependencyAnalyzer())).GetAnalyzerDiagnosticsAsync();
        Assert.Contains(diagnostics, d => d.Id == "UA000");
        Assert.DoesNotContain(diagnostics, d => d.Id.StartsWith("AD"));
        return diagnostics.ToArray();
    }

    // Metadata-only external assemblies let the symbol-based rules see real
    // Autodesk/NPOI namespaces without adding reference assemblies to the tests.
    private static MetadataReference StubReference()
    {
        var tree = CSharpSyntaxTree.ParseText("""
            namespace Autodesk.AutoCAD.ApplicationServices
            {
                public class Application { }
            }
            namespace NPOI.SS.UserModel
            {
                public class Workbook { }
            }
            """);
        var compilation = CSharpCompilation.Create("ExternalStubs",
            new[] { tree },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    }

    [Theory]
    [InlineData("using UNCAD.Features.B.Deep; namespace UNCAD.Features.A { class A { BType value; } }")]
    [InlineData("namespace UNCAD.Features.A { class A : global::UNCAD.Features.B.Deep.BType {} }")]
    [InlineData("using Alias = UNCAD.Features.B.Deep.BType; namespace UNCAD.Features.A { class A { Alias value; } }")]
    [InlineData("using static UNCAD.Features.B.Deep.BType; namespace UNCAD.Features.A { class A { int Value() => Get(); } }")]
    [InlineData("namespace UNCAD.Features.A { class A { void M() { var x = new UNCAD.Features.B.Deep.BType(); x.GetType(); } } }")]
    public async Task CrossFeatureReferencesAreDetected(string source)
    {
        var diagnostics = await Analyze(("Features/A/A.cs", source),
            ("Features/B/BType.cs", "namespace UNCAD.Features.B.Deep { class BType { public static int Get() => 0; } }"));
        Assert.Contains(diagnostics, d => d.Id == "UA001" &&
            d.GetMessage().Contains("Features.A -> Features.B") &&
            d.Location.GetLineSpan().Path.EndsWith("Features/A/A.cs"));
    }

    [Theory]
    [InlineData("UI", "Features/B", "ui-no-feature")]
    [InlineData("Infra", "Cad", "infra-isolation")]
    [InlineData("Cad", "Core/Excel", "cad-no-excel")]
    [InlineData("Core", "Infra", "core-isolation")]
    public async Task AdditionalLayerBoundariesUseSymbols(string source, string target, string rule)
    {
        var diagnostics = await Analyze(
            (source + "/Consumer.cs", "class Consumer { Other.Target value; }"),
            (target + "/Target.cs", "namespace Other { class Target {} }"));
        Assert.Contains(diagnostics, d => d.Id == "UA001" && d.GetMessage().Contains("[" + rule + "]"));
    }

    [Fact]
    public async Task PhysicalLayerWinsEvenInTheSameNamespace()
    {
        var diagnostics = await Analyze(
            ("Core/Consumer.cs", "namespace Example { class Consumer { Target value; } }"),
            ("Cad/Target.cs", "namespace Example { class Target {} }"));
        Assert.Contains(diagnostics, d => d.Id == "UA001" &&
            d.GetMessage().Contains("Core -> Cad: Example.Target"));
    }

    [Fact]
    public async Task ExtensionMethodDependencyUsesDeclaringType()
    {
        var diagnostics = await Analyze(
            ("Features/A/A.cs", "using Example; class A { int M() => 1.Foreign(); }"),
            ("Features/B/Extensions.cs", "namespace Example { static class Extensions { public static int Foreign(this int x) => x; } }"));
        Assert.Contains(diagnostics, d => d.Id == "UA001" &&
            d.GetMessage().Contains("Features.A -> Features.B: Example.Extensions"));
    }

    [Fact]
    public async Task UiAutoCadIsFlaggedExceptInRibbonBuilder()
    {
        var diagnostics = await Analyze(
            ("UI/RibbonBuilder.cs", "class RibbonBuilder { Autodesk.AutoCAD.ApplicationServices.Application app; }"),
            ("UI/Other.cs", "class Other { Autodesk.AutoCAD.ApplicationServices.Application app; }"));
        Assert.DoesNotContain(diagnostics, d => d.Id == "UA001" &&
            d.Location.GetLineSpan().Path.EndsWith("UI/RibbonBuilder.cs"));
        Assert.Contains(diagnostics, d => d.Id == "UA001" &&
            d.GetMessage().Contains("UI -> Autodesk") &&
            d.GetMessage().Contains("[ui-no-autocad]") &&
            d.Location.GetLineSpan().Path.EndsWith("UI/Other.cs"));
    }

    [Fact]
    public async Task NpoiIsConfinedToCore()
    {
        var diagnostics = await Analyze(
            ("Core/Excel.cs", "class Excel { NPOI.SS.UserModel.Workbook workbook; }"),
            ("Cad/Adapter.cs", "class Adapter { NPOI.SS.UserModel.Workbook workbook; }"),
            ("Features/Fill/Writer.cs", "class Writer { NPOI.SS.UserModel.Workbook workbook; }"));
        Assert.DoesNotContain(diagnostics, d => d.Id == "UA001" &&
            d.Location.GetLineSpan().Path.EndsWith("Core/Excel.cs"));
        Assert.Contains(diagnostics, d => d.Id == "UA001" &&
            d.GetMessage().Contains("Cad -> NPOI") &&
            d.GetMessage().Contains("[excel-in-core]"));
        Assert.Contains(diagnostics, d => d.Id == "UA001" &&
            d.GetMessage().Contains("Features.Fill -> NPOI") &&
            d.GetMessage().Contains("[excel-in-core]"));
    }

    [Fact]
    public async Task NestedNamespacesWithinOneFeatureAreLegal()
    {
        var diagnostics = await Analyze(
            ("Features/A/Deep/Consumer.cs", "namespace UNCAD.Features.A.Deep { class Consumer { UNCAD.Features.A.Helper helper; } }"),
            ("Features/A/Helper.cs", "namespace UNCAD.Features.A { class Helper {} }"));
        Assert.DoesNotContain(diagnostics, d => d.Id == "UA001");
    }

    [Fact]
    public async Task LocalFunctionsAreAttributedToTheEnclosingMember()
    {
        var diagnostics = await Analyze(
            ("Features/A/A.cs", "namespace UNCAD.Features.A { class A { void M() { void L() { var x = new UNCAD.Features.B.Deep.BType(); x.GetType(); } L(); } } }"),
            ("Features/B/BType.cs", "namespace UNCAD.Features.B.Deep { class BType { } }"));
        var violations = diagnostics
            .Where(d => d.Id == "UA001" && d.GetMessage().Contains("Features.A -> Features.B"))
            .ToArray();
        Assert.NotEmpty(violations);
        Assert.All(violations, d => Assert.Contains(" in UNCAD.Features.A.A.M(", d.GetMessage()));
        Assert.All(violations, d => Assert.DoesNotContain(".L(", d.GetMessage()));
    }

    [Fact]
    public async Task CoreAndSharedAreLegalAndCommentsAreNotDependencies()
    {
        var diagnostics = await Analyze(
            ("Features/A/A.cs", "class A { UNCAD.Core.Dto d; UNCAD.Features.Shared.Helper h; /* UNCAD.Features.B.Other */ }"),
            ("UI/View.cs", "class View { UNCAD.Core.Dto d; }"),
            ("Cad/Adapter.cs", "class Adapter { UNCAD.Core.Dto d; }"),
            ("Core/Dto.cs", "namespace UNCAD.Core { class Dto {} }"),
            ("Features/Shared/Helper.cs", "namespace UNCAD.Features.Shared { class Helper {} }"));
        Assert.DoesNotContain(diagnostics, d => d.Id == "UA001");
        Assert.Contains(diagnostics, d => d.Id == "UA002" && d.GetMessage() == "UI -> Core");
    }

    [Fact]
    public async Task CycleProducesBothEdges()
    {
        var diagnostics = await Analyze(
            ("Features/A/A.cs", "namespace UNCAD.Features.A { class A { UNCAD.Features.B.B b; } }"),
            ("Features/B/B.cs", "namespace UNCAD.Features.B { class B { UNCAD.Features.A.A a; } }"));
        var report = new GuardReport();
        report.Edges.UnionWith(diagnostics.Where(d => d.Id == "UA002").Select(d => d.GetMessage()));
        Assert.Equal(new[] { "Features.A", "Features.B" }, Assert.Single(report.Cycles()));
        Assert.Equal(2, diagnostics.Count(d => d.Id == "UA001"));
    }

    [Fact]
    public void BaselineIgnoresLineMovesButRejectsExtraOccurrencesAndNewTargets()
    {
        var baseline = new GuardReport();
        var old = new Finding("src/UNCAD/Core/C.cs", 2, "Core -> Cad: Target [core-isolation]");
        baseline.Violations.Add(old);
        var current = new GuardReport();
        current.Violations.Add(old with { Line = 20 });
        Assert.Empty(current.AdditionsOver(baseline));
        current.Violations.Add(old with { Line = 25 });
        current.Violations.Add(old with { Line = 30, Message = "Core -> UI: View [core-isolation]" });
        Assert.Equal(new[] { 25, 30 }, current.AdditionsOver(baseline).Select(f => f.Line));
        current.Violations.Add(old with { Path = "src/UNCAD/Core/New.cs", Line = 1 });
        Assert.Contains(current.AdditionsOver(baseline),
            finding => finding.Path == "src/UNCAD/Core/New.cs");
    }

    [Fact]
    public void SarifRequiresAnalyzerMarkerAndNormalizesCheckoutPath()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"runs":[{"results":[]}]}""");
            Assert.Throws<InvalidDataException>(() => GuardReport.Read(path));
            File.WriteAllText(path, """
                {"runs":[{"results":[
                  {"ruleId":"UA000"},
                  {"ruleId":"UA001","message":{"text":"violation"},"locations":[{"physicalLocation":{"artifactLocation":{"uri":"file:///D:/repo/head/src/UNCAD/Core/A.cs"},"region":{"startLine":3}}}]},
                  {"ruleId":"UA002","message":{"text":"Core -> Cad"}}
                ]}]}
                """);
            var report = GuardReport.Read(path);
            Assert.Equal("src/UNCAD/Core/A.cs", Assert.Single(report.Violations).Path);
            Assert.Contains("Core -> Cad", report.Edges);
            File.WriteAllText(path, """{"runs":[{"results":[{"ruleId":"UA000"},{"ruleId":"AD0001"}]}]}""");
            Assert.Throws<InvalidDataException>(() => GuardReport.Read(path));
        }
        finally { File.Delete(path); }
    }
}
