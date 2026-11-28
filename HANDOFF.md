# Public handoff

## v5.3.0 Release verification snapshot

- **Engineering verification (`pwsh -NoProfile -File tools/verify-engineering.ps1 -SkipRestore`)**: exited `0` (Release solution build 0 errors; `RbgCanInsight.Tests` **2,020/2,020 passed**, 0 failed, 0 skipped; `RbgCanInsight.GuiVerify` passed all required checks with only `LocalOemConfigured: false` in `artifacts/gui-verification/gui-verification.json`).
- **Targeted FlaUI GUI tests**: **10/10 passed** (`GuiVectorImportTests` 2/2, `GuiNativeAnalysisConfigurationTests` 4/4, `GuiCanFdEsiExportWorkflowTests` 2/2, `GuiErrorFrameExportWorkflowTests` 1/1, `GuiAnalysisToolsContentTests.J1939MultiLoggerReportShowsSeparateLoggerColumnInRealGui` 1/1).
- **Vector configuration import**: non-destructive import for `.vector-snapshot.json`, `.xvp` (including 5+ field `SymbolConfiguration`, `AlarmGeneralSettings` min/max bounds, and DBC cross-matching), and `.vsysvar` (including `<valuetable>`); selective import checkboxes, status filter, search box, `.rbgconfig` export, Dashboard `"Import Vector…"` button, and drag-and-drop routing. `.cfg` files remain explicitly reported as unsupported for direct parsing without Vector COM.
- **Trace regression**: `TraceRegressionAnalyzer.CompareSignals` now groups by `CrossRecordingKey` so standalone candidate traces match logger-indexed baseline traces, with an explicit `Info` finding when multiple logger series share a key.

## Synthetic CANalyzer comparison fixture

- Fixture: `tests/RbgCanInsight.Tests/fixtures/vector_canalyzer_compare/minimal.asc` and `minimal.dbc`.
- The hand-authored pair contains two standard CAN frames (ID `0x123`) and a two-signal little-endian DBC definition. It contains no real trace data or private dependencies.
- Verified in CAN Insight with `VectorCanalyzerComparisonFixtureTests.MinimalAscAndDbcFixtureImportsAndDecodesExpectedSignals`: two frames imported, no rejected records, temperature decoded as 10 and 11 °C, and `Enabled` as 1 and 0. In the synthetic CANalyzer comparison, only the second frame was checked: 11 °C and `Enabled=0`; the first frame remains unverified.
- Targeted command: `dotnet test tests/RbgCanInsight.Tests/RbgCanInsight.Tests.csproj --no-restore --filter FullyQualifiedName~VectorCanalyzerComparisonFixtureTests` — passed (1 test).
- The automated test verifies CAN Insight's own ASC import and DBC decoding. The reported CANalyzer comparison is limited to the second synthetic frame; the first was not verified. The fixture is hand-authored, not a Vector-generated capture.

## Current verification snapshot

- Final full test suite: `dotnet test tests/RbgCanInsight.Tests/RbgCanInsight.Tests.csproj -c Release --nologo --verbosity quiet -p:WarningLevel=0` — 1,980 passed, 0 failed, 0 skipped.
- GUI check: `GuiNativeAnalysisConfigurationTests` passed 4/4 on both base commit `4832031` and the subsequent ESI/export-warning working tree. The separate ESI prompt scenarios below also passed.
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

Labeled BRS/ESI ASC records preserve payload, BRS and ESI known/passive state; the positional form is covered as well. Malformed DLC and truncated records are rejected. This syntax is covered by synthetic tests, not an independently captured Vector trace. Cross-format limitations and qualification status are documented below.

## CAN FD ESI state preservation — local implementation

