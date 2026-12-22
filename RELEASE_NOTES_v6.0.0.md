# RBG CAN Insight 6.0.0

Major release delivering a complete offline CAN/UDS/J1939/OBD-II/DoIP diagnostic & signal analysis studio, an interactive 12-chapter guided onboarding with integrated demo files, smooth signal-detail scrolling, and full protocol & performance hardening.

## Getting started

- **Interactive 12-chapter Guided Onboarding (`F1` / Interactive guide)**: comprehensive interactive walkthrough with bundled synthetic demo files (`demo.asc`, `demo.dbc`, `demo.cdd`) — one-click demo loading without closing the guide, live chapter actions that drive the real workspace behind the guide, progress tracking, plus **Open demo**, **Open my file…**, and **Skip**.
- **Demo capture**: a small synthetic recording and DBC ship with the app (periodic signals with units and enums, gear changes, diagnostic conversations including negative and multi-frame responses, fault codes, error frames and a traffic gap). Also available from the Dashboard.
- **Next steps panel** after a file is opened: suggestions based on its content (load a DBC, plot a signal, review diagnostic conversations, check error frames, Export for AI). It is an overlay, can be hidden or turned off for good, and is brought back with Show next steps.
- **Essential view profile**: the navigation shows the essential views by default; "Show advanced views" reveals the rest. Non-blocking notices replace most modal messages.
- **Export for AI**: writes a Markdown document that describes the loaded trace, already interpreted with the loaded DBC files, for asking an AI assistant questions about the recording. The app stays offline.

## Diagnostics

- **Conversations** is the new default UDS view: one plain-language row per request and answer across UDS, OBD-II and J1939 DM1/DM2, with filters (All, Problems, DTC, DID reads, protocol, certainty), search, sorting and "Open raw frames". The previous analysis views are under Advanced views.
- **Certainty badges** in the Trace UDS column (Confirmed, Probable, Hypothetical) with the reason in the tooltip.
- Recognition of 29-bit diagnostic identifiers of any priority, and detection of extended and mixed ISO-TP addressing per identifier.

- **Events & Diagnostics** workspace (advanced views): vehicle events timeline with filters and jump-to-frame (also reachable from the plot event strip), DTC stories, ECU identity cards, flash transfers, SecurityAccess timeline (never shows seeds or keys) and ECU state lanes, and a conformance report (UDS, ISO-TP, declared-versus-observed) with grouping, filters, catalog selector and CSV export.
- **Event settings** dialog for bus-error, network management, power-state and signal level rules; applying re-runs the event detection and marks the project as changed.
- **Compare traces** now also reports diagnostic differences (conversations, DTCs, negative responses) in the Regression tab.
- **Next steps** suggests the conformance report, DTC stories and the events timeline when the trace has something to show.
- **Export for AI**: masked VINs use a bullet character, so the Markdown table no longer shows escaped asterisks.

## Catalog-driven UDS interpretation

- A loaded **CDD, ODX/PDX or DTC table** now drives the reading of UDS everywhere, with a source tag on every item (`CDD`, `ODX`, `DTC table`, `ISO`): the Conversations detail, the Trace UDS column, event and conformance details, DTC stories, ECU identity, security and state lanes, **Export for AI**, the **HTML/PDF report** and the CLI tables. It shows service, DID and routine names, scaled values with units, DTC texts, the per-service negative-response meaning, session and security-level names and possible ECU jobs. Redaction also hides decoded identification values.
- **Open demo** now also loads a synthetic `demo.cdd` that matches the demo capture's diagnostic traffic.
- DTC snapshot and extended-data records are decoded with the layout declared for their record number.

## Plot and trace

- **Event strip** above the signals plot: diagnostic requests and responses, negative responses, DTCs, bus error frames, traffic gaps and bookmarks, grouped when close together, with type filters and click-to-navigate.
- **Symbol legend** popup, structured **hover tooltip** (signal, value, time, frame, source, raw/DBC), and **adaptive point density** so zoomed-out plots stay readable.
- Plot opens fit-to-all, a **Fit** button and double-click fit, and adding signals no longer resets the zoom.
- Trace opens in "Latest per ID" by default; **ghost rows** show the value that was just replaced, fading below its row.
- Reorderable and resizable panels in Trace, Signals and DBC Manager, with Reset layout.

## Files and sessions

- **Log sessions** from loggers that split recordings into many files (CANedge-style folder layout, plus generic grouping): open a session folder, pick sessions by name, merge the splits on a common clock. Sessions can be referenced from projects and saved configurations.
- **Dashboard file list** with Remove and Remove all, right-click "Remove this file" / "Show only this file" on source names, and Undo after removal.
- DBC files are remembered per trace folder and restored when the folder is opened again.

