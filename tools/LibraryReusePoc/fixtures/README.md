# Library-reuse golden fixtures (#23)

These are small, synthetic golden fixtures used by `tools/LibraryReusePoc` and by
`tests/UNCAD.Tests/LibraryReuseHistoricalFixturesTests.cs`. They contain no
customer data, no real drawings, no real licence/account values and no settings
exported from a user machine.

| File | What it represents | Provenance |
|---|---|---|
| `configshare-v1-historical.json` | A frozen Base64 v1 config share code plus its expected items/checksum | Generated on 2026-12-15 with `ConfigShareCodec` from commit `41cc20e` (2.10.0), which introduced Base64 config sharing. The v1 encoder bytes are unchanged at `01f68dd`; only the decoder's acceptance of legacy versions changed at 3.2.0.6. |
| `frameinfo-v1-flat-historical.json` | A flat v1 `frameinfo_json` payload with the legacy `timestampUtc/command/before/after/note` change keys | Copied from `FrameInfoJsonCodecTests.Parse_ReadsLegacyV1FlatPayloadWithLegacyChangeKeys`; represents pre-v2 DWG payloads. |
| `frameinfo-v1-casefold-historical.json` | A minimal v1 payload with PascalCase keys only | Copied from `FrameInfoJsonCodecTests.Parse_AcceptsLegacyCaseAndRejectsDamagedPayload`; represents very old flat payloads. |
| `frameinfo-v2-pre-substitutions-historical.json` | A v2 payload with every section but without the D-060 `substitutions` key | Reconstructed from the documented pre-D-060 v2 shape (the 3.6.0 codec is the same minus `substitutions`, added by D-060 in 3.8.0.14). Synthetic values. |
| `operationlog-historical.jsonl` | Historical JSONL shape: two valid rows (one with the legacy single-string `outputPaths`) and one corrupt row | The JSONL contract is unchanged since 2.10.0 (`OperationLog.cs` has no diff from `41cc20e` to `01f68dd`). Synthetic values. |

The fixtures are frozen evidence for compatibility checks, not acceptance of a
migration. `LibraryReusePoc` compares JSON representations and round-trips;
`LibraryReuseHistoricalFixturesTests` exercises the real `ConfigShareCodec`,
`FrameInfoJsonCodec` and `OperationLog` readers against the same files.