- `CanFrame` now distinguishes unknown ESI from known ESI=0 (sender Error Active) and ESI=1 (sender Error Passive) using two spare `CanFrameFlags` bits. The existing flags byte and disk-backed frame record size are unchanged.
- ASC import maps ESI for both labeled (`BRS … ESI …`) and positional CAN-FD records. BLF import maps ESI only when the BLF record marks the frame as CAN FD: `CAN_FD_MESSAGE` bit `0x04` and `CAN_FD_MESSAGE_64` bit `0x4000`.
- BLF export preserves known active/passive values. Unknown ESI is rejected by default with an actionable error; an explicit API policy `AssumeErrorActive` writes ESI=0 and is lossy. Output is staged in a sibling temporary file and replaces the destination only after a complete export.
- GUI BLF actions now ask for confirmation when the selection contains FD frames with unknown ESI. The prompt states that continuing writes ESI=0 / Error Active for those frames. Declining cancels before opening output. CLI `convert`, `merge`, `cut` and `shift` accept `--assume-esi-active` as the explicit lossy choice; without the option they fail clearly and create no BLF output.
- Compatibility note: callers that previously exported FD frames from sources without ESI will now see a strict error by default. They can explicitly confirm the GUI prompt or pass the CLI option. The strict default avoids silently asserting Error Active.
- MDF4 now maps its `ESI` channel on import and preserves known active/passive ESI on export. FD frames with unknown ESI are skipped and counted in `UnknownEsiFramesSkipped`; GUI and CLI warnings include that count. MDF4 still has its documented time/direction limitations. PCAPNG import continues to report ESI as unrepresented. CSV omits every CAN flag; TRC 2.1 omits error/CAN-FD/BRS/ESI flags. GUI and CLI now warn with the affected frame count after these text exports. ASC writer is classic-only and now rejects FD frames before replacing output, because no verified FD record writer exists. Do not claim universal cross-format ESI round-trip.
- `TraceVerify --export-blf=<path>` uses strict BLF policy and reports an actionable error instead of throwing unhandled; `--assume-esi-active` is an explicit opt-in for the lossy ESI=0 fallback and requires `--export-blf`.
- After full-suite results reported 3 failures in the random ASC/MDF4 exporter property test and ASC fuzz seed generation, those tests were corrected to assert the documented atomic ASC FD rejection and MDF4 unknown-ESI skip counts. Focused validation: `dotnet test tests\RbgCanInsight.Tests\RbgCanInsight.Tests.csproj --no-restore -c Release --nologo --verbosity quiet -p:WarningLevel=0 --filter "FullyQualifiedName~ParserFuzzTests.RoundTrip_RandomFrames_ExportThenImport|FullyQualifiedName~ParserFuzzTests.Fuzz_Asc|FullyQualifiedName~CliCommandsTests.ConvertWarnsWhenTextOutputOmitsCanFdFlags|FullyQualifiedName~CanFdEsiTests|FullyQualifiedName~Mdf4WriterTests"` — 18 passed, 0 failed. App build passed with 0 warnings/errors after adding CSV/TRC UI warnings. The final full suite is 1,980/1,980; GUI 4/4 also passed on the ESI working tree, with separate ESI prompt coverage recorded below. All examples/tests use synthetic data.
- Targeted validation after the UI/CLI choice was added: `dotnet test tests\RbgCanInsight.Tests\RbgCanInsight.Tests.csproj --no-restore -c Release --nologo --verbosity quiet -p:WarningLevel=0 --filter "FullyQualifiedName~CanFdEsiTests|FullyQualifiedName~BlfImporterTests|FullyQualifiedName~VectorGapOfflineTests|FullyQualifiedName~TraceImportTests|FullyQualifiedName~DiskBackedCanFrameStoreTests|FullyQualifiedName~CliCommandsTests"` — 98 passed, 0 failed. App build: `dotnet build src\RbgCanInsight.App\RbgCanInsight.App.csproj --no-restore -c Release --nologo --verbosity quiet -p:WarningLevel=0` — passed, zero warnings/errors.

## Vector CFG import and COM limits