## Quality

- Unit tests (`RbgCanInsight.Tests`): **5,362 passed, 0 failed, 0 skipped**.
- Windows FlaUI GUI tests (`Category=WindowsFlaUI`): **336/336 verified** on Windows 11 (334 passed in full batch + `TraceOverviewSplitterResizesTheStripAndTheFrameTable` passed 1/1 isolated + `TimeWindowLoadShowsThePartialBanner` invariant-culture fix).
- CLI `rbgcan 6.0.0` smoke suite (`info`, `conversations`, `check-dbc`, `diag-check`) and Python `tools/offline_parity` (**45/45 passed**).
- A GitHub Actions workflow builds the solution and runs unit, GUI, CLI smoke, and Python parity tests.
- All fixtures, including the demo files, are synthetic.

## Smooth scrolling & post-audit hardening

- **Smooth signal-detail scrolling**: pixel-level virtualization (`ScrollUnit="Pixel"`, `CacheLength="1,1"`) on `TraceGrid`, `SignalsGrid`, and `DecodedSignalGrid`, `Ctrl+wheel` guard on inline `SignalsGrid` mini-plots, lazy cached `TraceRowViewModel.DetailedSignals`, coalesced `PlotSyncBroker` updates, and 30 FPS `SignalDetailWindow` playback.
- **Plot & UX polish**: moving playhead line in fit-all mode (`PlotTimeWindowSeconds == 0`), theme-aware `SignalPlotControl` canvas across Light/Dark/High Contrast, multi-file & drag-and-drop remembered per-folder DBCs (single-pass rebuild), async/cancellable **Export for AI** with progress and E2E summary, atomic `AppSettingsStore`, non-destructive `UnreadableFile` backups, `PanelLayout` 20 px normalization and `Alt+Up/Down` keyboard reordering, O(1) ghost-row lookup, and `Ctrl+F` support in Events & Diagnostics.
- **Protocol & TraceIO hardening**: J1939 `FmiNames` 22–30 fix, signed `0x19 0x14` Fault Detection Counter (`sbyte`), `0x86` ROE `storeEvent` (`& 0x3F`) & `Stopped` restart, ISO-TP `N_TA`/`N_AE` isolation & CAN FD escape FF detection, overflow-safe timestamp math, O(N) `J1939DmLifecycle` with source isolation, DoIP `UInt128` pcapng timestamps & multi-segment start-time preservation, `UdsConformanceChecker` per-channel `CNF-008` isolation, ODX strict UTF-8 + endianness, single-pass multi-logger `DiagnosticPrescan`, `TrcImporter` FD `L`/`l` + zero-alloc tokenization, `BlfImporter` bitmask + pooled buffers, `Mdf4Importer` zero-double-copy, and CLI `diag-check` J1939-UDS parity.

Retain the licensing terms of the previous releases: the GitHub build is free for personal, non-commercial use; business and professional use requires a separate commercial license.

## Diagnostics accuracy fixes

- Dynamic DID tracking pairs requests and responses per ECU address pair, so concurrent requests to different ECUs on the same channel are no longer mixed up.
- NRC 0x26 (failurePreventsExecutionOfRequestedAction) is accepted for every service, which removes false conformance findings.
- ClearDiagnosticInformation (0x14) understands functional and high-byte DTC groups. Where group membership cannot be proven from a trace, the DTC story says the clear "possibly" covers it instead of counting a confirmed clear.

## Flash / Security / State: file transfers, Authentication and ResponseOnEvent

- The flash session grid has a "File (0x38)" column (mode, path shown as `[path]/name`, declared size, resume position); refused or accepted DeleteFile operations are listed in the summary line.
- New sub-view "Authentication / ROE": 0x29 exchanges with the state the ECU reported, rules AUTH-001..005, and ResponseOnEvent (0x86) setups with the number of linked event-triggered responses. Certificates and proofs are counted, never judged.
- ECU state lanes now label the Authentication and ResponseOnEvent lanes correctly.

## WWH-OBD, OBD, J1939 and DoIP in the diagnostic views (A2 wiring)

