using System.Text.Json;

namespace UNCAD.ArchitectureGuard.Gate;

public sealed record Finding(string Path, int Line, string Message);

public sealed class GuardReport
{
    public List<Finding> Violations { get; } = new();
    public HashSet<string> Edges { get; } = new(StringComparer.Ordinal);

    public static GuardReport Read(string path)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        var report = new GuardReport();
        var marker = false;
        foreach (var run in document.RootElement.GetProperty("runs").EnumerateArray())
        {
            if (!run.TryGetProperty("results", out var results)) continue;
            foreach (var result in results.EnumerateArray())
            {
                var id = result.GetProperty("ruleId").GetString();
                // A compiler/analyzer failure must never be interpreted as an empty baseline.
                if (id is "AD0001" or "AD0002" or "CS8032" or "CS8033" or "CS9057" or "CS8784" or "CS8785" or "CS8786")
                    throw new InvalidDataException("Compiler/analyzer failure: " + id);
                if (id == "UA000") { marker = true; continue; }
                if (id is not ("UA001" or "UA002")) continue;
                var message = result.GetProperty("message").GetProperty("text").GetString()
                    ?? throw new InvalidDataException("Missing diagnostic message");
                if (id == "UA002") { report.Edges.Add(message); continue; }
                var location = result.GetProperty("locations")[0].GetProperty("physicalLocation");
                var uri = location.GetProperty("artifactLocation").GetProperty("uri").GetString()
                    ?? throw new InvalidDataException("Missing diagnostic location");
                var line = location.GetProperty("region").GetProperty("startLine").GetInt32();
                report.Violations.Add(new Finding(NormalizePath(uri), line, message));
            }
        }
        if (!marker) throw new InvalidDataException("UA000 marker missing; analyzer did not execute.");
        return report;
    }

    private static string NormalizePath(string uri)
    {
        var normalized = "/" + Uri.UnescapeDataString(uri).Replace('\\', '/').TrimStart('/');
        const string marker = "/src/UNCAD/";
        var index = normalized.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index < 0) throw new InvalidDataException("Unexpected source path: " + uri);
        return normalized[(index + 1)..];
    }

    // Match counts, not line numbers: inserting comments/reformatting must not create
    // violations, while adding another reference to the same symbol must still fail.
    public IReadOnlyList<Finding> AdditionsOver(GuardReport baseline)
    {
        var remaining = baseline.Violations.GroupBy(f => (f.Path, f.Message))
            .ToDictionary(g => g.Key, g => g.Count());
        var added = new List<Finding>();
        foreach (var finding in Violations.OrderBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Line))
        {
            var key = (finding.Path, finding.Message);
            if (remaining.TryGetValue(key, out var count) && count > 0)
                remaining[key] = count - 1;
            else
                added.Add(finding);
        }
        return added;
    }

    public IReadOnlyList<string[]> Cycles()
    {
        var graph = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var edge in Edges)
        {
            var parts = edge.Split(" -> ", StringSplitOptions.None);
            if (parts.Length != 2) throw new InvalidDataException("Invalid graph edge: " + edge);
            if (!graph.TryGetValue(parts[0], out var targets))
                graph[parts[0]] = targets = new HashSet<string>(StringComparer.Ordinal);
            targets.Add(parts[1]);
        }
        HashSet<string> Reachable(string start)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>();
            pending.Push(start);
            while (pending.TryPop(out var node))
                if (seen.Add(node) && graph.TryGetValue(node, out var targets))
                    foreach (var target in targets) pending.Push(target);
            return seen;
        }

        var groups = new List<string[]>();
        var assigned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in graph.Keys.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (assigned.Contains(source)) continue;
            var group = Reachable(source).Where(target => Reachable(target).Contains(source))
                .OrderBy(x => x, StringComparer.Ordinal).ToArray();
            assigned.UnionWith(group);
            if (group.Length > 1) groups.Add(group);
        }
        return groups;
    }
}