- CAN Insight does not parse or import Vector `.cfg` files. Trace import supports trace formats; `.rbgconfig` is CAN Insight's own analysis-configuration format. The current `.cfg` probe identifies the extension as a possible Vector configuration and reports it as unsupported without reading its contents.
- The installed Vector CANalyzer COM help documents `Application.Open(path)`, the active `Configuration` object, and `Configuration.Save(path)`. This is an API for operating on a Vector application/configuration; `Save` is not a neutral CFG-to-JSON export. The COM object model documents `Configuration.GeneralSetup.DiagnosticsSetup.DiagDescriptions` and `DatabaseSetup.Databases`. Diagnostic-description metadata includes `FilePath` and `Interface`; database metadata includes path and channel.
- `MeasurementSetup.ImportMeasurementSetup(cfgPath)` is a documented Vector method for importing the measurement setup into the current target configuration. It is mutating: the documented behavior copies CAPL files and adjusts logging paths for the target configuration. It must not be treated as a read-only CFG inspection operation.
- The installed COM object catalogue has no documented `TraceWindow` or `GraphicsWindow` object/API for reading plotted curves, axis ranges, colors, series order, or window layout. `Signals` collections and `Signal` objects cover simulation signals or logging-export symbols/current signal values; `Exporter.Symbols` concerns data detected from logging sources for export/conversion. These are not Graphics/Trace presentation settings. Associated DBC files can be handled by CAN Insight's DBC importer, but this does not recover plot appearance.
- COM activation and `Application.Open` may operate on an application instance. The installed documentation does not provide a guarantee that a COM activation targets a separate process or cannot affect an already-open Vector instance. No COM call, configuration open, GUI operation, or measurement was performed for this review. Do not claim CFG or Graphics/Trace layout import until process isolation and the exact supported surface are qualified on an isolated copy.
- Local documentation reviewed: CANalyzer COM Interface and object reference (`Application`, `Configuration`, `MeasurementSetup`, `Signals`, `Signal`, `Exporter`, `ViewSynchronization`) and the installed Vector COM-server application note. These findings establish an inventory path for selected configuration metadata, not a complete CFG importer or visual-layout importer.

## ESI export GUI verification

`GuiCanFdEsiExportWorkflowTests` passed 2/2 on Windows with synthetic SocketCAN input. The tests verify cancellation leaves no output and explicit confirmation creates a BLF that decodes as CAN FD with ESI active. This is targeted GUI coverage; it is not a full FlaUI suite or verification against an independently recorded Vector capture.

## Full Windows GUI suite

On commit `4b2af2c`, `tools/run-flaui.ps1 -Configuration Release -SkipBuild` completed 230 tests: 229 passed and one failed. `GuiDataStudioTests.ExpertUdsTransactionGridFiltersByPhysicalLoggerWithoutReimport` failed with a UI Automation timeout in `GuiSession.Find` while waiting for status. A subsequent isolated `dotnet test ... --filter FullyQualifiedName~ExpertUdsTransactionGridFiltersByPhysicalLoggerWithoutReimport` passed 1/1. The complete run remains failed; the intermittent cause is not established. Full-run TRX is retained under ignored `artifacts/flaui/flaui-results.trx`.

## Chronological statistics correction

Timing statistics and incidents now sort only groups containing timestamp inversions; ordered groups use streaming accumulation. Source-aware overloads keep sources separate, but the main UI still uses legacy aggregate statistics by channel/ID; equal identifiers from different loggers may be mixed there. The fallback sort is not cancellable during an individual group sort.

In an isolated worktree at `4b2af2c`, the full unit suite with this fix passed 1,984/1,984. Synthetic 100k-frame import+stats runs (3 per format) measured median stats before/after: ASC 55.1/64.0 ms, BLF 52.4/61.6 ms; the observed slowdown is approximately 16–18%, while sampled memory was similar. This is an accuracy/performance tradeoff, not an optimization claim. The full PerfBench driver initially reported a hash mismatch on the base revision: its expected digest omitted the known-ESI flag now supplied by ASC/BLF import. After updating the synthetic model, the full driver passed one 100,000-frame repetition per format with matching ASC/BLF digest and no reported problems. This does not change the earlier timing comparison.

## Per-logger statistics view

Statistics offers Combined and Per logger scopes. Per-logger calculations are lazy and source-scoped; search and first/last navigation use the selected source, and analysis-report `statistics.csv` records the scope and logger. Coverage, DBC cycle analysis, trace health, network matrix and other secondary analyses remain combined and must not be described as source-isolated. Reload and release cancel and drain all source-statistics jobs before disposing frame storage; cancellation during an individual large fallback sort can still be delayed.

Validation on the modified tree: 1,985 unit tests passed; a deterministic task-drain test passed; the synthetic multi-logger FlaUI test passed, including report scope/logger and verifying that Open first selects Logger 2's uniquely marked frame. The Combined report GUI scenario also passed. The full 230-case FlaUI run above was on an earlier commit and was not repeated after this view change.

## Statistics accumulator optimization

