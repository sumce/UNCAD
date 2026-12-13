using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace UNCAD.Tests
{
    // File-only contracts: also selected by the Hosted BundleLoadingTests filter.
    public class DependencyBundleLoadingTests
    {
        [Fact]
        public void CompileOnlyReferences_DoNotCopyAutoCadRuntime()
        {
            XElement props = Load("msbuild/AutoCAD.CompileReferences.props");
            var references = props.Descendants("Reference").ToArray();
            Assert.Equal(3, references.Length);
            Assert.All(references, item => Assert.Equal("False", (string)item.Element("Private")));
            var packages = props.Descendants("PackageReference").ToArray();
            Assert.Equal(3, packages.Length);
            Assert.All(packages, item =>
            {
                Assert.Equal("$(AutoCadNuGetVersion)", (string)item.Attribute("Version"));
                Assert.Equal("runtime", (string)item.Attribute("ExcludeAssets"));
                Assert.Equal("all", (string)item.Attribute("PrivateAssets"));
            });

            foreach (string path in new[]
            {
                "src/UNCAD/UNCAD.csproj",
                "src/UNCAD.BatchPlot/UNCAD.BatchPlot.csproj",
                "tests/UNCAD.CadIntegration/UNCAD.CadIntegration.csproj"
            })
            {
                XElement project = Load(path);
                Assert.Contains(project.Elements("Import"), item =>
                    (string)item.Attribute("Project") == @"..\..\msbuild\AutoCAD.CompileReferences.props");
                Assert.DoesNotContain(project.Descendants("PackageReference"), item =>
                    ((string)item.Attribute("Include") ?? "").StartsWith("AutoCAD.NET", StringComparison.Ordinal));
            }
        }

        [Fact]
        public void TestReferences_KeepRuntimeCopyPolicy()
        {
            XElement project = Load("tests/UNCAD.Tests/UNCAD.Tests.csproj");
            Assert.DoesNotContain(project.Elements("Import"), item =>
                ((string)item.Attribute("Project") ?? "").Contains("AutoCAD.CompileReferences.props"));
            var references = project.Descendants("Reference")
                .Where(item => new[] { "AcMgd", "AcDbMgd", "AcCoreMgd", "AdWindows" }
                    .Contains((string)item.Attribute("Include"))).ToArray();
            Assert.Equal(4, references.Length);
            Assert.All(references, item => Assert.Equal("True", (string)item.Element("Private")));
            var packages = project.Descendants("PackageReference").Where(item =>
                ((string)item.Attribute("Include") ?? "").StartsWith("AutoCAD.NET", StringComparison.Ordinal)).ToArray();
            Assert.Equal(3, packages.Length);
            Assert.All(packages, item => Assert.Null(item.Attribute("ExcludeAssets")));
            Assert.Contains(project.Elements("Target"), item => (string)item.Attribute("Name") == "CopyAutoCadAssemblies");
        }

        [Fact]
        public void Pdfium_UsesResolvedPackagePathAndRejectsMissingNativePayload()
        {
            XElement project = Load("src/UNCAD.BatchPlot/UNCAD.BatchPlot.csproj");
            XElement package = Assert.Single(project.Descendants("PackageReference")
                .Where(item => (string)item.Attribute("Include") == "Docnet.Core"));
            Assert.Equal("true", (string)package.Attribute("GeneratePathProperty"));

            XElement native = Assert.Single(project.Descendants("None")
                .Where(item => (string)item.Attribute("Link") == "pdfium.dll"));
            const string path = @"$(PkgDocnet_Core)\runtimes\win-x64\native\pdfium.dll";
            Assert.Equal(path, (string)native.Attribute("Include"));
            Assert.Equal("PreserveNewest", (string)native.Element("CopyToOutputDirectory"));
            XElement target = Assert.Single(project.Elements("Target")
                .Where(item => (string)item.Attribute("Name") == "CheckPdfiumNativePayload"));
            XElement error = Assert.Single(target.Elements("Error"));
            Assert.Contains("!Exists('" + path + "')", (string)error.Attribute("Condition"));
        }

        private static XElement Load(string path)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return XDocument.Load(Path.Combine(root, path)).Root;
        }
    }
}
