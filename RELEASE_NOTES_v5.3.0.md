# RBG CAN Insight 5.3.0

- **Vector configuration & panel import (`VectorConfigurationImportManager`)**:
  - Non-destructive import of `.vector-snapshot.json`, `.xvp` (Vector Panel Designer XML), and `.vsysvar` (system variables including `<valuetable>` entries), with explicit partial/unsupported reporting for proprietary `.cfg` binaries and live COM-less environments.
  - Selective item import (`Use` checkboxes), status filtering (`All`, `Ready`, `Partial`, `Unsupported`), live text search, DBC signal cross-matching counts in XVP panel details, and XVP alarm min/max axis bounds (`AlarmGeneralSettings`) mapped into `NativeAxisSetting`.
  - Direct `.rbgconfig` shared visualization export (`Save visualization (.rbgconfig)…`), Dashboard `"Import Vector…"` entry point, drag-and-drop support for `.cfg`/`.xvp`/`.vsysvar`/`.vector-snapshot.json`, and automatic signal plotting/watch/navigation on apply.
- **Offline protocol, export & analysis accuracy**:
  - TRC error-frame omission reporting and `ErrorFrame` preservation in ASC export.
  - Source-scoped J1939 per-logger session isolation and `Logger` column in the J1939 GUI report.
  - Cross-recording signal matching fix in `TraceRegressionAnalyzer.CompareSignals` using `CrossRecordingKey` with multi-logger ambiguity guarding.
  - Startup layout/diagnostics deferral and `.vsysvar` valuetable parsing.
- **Verification**:
  - `RbgCanInsight.Tests`: 2,020/2,020 passed (0 failed, 0 skipped).
  - `RbgCanInsight.GuiVerify` (`tools/verify-engineering.ps1 -SkipRestore`): all required engineering & UI checks passed.
  - Targeted FlaUI GUI tests: 10/10 passed (`GuiVectorImportTests`, `GuiNativeAnalysisConfigurationTests`, `GuiCanFdEsiExportWorkflowTests`, `GuiErrorFrameExportWorkflowTests`, `J1939MultiLoggerReportShowsSeparateLoggerColumnInRealGui`).
- Retain the 5.2.0 functionality and application licensing terms. The GitHub build is free for personal, non-commercial use; business and professional use requires a separate commercial license. The paid Microsoft Store purchase covers personal, non-commercial use and does not include commercial rights. Earlier releases retain their applicable terms.
