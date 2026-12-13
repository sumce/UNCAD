using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace UNCAD.ArchitectureGuard
{
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    public sealed class LayerDependencyAnalyzer : DiagnosticAnalyzer
    {
        // The marker makes a missing/disabled analyzer a gate failure, not a false green.
        private static readonly DiagnosticDescriptor Marker = new DiagnosticDescriptor(
            "UA000", "Architecture guard executed", "Architecture guard executed",
            "Architecture", DiagnosticSeverity.Warning, true,
            customTags: new[] { WellKnownDiagnosticTags.NotConfigurable });
        private static readonly DiagnosticDescriptor Violation = new DiagnosticDescriptor(
            "UA001", "Forbidden architecture dependency", "{0} -> {1}: {2} [{3}] in {4}",
            "Architecture", DiagnosticSeverity.Warning, true,
            customTags: new[] { WellKnownDiagnosticTags.NotConfigurable });
        private static readonly DiagnosticDescriptor Edge = new DiagnosticDescriptor(
            "UA002", "Architecture dependency edge", "{0} -> {1}",
            "Architecture", DiagnosticSeverity.Warning, true,
            customTags: new[] { WellKnownDiagnosticTags.NotConfigurable });

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
            ImmutableArray.Create(Marker, Violation, Edge);

        public override void Initialize(AnalysisContext context)
        {
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.EnableConcurrentExecution();
            context.RegisterCompilationAction(c =>
            {
                if (c.Compilation.SyntaxTrees.Any(t => RelativeSourcePath(t.FilePath) != null))
                    c.ReportDiagnostic(Diagnostic.Create(Marker, Location.None));
            });
            context.RegisterSemanticModelAction(AnalyzeTree);
        }

        private static void AnalyzeTree(SemanticModelAnalysisContext context)
        {
            var model = context.SemanticModel;
            var token = context.CancellationToken;
            var path = RelativeSourcePath(model.SyntaxTree.FilePath);
            if (path == null) return;
            var source = SourceModule(path);
            var edges = new HashSet<string>(StringComparer.Ordinal);

            foreach (var node in model.SyntaxTree.GetRoot(token).DescendantNodes())
            {
                token.ThrowIfCancellationRequested();
                var targets = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
                if (node is UsingDirectiveSyntax import)
                {
                    if (import.Name == null) continue;
                    AddTarget(model.GetSymbolInfo(import.Name, token).Symbol, targets);
                }
                else if (node is SimpleNameSyntax name)
                {
                    // Namespace declarations and using qualifiers are not individual usages.
                    if (IsDeclarationOrImportName(name)) continue;
                    var symbol = model.GetSymbolInfo(name, token).Symbol;
                    if (!(symbol is INamespaceSymbol))
                        AddTarget(symbol, targets);
                    AddTarget(model.GetTypeInfo(name, token).Type, targets);
                }
                else if (node is ImplicitObjectCreationExpressionSyntax creation)
                {
                    AddTarget(model.GetTypeInfo(creation, token).Type, targets);
                }
                else continue;

                var reported = new HashSet<string>(StringComparer.Ordinal);
                foreach (var referenced in targets)
                {
                    var target = referenced is INamedTypeSymbol named ? named.OriginalDefinition : referenced;
                    var module = TargetModule(target);
                    if (module == null || module == source) continue;
                    if (edges.Add(module))
                        context.ReportDiagnostic(Diagnostic.Create(Edge, node.GetLocation(), source, module));

                    string rule = ForbiddenRule(source, module, path, target);
                    if (rule == null) continue;
                    var name = target.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
                    if (reported.Add(module + "|" + name + "|" + rule))
                        context.ReportDiagnostic(Diagnostic.Create(Violation, node.GetLocation(),
                            source, module, name, rule,
                            EnclosingMember(model.GetEnclosingSymbol(node.SpanStart, token))));
                }
            }
        }

        private static string EnclosingMember(ISymbol symbol)
        {
            // A local function or lambda is an implementation detail of its
            // enclosing member. Attribute the dependency to the member so moving
            // existing code into a local function is not reported as new debt.
            while (symbol is IMethodSymbol method &&
                   (method.MethodKind == MethodKind.LocalFunction ||
                    method.MethodKind == MethodKind.AnonymousFunction))
                symbol = method.ContainingSymbol;
            return symbol?.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat)
                ?? "<global>";
        }

        private static bool IsDeclarationOrImportName(SimpleNameSyntax name)
        {
            SyntaxNode current = name;
            while (current.Parent is NameSyntax) current = current.Parent;
            return current.Parent is BaseNamespaceDeclarationSyntax ||
                   current.Parent is UsingDirectiveSyntax;
        }

        // Keep concrete referenced types, including generic arguments, arrays, inferred
        // locals and reduced extension methods. Do not load or execute target assemblies.
        private static void AddTarget(ISymbol symbol, HashSet<ISymbol> targets)
        {
            switch (symbol)
            {
                case IAliasSymbol alias:
                    AddTarget(alias.Target, targets);
                    break;
                case INamespaceSymbol ns:
                    targets.Add(ns);
                    break;
                case INamedTypeSymbol type when type.TypeKind != TypeKind.Error:
                    if (!targets.Add(type)) return;
                    foreach (var argument in type.TypeArguments) AddTarget(argument, targets);
                    AddTarget(type.ContainingType, targets);
                    break;
                case IArrayTypeSymbol array:
                    AddTarget(array.ElementType, targets);
                    break;
                case IPointerTypeSymbol pointer:
                    AddTarget(pointer.PointedAtType, targets);
                    break;
                case IMethodSymbol method:
                    AddTarget((method.ReducedFrom ?? method).ContainingType, targets);
                    AddTarget(method.ReturnType, targets);
                    foreach (var argument in method.TypeArguments) AddTarget(argument, targets);
                    break;
                case IPropertySymbol property:
                    AddTarget(property.ContainingType, targets);
                    AddTarget(property.Type, targets);
                    break;
                case IFieldSymbol field:
                    AddTarget(field.ContainingType, targets);
                    AddTarget(field.Type, targets);
                    break;
                case IEventSymbol evt:
                    AddTarget(evt.ContainingType, targets);
                    AddTarget(evt.Type, targets);
                    break;
                case IParameterSymbol parameter:
                    AddTarget(parameter.Type, targets);
                    break;
                case ILocalSymbol local:
                    AddTarget(local.Type, targets);
                    break;
            }
        }

        private static string RelativeSourcePath(string path)
        {
            const string marker = "/src/UNCAD/";
            var normalized = path.Replace('\\', '/');
            if (normalized.StartsWith("src/UNCAD/", StringComparison.OrdinalIgnoreCase))
                normalized = "/" + normalized;
            int index = normalized.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return null;
            string relative = normalized.Substring(index + marker.Length);
            if (relative.Split('/').Any(p => p.Equals("obj", StringComparison.OrdinalIgnoreCase)
                || p.Equals("bin", StringComparison.OrdinalIgnoreCase))) return null;
            return relative;
        }

        private static string SourceModule(string path)
        {
            var parts = path.Split('/');
            if (parts.Length > 2 && parts[0] == "Features") return "Features." + parts[1];
            if (parts.Length > 1 && IsLayer(parts[0])) return parts[0];
            return "Host";
        }

        private static bool IsLayer(string value) =>
            value == "Core" || value == "Cad" || value == "Infra" || value == "UI" || value == "Features";

        private static bool IsWithin(string value, string prefix) =>
            value == prefix || value.StartsWith(prefix + ".", StringComparison.Ordinal);

        private static string TargetModule(ISymbol symbol)
        {
            // Source location wins over namespace: a misplaced type must not evade the guard.
            var modules = symbol is INamespaceSymbol ? Array.Empty<string>() :
                symbol.Locations.Where(l => l.IsInSource && l.SourceTree != null)
                    .Select(l => RelativeSourcePath(l.SourceTree.FilePath))
                    .Where(p => p != null).Select(SourceModule).Distinct(StringComparer.Ordinal).ToArray();
            if (modules.Length == 1) return modules[0];
            string ns = symbol is INamespaceSymbol n ? n.ToDisplayString() :
                symbol.ContainingNamespace?.ToDisplayString() ?? "";
            if (ns.StartsWith("UNCAD.", StringComparison.Ordinal))
            {
                var parts = ns.Split('.');
                if (parts.Length > 2 && parts[1] == "Features") return "Features." + parts[2];
                if (IsLayer(parts[1])) return parts[1];
            }
            if (IsWithin(ns, "Autodesk")) return "Autodesk";
            if (IsWithin(ns, "NPOI")) return "NPOI";
            if (IsWithin(ns, "System.Windows") || IsWithin(ns, "Wpf.Ui") ||
                IsWithin(ns, "Microsoft.Web.WebView2.Wpf") || IsWithin(ns, "Microsoft.Web.WebView2.WinForms"))
                return "DesktopUI";
            return null;
        }

        private static string ForbiddenRule(string source, string target, string path, ISymbol symbol)
        {
            bool feature = IsWithin(target, "Features");
            if (target == "NPOI" && source != "Core") return "excel-in-core";
            if (source == "Core" && (target == "Autodesk" || target == "DesktopUI" ||
                target == "Cad" || target == "Infra" || target == "UI" || feature))
                return "core-isolation";
            if (source == "Cad")
            {
                if (target == "UI" || feature || target == "DesktopUI")
                    return "cad-isolation";
                string ns = symbol is INamespaceSymbol n ? n.ToDisplayString() :
                    symbol.ContainingNamespace?.ToDisplayString() ?? "";
                if (target == "Core" && (IsWithin(ns, "UNCAD.Core.Excel") ||
                    symbol.Locations.Any(l => l.IsInSource && l.SourceTree != null &&
                        (RelativeSourcePath(l.SourceTree.FilePath)?.StartsWith("Core/Excel/", StringComparison.Ordinal) ?? false))))
                    return "cad-no-excel";
                // Existing textual rules do not distinguish logging from other Infra APIs.
                // Record Cad -> Infra edges for the next debt-removal phase.
            }
            if (source == "Infra" && (target == "Cad" || target == "UI" || feature))
                return "infra-isolation";
            if (source == "UI" && feature) return "ui-no-feature";
            if (source == "UI" && target == "Autodesk" && path != "UI/RibbonBuilder.cs")
                return "ui-no-autocad";
            if (IsWithin(source, "Features") && feature && target != "Features.Shared" &&
                target != source && target != "Features")
                return "cross-feature";
            return null;
        }
    }
}