- UDS DIDs 0xF4xx (OBD PID), 0xF5xx-0xF7xx (on-board test results) and 0xF8xx (OBD info type) are decoded with the J1979 tables when no catalog defines them; multi-DID 0xF4xx responses are segmented by the PID length. WWH-OBD DTC reports (0x42 / 0x55 / 0x56) show DTC format, severity, class and status per row.
- OBD protocol table: the mode column carries the mode name, readiness-monitor values show supported / not-complete monitors, and mode 05 / 06 / WWH test records show their computed pass / fail verdict.
- J1939 transport view: kind column names BAM, RTS/CTS and ETP; PGN column adds the DM label or catalog acronym (for example `0x0FECA · DM1`); DM1/DM2 delivered by ETP are listed as "ETP multi-packet".
- A .pcap / .pcapng that carries DoIP (ISO 13400) opens like any trace: the UDS messages are paired into diagnostic conversations whose ECU column ends with "Ethernet / DoIP". A capture with only DoIP and no CAN frames is accepted.

## Event settings, drive cycles and E2E profiles (C1 wiring)

- The "Vehicle event settings" window now edits cycle timing (tolerance, timeout factor, early bursts, learned periods), E2E streams (profiles 1, 2, 4, 5, 6, 7 and 11 with their data ID and layout), gateway routes (with "Suggest routes from the trace", always marked inferred), the drive-cycle signals and thresholds, and the plausibility checks. Every value is validated live and stored in the project; older projects keep their values and get the defaults for the new groups.
- DTC stories have a "Cycle" column (the drive cycle of the first report, with "(inferred)" when cycles come from bus silence) and a tooltip with the cycles observed afterwards.
- E2E check window: profiles 4, 6, 7 and 11 are selectable; for the fixed-header profiles 4, 6 and 7 the layout field is the header start byte and the data ID may have 8 hex digits (profiles 4 and 7).
- CLI: `report e2e` accepts `--profile p1|p2|p4|p5|p6|p7|p11` and `--header-byte <n>` (header start byte for p4/p6/p7, CRC byte otherwise).
- The OBD decoding and the ECU identities of one analysis run are computed once (shared diagnostic prescan) and reused by the conversations and the insight report.

## Reports, partial loads, queries and alignment (C2 wiring)

- The analysis export zip now contains `diagnostic-report.pdf` and `diagnostic-report.html`, written by the shared diagnostic report writers from the same model; the existing summary report and the other files are unchanged.
- "Open time window..." next to "Open" loads only a time range of a large trace. A banner on the trace view and the Import health list say how many frames were loaded and how many fell outside the window, so a shortened trace is never mistaken for a complete one.
- The diagnostic conversations view has a query box (for example `svc=22 nrc=31`). It combines with the filter controls, explains syntax errors in place and can save queries in the project ("Save query", saved-query list, "Remove"). Frame filters are not touched.
- Trace comparison aligns the clocks of the two traces before diagnostic timing is compared: a clock offset in milliseconds can be typed in, otherwise the offset remembered on the project's trace reference is used, otherwise it is estimated from requests present in both traces. The offset is stored in the project.
- The AI export masks identifiers through the shared redactor when identifier redaction is on.
- The Authentication / ROE sub-view lists each ResponseOnEvent response individually (time, ECU, service, setup, link status), not only the count per setup.

## Roadmap 3 additions

- **Title bar**: an asterisk after the title marks unsaved project changes.
- **J1939**: DM12 and DM4 freeze-frame lifecycle events, DM14-DM16 and DM24-DM26 decoding (layouts marked unverified), recognition of UDS carried on J1939 transport sessions, a "J1939 UDS PGNs" list with detection and confirmation in the event settings, and conversations labelled "J1939 / UDS".
- **DTC**: J1939 format (0x02) DTCs in ReadDTCInformation are three bytes, shown as SPN / FMI (a response that fits only a four-byte layout is kept raw and flagged; not verified against the standard); WWH-OBD reports and later lists use the format learned per ECU; several undeclared-number record layouts are no longer guessed.
- **ResponseOnEvent**: windows are judged against observed cycle boundaries (drive cycles, ECUReset) for the known eventWindowTime values; the setup list shows the note and late responses are labelled.
- **Catalogs**: 0x2F IO control decoding from CDD/ODX, declared negative responses from CDD, packed BCD, a closed list of piecewise/interpolation dialects, IO Controls and DTC Record Layouts sheets in the definition export.
- **Conformance**: XLSX workbook (Export XLSX... button, `rbgcan report conformance --xlsx`).
- **Import**: PCAN TRC error and controller-counter rows, skipped status rows counted in the Import health, sidecar index with byte offsets for BLF and MF4 windowed loads, DoIP TCP reordering.
- **Plot strip**: own marker kinds for timing, gateway, E2E and plausibility findings.
- **Analysis plumbing**: one shared diagnostic prescan for the event services and the AI export; a central map of which analyses re-run when a settings section changes.
- **Documentation**: the User Guide statement about DTC snapshot and extended layouts was corrected, and a "Limitations that stay open" list was added.