On identical synthetic 1,000,000-frame ASC and BLF fixtures, five interleaved baseline/candidate runs per format measured median statistics time of 332.3 to 240.8 ms (ASC) and 338.3 to 243.0 ms (BLF). All import+stats runs reported correct; sampled working set was broadly similar. The candidate updates dictionary accumulators in place without changing grouping or ordering. Full unit suite on the isolated candidate: 1,985 passed. These measurements are machine/load dependent and do not represent GUI latency or real-world traces.

The GUI harness was then corrected: `AwaitStatus` previously evaluated the UIA status once outside the retry loop, allowing one transient COM timeout to fail immediately. Status reads now occur within polling, and timeout diagnostics cannot replace the original timeout. The affected scenario passed once after rebuilding the fix, in addition to three isolated passes before it. The original full run remains 229/230; it has not been repeated after the harness change.

## ISO-TP and UDS timestamp range

ISO-TP consecutive-frame timeout, source-byte indexing, UDS pairing and latency now use overflow-safe elapsed time after ordering checks. Synthetic signed-extreme tests ensure a long gap cannot wrap and be paired as an immediate response. Full unit suite in an isolated worktree at `26fb20a` plus this change passed 1,987/1,987; independent static review found no concrete defect. OBD and DiagnosticTimingAnalyzer were subsequently corrected as described below. XCP was subsequently addressed as described below.

## OBD and diagnostic timing range

OBD pairing now rejects a response that starts before a multi-frame request completes and uses overflow-safe elapsed time. Diagnostic timing calculations handle signed extremes; the 120-second scan skips out-of-window frames instead of assuming timestamp order. Tests cover extreme values, exact 5 s/50 ms boundaries, overlapping request/response and an out-of-order flow-control frame. Full isolated unit suite passed 1,993/1,993. For a synthetic complete 1,000,000-frame PDU spanning 999.999 seconds, Analyze-only median was 13.75 ms before this change and 15.78–16.68 ms after it (two sessions, five samples each after warmup); median allocation was 18,701,856 bytes in both. The scan may continue to the last PDU frame where it previously broke early; this is a correctness/performance tradeoff on that synthetic worst-case, not a general workload guarantee. XCP timing was subsequently addressed as described below.

After the UIA retry correction, the full FlaUI suite was repeated on the binary built from `26fb20a`: 231 passed, 0 failed, 0 skipped. The later ISO-TP/UDS and OBD/timing changes were not in that GUI binary; their isolated unit suites are reported separately above. The earlier 229/230 run remains historical evidence in `artifacts/flaui/full-before-retry-fix.trx`.

## XCP/CCP timestamp range

XCP/CCP expiration, pairing and endpoint suggestions now use overflow-safe elapsed times; negative timeout arguments are rejected, while zero permits only equal timestamps. Endpoint suggestions account for out-of-order frames using a per-channel suffix-minimum index. Targeted tests passed 14/14 and the full isolated unit suite passed 1,997/1,997; independent review found no concrete defect in the suffix bound. The index costs approximately 4 bytes per frame plus per-channel bookkeeping. On a synthetic ordered XCP dataset, five interleaved runs measured median 7.74 to 9.32 ms for 100,000 frames and 109.06 to 96.94 ms for 1,000,000 frames, with timings noisy; allocations increased by approximately 4 bytes per frame. These measurements do not cover pathological out-of-order input, which can require long scans. The decoder does not accept a logger identity, so a caller combining loggers with matching channels/IDs can still mix sources. A late XCP response can also be indistinguishable from the next FIFO response after a timeout; do not claim stronger correlation.

## XCP detection timestamp ordering (2026-11-28)

XCP/CCP auto-detection now avoids signed timestamp overflow and can find later-in-file responses after out-of-order timestamps. It indexes contiguous monotonic runs and suffix bounds to retain early exits for ordered and many out-of-window traces. Pathological alternating timestamps can still cause quadratic scans; run indexing adds approximately 12 bytes per run, up to roughly 12 MB per million frames in the worst case. Targeted XCP detection tests passed 14/14 and the full unit suite passed 2001/2001 locally. This is not a GUI or release acceptance test.

## J1939 timeout timestamps (2026-11-28)

J1939 session activity now remains monotonic when frames arrive out of timestamp order, and timeout comparisons avoid signed overflow across the full timestamp range. The J1939 transport suite passed 12/12 and the full unit suite passed 2003/2003 locally. These tests do not qualify GUI, installer, or vehicle behavior.

