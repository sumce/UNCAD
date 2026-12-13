using UNCAD.ArchitectureGuard.Gate;

if (args.Length is < 1 or > 2)
{
    Console.Error.WriteLine("Usage: ArchitectureGuard.Gate <current.sarif> [base.sarif]");
    return 2;
}
try
{
    var current = GuardReport.Read(args[0]);
    Console.WriteLine($"Semantic architecture: {current.Violations.Count} occurrence(s).");
    foreach (var finding in current.Violations)
        Console.WriteLine($"{finding.Path}:{finding.Line}: {finding.Message}");

    Console.WriteLine("Dependency graph (first-party and external edges):");
    foreach (var edge in current.Edges.OrderBy(x => x, StringComparer.Ordinal))
        Console.WriteLine("  " + edge);
    foreach (var cycle in current.Cycles())
        Console.WriteLine("  Cycle (mutually reachable modules): " + string.Join(", ", cycle));

    if (args.Length == 1) return 0;
    var baseline = GuardReport.Read(args[1]);
    var added = current.AdditionsOver(baseline);
    Console.WriteLine($"Baseline: {baseline.Violations.Count}; added occurrence(s): {added.Count}.");
    foreach (var finding in added)
        Console.Error.WriteLine($"NEW {finding.Path}:{finding.Line}: {finding.Message}");
    return added.Count == 0 ? 0 : 1;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Architecture report invalid: " + ex.Message);
    return 2;
}
