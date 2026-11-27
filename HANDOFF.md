# Public handoff

## Synthetic CANalyzer comparison fixture

- Fixture: `tests/RbgCanInsight.Tests/fixtures/vector_canalyzer_compare/minimal.asc` and `minimal.dbc`.
- The hand-authored pair contains two standard CAN frames (ID `0x123`) and a two-signal little-endian DBC definition. It contains no real trace data or private dependencies.
- Verified in CAN Insight with `VectorCanalyzerComparisonFixtureTests.MinimalAscAndDbcFixtureImportsAndDecodesExpectedSignals`: two frames imported, no rejected records, temperature decoded as 10 and 11 °C, and `Enabled` as 1 and 0.
- Targeted command: `dotnet test tests/RbgCanInsight.Tests/RbgCanInsight.Tests.csproj --no-restore --filter FullyQualifiedName~VectorCanalyzerComparisonFixtureTests` — passed (1 test).
- This verifies CAN Insight's own ASC import and DBC decoding only. Import or comparison in Vector CANalyzer has not been performed; the fixture is synthetic, not a Vector-generated capture.

## Current verification snapshot

- Full test suite: `dotnet test tests/RbgCanInsight.Tests/RbgCanInsight.Tests.csproj -c Release --nologo --verbosity quiet -p:WarningLevel=0` — 1,968 passed, 0 failed, 0 skipped; 22 seconds.
- Headless synthetic benchmark: `dotnet build tools/RbgCanInsight.PerfBench/RbgCanInsight.PerfBench.csproj -c Release --no-restore --verbosity quiet`, then `pwsh -NoProfile -File tools/RbgCanInsight.PerfBench/run-bench.ps1 -Sizes 100000 -Reps 3 -Work (Join-Path (Get-Location) 'artifacts/perfbench-100k') -SkipCli -GuardMB 2048`.
- The benchmark generated 100,000-frame ASC and BLF traces and ran three fresh-process repetitions per format. All six reports had zero rejected records, no reported problems and the same canonical SHA-256 (`5FA6800519746D73711AB0316D53AA03560951EA4A733A03B5233AB6006457B3`).

| Format | Import median | Import throughput | Sampled stage peak working set |
| --- | ---: | ---: | ---: |
| ASC (6,275,869 bytes) | 1,083.2 ms | 92,315 frames/s | 67 MB |
| BLF (2,450,912 bytes) | 312.6 ms | 319,860 frames/s | 88 MB |

| Stage median | ASC | BLF |
| --- | ---: | ---: |
| Verify | 122.9 ms | 114.1 ms |
| Statistics | 129.8 ms | 102.4 ms |
| DBC decode | 378.6 ms | 336.7 ms |
| UDS analysis | 157.8 ms | 128.4 ms |
| Seek | 325.8 ms | 224.8 ms |
| Timeline | 716.9 ms | 736.8 ms |

- Benchmark reports and generated traces are local-only under the ignored `artifacts/perfbench-100k/` directory; they are not committed by this handoff.
- These measurements cover synthetic inputs and headless PerfBench stages. The CLI end-to-end probe was skipped, no GUI measurement was performed, and the results make no before/after or real-trace performance claim.

## CAN FD ASC fidelity

Labeled BRS/ESI ASC records now preserve payload and BRS, with malformed DLC and truncated records rejected. The current `CanFrameFlags` model does not represent ESI, so ESI is parsed but not preserved; do not claim complete CAN FD flag fidelity. This remains to be implemented consistently across import, analysis and export. The labeled syntax is covered by synthetic tests, not an independently captured Vector trace.