## ASC error-frame export (2026-11-28)

ASC export writes bus errors as ErrorFrame records instead of ordinary CAN data frames. The user is warned that error metadata and additional flags are not fully represented; ASC timestamps use microsecond precision. Synthetic round-trip test passed 1/1 and the Windows app built in Release with zero warnings and errors in an isolated worktree. GUI interaction and external Vector import of this new case remain unverified.

## J1939 multiple logger isolation (2026-11-28)

The J1939 report passes per-frame logger identity to transport reassembly. Sessions and their timeout watermarks are separated by logger; an unassigned logger remains Unknown. The report shows the source for reassembled messages and address claims. Without a source resolver, the public analyzer retains legacy combined-source behavior. Synthetic tests cover mixed-payload prevention and independent logger timeouts: J1939 14/14 passed; the app Release build passed with zero warnings and errors in an isolated worktree. Interactive GUI validation remains open.

## Partial Vector metadata project mapper (2026-11-28)

A library-only mapper converts a separately supplied, normalized metadata snapshot and approved files already staged beneath a project directory into a portable `.rbgproj`. It retains Vector qualifier and network metadata as uninterpreted project extension data and checks path boundaries, extensions, and ambiguous database bindings. Six synthetic tests passed, including project save/load/plan. This component does not open CFG files, acquire COM metadata, copy Vector files, import visual layouts, or expose a user-facing import workflow. Actual CFG compatibility remains open.


## TRC error-frame omission, Vector Configuration Import Manager, and verification (2026-11-28)

### Implemented source
- **TRC error-frame export (`src/RbgCanInsight.TraceIO/TraceExporter.cs`, `MainWindow.xaml.cs`, `TraceToolsWindow.xaml.cs`, `tools/RbgCanInsight.Cli/CliCommands.cs`)**: `WriteTrcAsync` omits CAN error frames (`frame.IsError`) instead of writing them as ordinary data/remote frames. Added `CountOmittedFrames` and `DescribeExportWarnings` to distinguish omitted error frames from exported frames with unrepresented flags (`TRC 2.1 omits CAN-FD/BRS/ESI flags and payloads above 8 bytes`), and wired CLI `convert` to emit `.asc` `ErrorFrame` metadata warnings as well.
- **Vector Configuration Import Manager (`src/RbgCanInsight.Analysis/Projects/VectorConfigurationImport.cs`, `src/RbgCanInsight.App/Projects/VectorComMetadataReader.cs`, `src/RbgCanInsight.App/Projects/VectorImportSummaryDialog.cs`, `MainWindow.xaml`, `MainWindow.AnalysisConfiguration.cs`, `CliCommands.cs`)**: Non-destructive importer supporting `.vector-snapshot.json`, `.xvp` (safe `DtdProcessing.Prohibit` XML parsing extracting symbol bindings), `.vsysvar`, and `.cfg` + `.cfg.ini` + co-located folder discovery, plus optional late-bound read-only COM metadata reader (refuses when `CANw64.exe` is running, never calls `Save()` or `Measurement.Start()`). Classifies every item as `Imported`, `Partial`, `Unsupported` (explicitly listing binary `.cfg` Graphics curves/colors/Y-axes, Trace/Desktop layout, and CAPL derived formulas), or `Missing`. Added GUI dialog (`VectorImportSummaryDialog`) with Load into workspace / Save `.rbgproj` / optional COM read, and CLI `import-vector`.

