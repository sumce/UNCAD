# Code health report

Related: #13. This is a non-blocking advisory, not an automatic cleanup tool.

Run from a Windows checkout with PowerShell 7, .NET SDK 10 and access to NuGet:

```powershell
pwsh -NoProfile -File scripts/check-code-health.ps1
```

The separate `code-health` workflow uses the same script on a hosted Windows runner.
Read `tmp/code-health/report.txt` and `build.log` (CI artifact: `code-health`).
The opt-in `CodeHealthAudit` MSBuild property enables selected compiler and IDE
diagnostics in the production UNCAD project. Ordinary builds do not enable it.
Compiler warnings from referenced projects may also appear in the log.
Findings do not fail the job; build or tool failures make the audit incomplete
and fail this separate job. Do not require this advisory check for merges.

The resource scan groups identical committed Git blobs, including intentional
bundle/vendor copies. It does not imply that a copy can be removed. In a dirty
local checkout the resource scan represents HEAD and the build represents the
working tree.

## Review rules

- Record path, line, member, references, why obsolete, deletion risk and validation.
- Check XAML events/bindings, CAD attributes and command strings, reflection,
  serialized payloads, JS, configuration and tests before removing a member.
- Preserve migration paths for existing DWG/BOQ files until supported versions
  and fixtures demonstrate that removal is safe.
- Compare installer/build packaging and MIT notice requirements before resource
  deduplication.
- Submit small independent PRs. No automatic fixes or deletion.
- Hosted compile uses AutoCAD NuGet reference assemblies; it is not a substitute
  for full xUnit and AutoCAD runtime tests on a properly provisioned machine.

This first version covers selected Roslyn/compiler warnings and exact resource
duplicates, not a full call graph or automated proof of unused public APIs,
configurations, commands, packages or JS fields. Those require separate analysis.