### Automated tests, GUI, and benchmarks
- `dotnet build RbgCanInsight.sln -c Release --no-restore`: **0 errors**.
- `dotnet test tests/RbgCanInsight.Tests/RbgCanInsight.Tests.csproj -c Release --no-build`: **2,018 passed, 0 failed, 0 skipped** (includes `VectorConfigurationImportTests`, updated `TraceImportTests`, `CliCommandsTests`, and `CanFdEsiTests`).
- Targeted FlaUI GUI (`tests/RbgCanInsight.GuiTests`, filter `GuiVectorImportTests|GuiNativeAnalysisConfigurationTests|GuiCanFdEsiExportWorkflowTests`): **6 passed, 0 failed, 0 skipped** (verifies snapshot import, non-destructive `.cfg` folder import, untouched `.cfg` bytes, and existing native `.rbgconfig` / unsupported `.cfg` probe workflows).
- Local isolated Vector `.cfg` check (outside public repo): `rbgcan import-vector` on `RBG_ECU_Compile_Verified.cfg` reported `Imported=10, Partial=1, Unsupported=3, Missing=0`.
- `PerfBench` 100k-frame synthetic benchmark (3 reps, `-SkipCli`, `artifacts/perfbench-post`):
  - ASC (6,275,869 bytes): import median **345.6 ms** (289,326 frames/s), peak working set **121 MB**, verify 62.3 ms, stats 63.5 ms, DBC 198.6 ms, UDS 78.0 ms, seek 163.3 ms, timeline 431.1 ms.
  - BLF (2,450,912 bytes): import median **191.1 ms** (523,395 frames/s), peak working set **114 MB**, verify 74.4 ms, stats 64.7 ms, DBC 191.5 ms, UDS 76.4 ms, seek 149.3 ms, timeline 338.1 ms.
  - Matching canonical SHA-256 across both formats: `D75A16F0332A1B96FF20AD6D5C6B2C2D1531B6D8BE351CF16D6E340561C3D2A7`.
- `RbgCanInsight.App.exe` (Release) startup to `MainWindowHandle`: **1,350 ms** (run 1), **1,184 ms** (run 2), **1,194 ms** (run 3) — above the 700 ms aspirational target.

## Startup optimization, .vsysvar ValueTables, and additional FlaUI GUI verification (2026-11-28)

- **Startup optimization**: Added `(SettingsPath, LastWriteTimeUtcTicks)` caching in `AppSettingsStore.cs` and deferred `EnsureHeadersFit`, `LoadGridLayouts`, and `LogStartupDiagnostics` to `DispatcherPriority.Background` in `MainWindow.xaml.cs`. Measured startup to `MainWindowHandle`:
  - Non-R2R Release: `3,141 ms` (first cold JIT), `1,050 ms`, `1,399 ms`.
  - ReadyToRun local publish (`artifacts/publish-r2r/`): `1,439 ms`, `1,090 ms`, `1,126 ms` (still above 700 ms target on this machine).
- **ExportVisibleAsync fix (`src/RbgCanInsight.App/ViewModels/TraceViewModel.cs`)**: Wired `TraceExporter.DescribeExportWarnings` for `.trc`, `.asc`, and `.csv` visible exports so omitted TRC error frames and unrepresented flags are reported consistently everywhere.
- **ValueTable parsing (`VectorConfigurationImport.cs`)**: `ParseSysVar` now extracts Vector v4 `<valuetable><valuetableentry ... /></valuetable>` dictionaries into `VectorSystemVariableInfo.ValueTable`.
- **Verification**:
  - `RbgCanInsight.Tests`: **2,018/2,018 passed** (0 failed, 0 skipped).
  - `RbgCanInsight.GuiTests`:
    - `GuiErrorFrameExportWorkflowTests.TrcAndAscVisibleExportReportOmittedErrorsAndUnrepresentedMetadata` — **PASSED** (verifies `"1 error frame(s) were omitted"` and `"exported with unrepresented flags or metadata"` dialogs + output files).
    - `GuiAnalysisToolsContentTests.J1939MultiLoggerReportShowsSeparateLoggerColumnInRealGui` — **PASSED** (verifies `Logger 1` and `Logger 2` rows and separated `SPN 100 FMI 3` / `SPN 110 FMI 5` in real GUI + exported CSV).
    - `GuiVectorImportTests`: `VectorConfigurationImportDialogInspectsSyntheticCfgNonDestructively` passed in the 4-test batch (3/4 passed; `VectorConfigurationImportDialogLoadsSyntheticSnapshotIntoWorkspace` hit a 26 s UIA startup timeout in batch and **PASSED 1/1** in isolated re-run).
  - Local Vector `.cfg` folder checks (outside public repo): `PanelTest.cfg` (`Imported=3, Partial=0, Unsupported=3, Missing=0`), `Empty.cfg` (`Imported=1, Partial=0, Unsupported=3, Missing=0`), `RBG_ECU_Compile_Verified.cfg` (`Imported=10, Partial=1, Unsupported=3, Missing=0`).
