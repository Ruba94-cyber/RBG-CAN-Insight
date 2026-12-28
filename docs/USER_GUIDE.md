# User Guide

RBG CAN Insight is designed around a simple offline workflow: load a trace, load one or more DBC files, inspect decoded signals, analyze changes, then optionally correlate diagnostic DIDs to CAN signals.

## Contents

- [License and commercial use](#license-and-commercial-use)
- [0. First Launch: Welcome, Demo and Next Steps](#0-first-launch-welcome-demo-and-next-steps)
- [1. Load a Trace](#1-load-a-trace)
- [2. Load DBC Files](#2-load-dbc-files)
- [3. Search and Filter](#3-search-and-filter)
- [3b. DBC Manager](#3b-dbc-manager)
- [3c. Pop-out windows](#3c-pop-out-windows)
- [4. Find and plot recorded signals](#4-find-and-plot-recorded-signals)
- [5. Analyze the Change Matrix](#5-analyze-the-change-matrix)
- [5b. Byte Matrix (temporal)](#5b-byte-matrix-temporal)
- [5c. Statistics](#5c-statistics)
- [6. Correlate DID to CAN Signals](#6-correlate-did-to-can-signals)
- [7. Presets and Reports](#7-presets-and-reports)
- [8. Command line (`rbgcan`)](#8-command-line-rbgcan)
- [9. Troubleshooting](#9-troubleshooting)
- [Data Safety](#data-safety)
- [Portable Use](#portable-use)

## License and commercial use

For a future release that expressly adopts the accompanying application terms,
personal study, learning, hobby activities and non-commercial personal projects
are free. Work or business use—including internal company use, employees' work,
consulting, professional laboratories and paid services—requires a separate
paid commercial license. Contact **paolo.ruba.1913@gmail.com** for an agreement;
donations are optional and do not grant commercial rights. Source-code reuse
requires separate authorization.

In a release containing this feature, expand **Session & tools** and select
**License and commercial use** to read the terms included with that version and
find the commercial contact. The terms are available offline; the contact link
opens the device's configured email application.

These conditions do not retroactively alter rights granted for earlier releases.
GitHub release **v5.1.0** expressly allowed free business use and retains its
own terms. Previously acquired Microsoft Store versions remain subject to their
applicable Store and developer terms; consult the terms of the version used.

## 0. First Launch: Welcome, Demo and Next Steps

The first time the app starts it shows a short **Welcome** window with three choices:

- **Open demo** loads a small synthetic recording (`demo.asc`), its DBC (`demo.dbc`) and a matching diagnostic description (`demo.cdd`) that ship with the app. The CDD names the DIDs, the routine, the DTC and the sessions the demo's diagnostic conversations use, so the diagnostic views show catalog names right away. Everything in them is invented. The demo contains several periodic messages with units and value tables (engine, vehicle and body signals), gear changes you can follow in the Trace "Latest per ID" ghost rows, a diagnostic session with a positive answer, a multi-frame VIN read, a stored fault code, two negative responses and a 29-bit addressed request, a J1939 DM1 fault message, a few bus error frames and a bus silence of about one and a half seconds.
- **Open my file...** opens the normal file dialog.
- **Skip** closes the window.

The Welcome never reappears on its own. Reopen it with **Welcome & help** in the navigation rail (or the **Welcome** button in the utilities panel), or press **F1**. The Dashboard also has an **Open demo** button on the trace card, at any time. If the demo files are missing from an installation, the app says so instead of failing silently.

### Language

**Language**, below **Theme** at the upper left, switches the interface between English and Italian. The change takes effect at the
next start. The exported reports (except the DTC report, which follows the interface language) and some rare detailed messages stay in English; names that come from your files are never changed.

### Next steps panel

After a trace has been opened, a small **Next steps** card opens at the lower right of the window (when you change page it folds to its title on the status bar, so it covers nothing) and suggests what to do with *this* file:

- **Load a DBC to decode signals** when no DBC is loaded.
- **Plot a signal** when decoded signals exist but nothing is plotted yet.
- **Review N diagnostic conversations** when diagnostic traffic was found (opens UDS Analysis on Conversations).
- **Check N bus error frames** when the recording contains error frames (opens the Trace filtered to error frames).
- **Explore the Trace view** as a fallback, and **Export for AI** to create a document you can ask an AI assistant about.

The card is an overlay: showing or hiding it never moves what is underneath. It folds to its title when you open another page, or click, scroll or type elsewhere; click the title to unfold it. **Hide** removes it until you open another file; **Don't show again** turns it off for good (the choice is stored in the app settings). **Show next steps** in the utilities panel brings it back at any time.

## 1. Load a Trace

Use **Open trace...** or drag a supported trace file into the window.

Supported trace inputs include ASC, BLF, TRC, CSV, LOG/TXT, MDF4/MF4 and SocketCAN
captures in PCAP and PCAPNG format (imported from 4.2.0). ASC files may use hexadecimal or decimal
numbers and absolute or relative timestamps, as stated in their header (from 6.2.0). A PCAN-View TRC 2.x file with a
`;$COLUMNS=` header is read by column (fixed in 4.1.0).

MF4 files are read as a stream (DT, DL, HL and zlib DZ blocks), so there is no file-size limit any more;
only single blocks are held in memory. The decoded frames themselves are still loaded like any other
trace. Verified on ten third-party logger MF4 files and on synthetic multi-block, compressed and
transposed-compressed files, not on files above 256 MB (that size is covered by a small-budget
equivalent test). Signal-only MF4 files (no raw CAN) are still rejected.

**Several logs at once:** select more than one file in **Open trace...** and choose a merge mode:
*By time* (interleave, channels kept), *Sequential* (append; a file that starts before the previous one
ended is shifted to start where it ended) or *Separate channels* (interleave, each file gets its own
channel range). The session is held fully in memory, has no single-file fingerprint, is not added to
the recent list, and a saved project records only its first file.

After import, the Trace workspace shows frame count, timestamp, channel, CAN ID, payload, message name and decoded signal summary.

### Log session folders (CANedge and other loggers)

Data loggers write one recording as many short **split files**. **Open session folder...** (Dashboard, Trace page, or
`Ctrl+Alt+O`) reads such a folder and opens a whole recording as one source instead of one file at a time.

1. Choose the folder: the logger's SD card, a device folder, a single session folder or any folder of exported logs.
   Sub-folders are searched (up to eight levels). Nothing is copied, changed or sent anywhere; files are read from the local disk.
2. The **session picker** lists every session found: device, start, end, duration, number of files, total size and warnings.
   Click a column header to sort. Select one or more sessions (`Ctrl` or `Shift`) and press **Open**.
3. Each session becomes **one source**. It is one row in the Dashboard list **Loaded files**, with its device and session name; the
   split files are merged in time order while they are read, so only one split is open at a time. Choosing several sessions
   opens the same merge-mode dialog as several files (*By time*, *Sequential*, *Separate channels*).

**How files are grouped.** The CANedge layout `<device>/<session>/<split>.MF4` is recognised first. Any other folder is grouped
by rules that need no logger-specific knowledge: files of the same format in the same folder belong together when their recorded start
times are close (at most two hours between the starts of consecutive files) or overlap, and files without a recorded time are
grouped by a shared name stem and ordered by their number (`run_2` before `run_10`). Supported formats are MF4/MDF, BLF,
ASC, TRC, PCAP/PCAPNG and LOG. Compressed or encrypted logger files (`.MFC`, `.MFE`, `.MFM`) are not read; convert them to MF4 first.
Files that are left out are listed with the reason, never silently ignored.

**Time.** When every split records an absolute start time, the splits are placed on that clock, so a pause between two splits
appears as a gap. MF4 files do not record an end time, so the end of a session is shown with `>=`. Several sessions are aligned
on their recorded clocks only when all of them have an absolute start; otherwise the timelines are not aligned and the Dashboard says so.

**Warnings.** A banner on the Dashboard appears when
- the files carry no absolute time: they are then chained one after another in file order, and gaps between recordings are not represented;
- a split file could not be read: it is skipped and the other splits are still imported (if every split fails, the import fails);
- several sessions were opened together but could not be aligned on their recorded clocks (the details are in the import health of the Dashboard).

**Working with a session.** Remove, *Remove all*, Undo and *Show only this file* act on the whole session. The DBC files you assign are
remembered for the folder you opened and offered the next time you open a session from it.

**Saving.** An analysis project (`.rbgproj`) and an analysis configuration record the session folder, the session id and the list of
split files with their sizes (the folder is stored relative to the project when it lies inside the project folder). A project whose session folder is outside the project
folder is not opened automatically; a notice says so and you can open the folder yourself. A session whose files have changed or
are missing is reported before anything is loaded. Saved sessions (`.rbgsession`) and saved Data Studio analyses do not store log
sessions yet: the application says so and nothing is written. Save an analysis project instead.

### Trace import

- PCAN-View TRC error rows (ER / EC) are read as error frames and controller counters; status rows that are not frames are counted in the Import health summary ("skipped N status row(s)").
- Opening a time window of a BLF or MF4 file uses a byte-offset index stored next to the file (a sidecar index) to seek instead of scanning from the start; the result is identical to a full scan.
- DoIP TCP streams are reordered before the UDS messages are paired.

## 2. Load DBC Files

Use **Load DBC...** to add one or more CAN databases. DBC and AUTOSAR ARXML files are
accepted; ARXML import brings in CAN frames, signal mappings, comments, signal groups,
units and common linear scaling metadata when available.

When a DBC is loaded, RBG CAN Insight decodes matching frames and rebuilds:

- decoded trace rows
- signal timelines
- plot series
- Change Matrix rows
- DID-CAN candidate context

## 3. Search and Filter

The Trace workspace has a single search box with two explicit behaviours:

- **Enter** applies the text as a row filter (hides non-matching rows)
- **F3 / Shift+F3** (or the ▲▼ buttons) jump between matching rows without hiding anything
- **Esc** (or ✕) clears both

Search terms: CAN ID (`100`, `18FEF100`), channel (`ch1`), message name, `payload:AABB`.
Space-separated terms are combined with AND.

Richer terms (offline equivalents of Vector's search/trigger conditions; all hex unless noted):

| Term | Meaning |
| --- | --- |
| `A OR B`, `A B OR C` | `OR` (or `|`) starts an alternative: `A B OR C` means (A and B) or C |
| `100\|200` | alternatives inside one term; `-100\|200` excludes both |
| `id:100..1FF`, `id>=100`, `id<7FF`, `id!=100` | CAN ID range / relation |
| `d0=5A`, `d1>=10`, `d2!=FF` | data byte relation (`d<index><op><hex byte>`; ops `= == != < <= > >=`) |
| `d0&0F=05` | masked byte: `(byte & mask) == value` |
| `d0=b1xxxxxx0` | bit pattern, `x` = don't care (`=` and `!=` only) |
| `dlc=8`, `dlc>=4` | payload length in bytes (decimal) |
| `t:1.5..3`, `t>=2`, `t:..5` | time window in seconds from the first frame |
| `dir:tx`, `dir:rx` | logged as transmitted / not logged as transmitted (see below) |

A byte relation never matches a frame that is too short to contain that byte. A malformed
advanced term (for example `d0=ZZ`) matches nothing instead of silently meaning something else.
The **Query builder** offers the same fields, an **OR** tick per condition, and validates values.

### Run to match (break conditions) and replay keys

The Trace **Replay** bar and these keys (Trace workspace) follow Vector's offline mode:

- **F7** step one frame forward (**Shift+F7** back), **F8** animate (about 3 frames per second),
  **F9** run, **Esc** break (pauses replay or stops a running search; otherwise Esc still clears the search box).
- **Run to match** button / **Ctrl+F9** (**Ctrl+Shift+F9** backwards): replays from the current position and stops
  on the first frame that matches the condition typed in the search box (any term above, including `OR`, byte
  masks and time windows). If the box is empty, the last applied filter is used. The search runs in the background
  and Esc stops it.

Limit: the break condition is a frame condition. Signal-value triggers (crossing a threshold, sequences) remain in
the Signals/Trigger tools and are not yet usable as a replay break condition.

### Row colours from saved queries

In the Query builder, pick **Row colour in Trace** before **Save current query**. Trace rows matching a saved query
that has a colour are tinted; when several match, the first in the (alphabetical) saved list wins. The colour is
evaluated only for rows that are actually shown, so it does not slow down loading or filtering. A colour tint replaces the
changed-payload row highlight on matching rows; marker underlines still show.

### Tx / Rx direction

Frames logged as transmitted (ASC `Tx`, BLF direction flag, TRC `Tx`) show **Tx** in the **Dir** column and match
`dir:tx`. A blank means received **or direction not recorded** (CSV, candump, MF4, pcap and many logs carry no
direction), so `dir:rx` means "not logged as Tx", not "proven Rx". ASC, TRC and BLF export keep the Tx flag.

### Compare marked frames (Difference view)

Press **M** on two or more Trace rows (or mark one and select another), then right-click and choose
**Compare marked frames (difference)**. The window lists, for up to 12 frames in trace order, the frame properties,
every payload byte (differing bytes are highlighted with the differing bit numbers) and every decoded signal with
min / max / mean over exactly those frames. It is a read-only snapshot of those frames.

The **View** selector controls how rows are listed: *All frames*, *Latest per ID*
(one row per bus/ID, oscilloscope-style) or *Changes only* (rows whose payload differs
from the previous same-ID frame).

Right-click a row for quick actions: filter by its ID, plot all signals of its message,
toggle a marker.

### Trace row buttons

Each decoded row has two buttons in its **Plot** column:

- **↗** (*Quick plot decoded signal of this message*) opens a separate graph window for the
  message's decoded signal. If the frame decodes to several signals you are asked to pick one.
  The main chart is not changed.
- **＋** (*Add decoded signals of this message to the chart*) adds every decoded signal of that
  message to the main Signals & Plot chart and keeps you on the Trace page.

### Diagnostic (UDS) column

Frames that carry diagnostic traffic are interpreted automatically in the **UDS** column:
ISO-TP framing (single/first/consecutive/flow-control) plus the UDS service inside —
session control, ECU reset, security access, routine control, tester present, and
Read/WriteDataByIdentifier with the DID spelled out, e.g.
`UDS Req ReadDataByIdentifier — DID 0xF190 (VIN)` or
`UDS Neg ✗ ReadDataByIdentifier → requestOutOfRange`. When a CDD/ODX file is loaded in the
Mapping workspace, DID numbers are resolved to their catalog parameter names, so you can
see exactly which diagnostic value the tester was reading. Frames on non-diagnostic IDs
are only labelled when they are unambiguously well-formed UDS, so normal signal traffic is
never mislabelled.

#### Certainty badges

Each diagnostic frame in the **UDS** column carries a small badge that says how sure the app is that it really is diagnostic traffic. Hover the cell for the full explanation of why.

| Badge | Meaning |
| --- | --- |
| Confirmed | A standard diagnostic identifier (for example 0x7E0/0x7E8, 0x7DF, 29-bit `0x18DAxxyy`), a catalog hit, or a matched request/response pair. |
| Probable | A well-formed message with a known service on an identifier that was learned from other diagnostic traffic in the same recording. |
| Hypothetical | Only the payload shape resembles a diagnostic message; the identifier is not a diagnostic one. Treat it as a lead, not a fact. |

Extended and mixed ISO-TP addressing are detected per identifier, so these frames are recognised as well.

### UDS Analysis workspace

Open **UDS Analysis** to work with complete recorded diagnostic evidence instead of individual
CAN frames. This workspace is strictly offline and read-only: it cannot send a request, clear
a DTC, start/stop a routine, change session, provide a security key or transmit any CAN frame.
Words such as *Start*, *Stop* and *Clear* describe operations found in the recording.

The selector at the top switches between the analysis views. **Conversations** is the default view; the other views (Overview, Transactions, DID samples, Fault memory, Routines, UDS-CAN, Transport and more) are grouped under **Advanced views**.

#### Conversations

Conversations lists every diagnostic exchange in plain language, one row per request and its answer: time, protocol (UDS, OBD-II or J1939 DM), ECU, service, subject (for example `DID 0xF190 · VIN` or `reportDTCByStatusMask · 1 DTC(s)`), outcome (OK, Negative with the code name, No response, Malformed) and the certainty badge. J1939 fault messages (DM1/DM2) appear as one conversation each, including "No active DTCs".

- The filter offers **All**, **Problems** (negative, missing or malformed), **DTC** and **DID reads**. Two more drop-downs narrow by protocol and by certainty, the search box matches ECU, service, DID, DTC or outcome, and every column header sorts.
- Hover a row for the reason behind its certainty badge. The detail strip below the list shows the request and response details.
- The detail strip explains a UDS negative response code in plain words and says how many times the ECU asked to wait (response pending, 0x78) and after how long the final answer came. **Signals around** lists the decoded signals that changed within 5 s of the selected conversation.
- **Open raw frames** (or a double-click on the row) jumps to the first raw CAN frame of the selected conversation in the Trace. The event strip above the plot uses the same conversations.

#### Overview

Overview counts requests and positive, negative or missing responses per UDS service. Average
response time is calculated from terminal replies. The summary also reports physical DID
samples, reconstructed DTCs and routines, and strong **unreviewed correlation candidates**
supported by numeric trace evidence. High statistical fit or matching units alone cannot
establish that a CAN signal is the same physical quantity as a recorded DID field.
The table shows a conservative **Association** indicator (at most 50% for automatic
matches); the raw statistical fit score remains available separately in CSV/JSON
reports. `StrongCandidate` means statistical agreement, **not** analyst confirmation.
The separate DID-CAN Mapping workspace provides an explicit manual review decision.

Address quality is always explicit:

- **Confirmed** — request/response IDs came from CDD/ODX connection parameters;
- **Inferred** — standard 11-bit or 29-bit ISO addressing was recognized;
- **Unknown** — service/timing evidence suggests direction, but the endpoint cannot be proven.

#### Transactions

The ISO-TP reassembler supports classical CAN and CAN FD single frames, multi-frame payloads,
extended first-frame lengths, sequence validation and flow-control references. Requests and
responses are paired by channel, endpoint, service and time. `responsePending` (`NRC 0x78`)
replies stay inside the transaction until a terminal reply is found.

Use the filter to isolate problems, DTC operations, routines, negative responses or missing
responses. The lower panel contains complete request/response payloads, decoded CDD/ODX values,
transport quality and every contributing frame number. **Open raw frames** returns to Trace and
selects the first source frame.

Interpret outcomes as follows:

- **Positive** — a terminal positive response was recorded;
- **Negative** — a terminal `0x7F` reply was recorded; the NRC is translated;
- **No response** — no terminal response was found inside the pairing window;
- **Response suppressed** — the request explicitly set suppressPositiveResponse;
- **Malformed** — ISO-TP was incomplete or its sequence was invalid;
- **Orphan response** — a response exists but its request was not present in the trace.

#### DID samples

Positive `ReadDataByIdentifier` responses become timestamped samples. When CDD/ODX metadata is
available, the decoder applies bit offsets, signedness, factor/offset, units and enumerations.
Multi-DID responses and structured records produce one series per decoded field. The table shows
sample count, first/last time and physical range; every sample retains its response frame index.

Text-only values (for example an identification string) remain available for inspection and
reporting but are not sent to the numeric UDS↔CAN correlator.

#### Fault memory

Fault Memory groups all recorded `ReadDTCInformation` observations into one lifecycle per DTC:

- catalog name and description;
- first and last observation;
- status-byte transitions (`testFailed`, `pending`, `confirmed`, etc.);
- snapshot identifiers and recorded snapshot records, decoded with the loaded catalog when it defines the
  DIDs (see "Snapshot and extended-data records" below);
- extended-data records and fault-detection counters;
- occurrence count;
- a later successful `ClearDiagnosticInformation` event, when present.

Select a DTC to inspect its chronological evidence. **Cleared** means a successful clear response
was found after the DTC observation; it does not claim that a later re-read proved the fault absent.
That distinction prevents an offline trace from implying more than it actually contains.

**Snapshot and extended-data records.** `ReadDTCInformation` sub-functions 0x04, 0x05, 0x06 and 0x10 are
decoded record by record. A snapshot record (`record number, identifier count, {DID, data}*`) is split
with the DID widths declared in the loaded CDD/ODX and every DID is decoded like a normal 0x22 value
(name, unit, physical value). Extended-data records have no length field, so they are decoded only
when the request named one record number (or the catalog's DTC definition covers the whole payload);
otherwise the bytes stay raw and the note says that record boundaries are unresolved. A DID without a
declared width, an unknown DID or a conflicting definition also stays raw with a note; nothing is guessed.
DTC-level snapshot/extended field layouts of a catalog are applied to the bytes after the record number:
the CDD and ODX readers fill the layout declared for each record number. A layout whose number is only a
position in the source (not a declared record number) is never matched against a record number seen in a
trace, and when several such layouts exist the bytes stay raw instead of guessing the first one. The decoded text appears in the DTC detail and in the "Active recorded DTC" finding.
`rbgcan report faults` writes the **fault-memory table** (one row per ECU and DTC with the eight
status-bit columns of the latest status, first/last seen, occurrences, cleared flag, latest snapshot and
extended-data text and source frames).

**Timing findings.** The Findings tab also lists named timing rules, each with its source frames
(double-click opens the first frame): `TIM-001` P2 response time, `TIM-002` P2*, `TIM-003`/`TIM-004`
NRC 0x78 chains (long chain, chain without final response), `TIM-005` S3 gap and `TIM-006` interrupted
TesterPresent stream while a non-default session was recorded, `TIM-007` N_Bs, `TIM-008` N_Cr,
`TIM-009` STmin violation and `TIM-010` flow-control overflow. Limits are the ISO defaults (P2 50 ms,
P2* 5000 ms, S3 5000 ms, N_Bs/N_Cr 1000 ms) and are replaced per ECU by the P2/P2* a 0x10 positive
response announces (bytes 2..5). Limits can be changed in `rbgcan report timing`. S3 is only judged
after a non-default session was observed (the state before the first 0x10 response is unknown).
N_As/N_Ar are transmit-confirmation timers inside the node and cannot be seen in a bus log, so they are
not evaluated. A late frame in a log can also be a logger artefact: findings are evidence to check, not proof of an ECU defect.

**Authentication, timing and secured-data services.** UDS 0x29 (Authentication), 0x83
(AccessTimingParameter) and 0x84 (SecuredDataTransmission) are named and their structure decoded
(sub-function, return parameter, P2/P2* records; certificate, challenge and signature payloads are only
counted, never interpreted). The negative-response table covers the complete ISO 14229-1 set, with
labelled ranges for reserved and manufacturer-specific codes.

#### Routines

Routines reconstruct `RoutineControl` operations already present in the trace. Steps are grouped
by ECU and routine identifier:

1. recorded `StartRoutine`, including input bytes;
2. any `responsePending` replies;
3. recorded `StopRoutine` or `RequestRoutineResults`;
4. terminal positive result or negative-response code.

The result shows duration, catalog name, input/result bytes, pending count, state and source frames.
`Incomplete` means the recording ended or the terminal step was missing. There are intentionally
no controls for executing a routine.

#### UDS ↔ CAN correlation

This view validates physical DID samples against decoded DBC signal timelines. Names, comments,
unit, range, scaling and bit length define the candidate shortlist; the verdict is then driven by
recorded values. For every candidate the engine searches timing lag and calculates:

- paired sample count and coverage;
- mean timestamp alignment error;
- Pearson correlation and coefficient of determination (R²);
- fitted scale and offset (`CAN = slope × DID + intercept`);
- mean absolute error (MAE) and root mean square error (RMSE).

The normalized overlay draws UDS and CAN series together. Read verdicts conservatively:

- **Confirmed** — at least five independent DID/CAN source observations, sufficient coverage and strong combined evidence; the minimum cannot be lowered by a saved preset;
- **Candidate** — useful evidence exists but still needs engineering review;
- **Rejected** — aligned values contradict the proposed mapping;
- **InsufficientData** — too few physical samples or no suitable time overlap.

Constant look-alike signals are not considered proof. Periodic waveforms can also
produce several nearly equivalent lag hypotheses: when physically distinct delays fit
almost equally well, the verdict remains **Candidate** rather than claiming a unique
Confirmed delay. The evidence summary displays an explicit **Multiple plausible lags**
warning, separate from the detailed fit explanation. **Different CAN signals that
explain the same observed DID field almost equally well are not independently
Confirmed either:** the summary flags competing signals and the explanation names
the alternative DBC signals for manual identity verification. Duplicate DID readings at one timestamp count as one temporal
observation when they agree, while contradictory readings at that instant are not
fitted. Contradictory simultaneous CAN readings block fallback to a nearby unrelated
value. The explanation states the metrics and all metadata evidence so a result is
auditable rather than an unexplained percentage.

For multi-frame UDS responses, the **source-frame evidence** includes the original
ISO-TP response segment indices in addition to the existing DID and CAN source
indices; request and flow-control frames are not represented as decoded DID data.
The DID reference points to the final physical frame of the completed positive
response (not the last aggregate transaction frame). Incomplete or unattributed
ISO-TP replies are excluded from numeric DID samples. When replaying the
evidence, inspect all response segments rather than treating just the final frame
as a complete diagnostic payload.

**Structured multi-field DIDs:** each decoded field is correlated independently. If the
CDD/ODX declares temperature and pressure under one DID, the shortlist uses each
field's own name, physical unit, range, factor, offset and bit length rather than
the parent DID's generic properties. A field with no unique source definition is
not silently mapped to another field. Physical CAN channel and diagnostic ECU are
also kept distinct; coincidentally matching values from a different ECU, incompatible
units, or unverified wide (over 53-bit) CAN integer timelines cannot confirm a mapping.

**Source timing quality:** imported CAN signal timelines are time-ordered after
decoding while preserving their original Trace frame indices. When multiple CAN
frames at one timestamp disagree, that instant is ambiguous, not proof of any
particular signal value. NaN/infinity and invalid timestamp/lag configurations are
excluded from numeric fits without changing source frames. The lag grid always
evaluates exact **0 ms** and both configured limits, even when the step does
not evenly divide the search range. Values marked as a malformed UDS
transport or an explicitly unknown endpoint cannot establish a mapping. If two different
loaded DBC definitions have the same name and collide on the same CAN
channel/identifier/signal, no numeric timeline is silently merged. Use distinct
DBC names or explicit bus assignments to resolve the conflict.

The **correlation results** table now distinguishes the observed DID field and,
for insufficient evidence, displays the actual rejection reason instead of only
"No paired values". Select a result to inspect the original **zero-based DID
and CAN frame indices** supporting each paired observation; the evidence
panel scrolls on compact displays. Index values refer to imported Trace frames,
not row numbers after sorting or filtering. A repeatedly decoded DID from the
same source frame cannot count as independent diagnostic evidence.

**Timestamp pairing details:** if two equidistant CAN readings disagree, the
engine does not arbitrarily choose either one. Simultaneous contradictory CAN
readings block a nearby unrelated frame from being used as a substitute.
The lag search accepts sub-millisecond steps down to 1 ns while limiting the
number of hypotheses for performance; unreasonable or non-finite lag settings
produce an explicit insufficient-evidence result. These safeguards never
modify the source BLF/ASC trace.

#### Transport

Transport lists incomplete ISO-TP assemblies, invalid sequence numbers and other quality findings.
Use transaction frame references to inspect the raw evidence and distinguish a real ECU behavior
from a truncated recording.

Open the collapsible **Bookmark rules** panel (the ▸/▾ arrow next to its title) to mark
frames automatically. Each rule is its own row: a checkbox to enable or skip it, an editable
text field for the rule itself, and a ✕ button to remove it. Use **+ Add rule** to add another
row. Supported offline rule text includes:

- `id:18FEF100`
- `payload:62F190`
- `VehicleSpeed > 20`
- `Message.Signal <= 10`

Rule matches become normal markers, so the marker previous/next controls navigate them.
Name the current rows, then use **Save** to keep them as a reusable offline rule set; pick
one from **Saved sets** to load it into the rows. If you have unsaved edits and want to
discard them, use the ↺ button next to **Saved sets** to reload the selected set's rules
into the rows. The **All on** and **All off** buttons toggle every row's checkbox at once.

Use **Columns...** from the side rail to show or hide columns in the active table view.
Column visibility, order and width are saved with the local application settings.
Use **Export layout** and **Import** to move theme, active view and table column layouts
between workstations or portable folders.

### Events & Diagnostics workspace

An advanced view (turn on **Show advanced views**) that gathers what the trace and its diagnostic conversations say about the vehicle. A row of tabs switches between five panes; nothing shifts when you change tab.

- **Events**: every vehicle event in one grid (time, category, detector, severity, ECU/source, description) with category and severity filters and a search box. Double-click a row, or press **Open frame**, to jump to its first frame in the Trace. Clicking an event in the plot event strip selects the same event here.
- **DTC stories**: one row per DTC with its occurrences and status transitions, in time order. The detail text lists each transition. UDS, OBD-II and J1939 (DM1, DM2, DM4, DM12, DM23 and the DM3 / DM11 clears) are listed together; a J1939 code shows the failure mode that SAE J1939-73 gives for its FMI. When J1939 messages were recorded with more than one logger or CAN channel, the ECU name carries them. DM3 clears only previously active codes; a code that DM1 still lists after DM11 is shown as back. KWP2000 codes (0x18, 0x13, 0x17, clear 0x14) are listed too, marked KWP2000, when a loaded CDD or ODX describes a KWP2000 ECU; their status byte is shown as recorded and not interpreted, and a clear of one group only is never counted as confirmed. Lists of supported codes (0x18 mode 1 or 3) are ignored and 0x17 only updates a code already listed. **Signals around first report** lists the decoded signals that changed within 5 s of the first report (a DBC must be loaded), lets you add them to the plot and open the frames. The first report is when the recording first shows the code; the fault can be older, and a change close in time is not a proven cause. **Export DTC report…** saves one HTML or PDF file for a colleague: ECU identity, DTC history, the signals around each first report (up to 30 DTCs, 10 signals each) and the requests that read or cleared trouble codes. Identity masking applies. With the interface in Italian the report is in Italian; names from your files and official code names stay as they are.
- **ECU identity**: one card per ECU (VIN, part and software numbers, calibration identifiers...) built from the recorded identification reads. **Mask VINs** is on by default.
- **Flash, security and state**: transfer sessions (blocks, throughput, outcome), the SecurityAccess timeline and the ECU state lanes (session and security level over time). Seeds and keys are never shown; only their lengths and the outcome are listed.
- **Conformance**: UDS, ISO-TP and declared-versus-observed findings in one grid grouped by rule, with a severity filter, a source filter, a search box and a catalog selector (it lists the catalogs you already loaded). The detail text shows the caveat of the rule and the first frames involved. **Export CSV...** saves the filtered list.

#### Catalog-driven interpretation (CDD / ODX / DTC tables)

When a CDD, ODX/PDX or DTC table is loaded, every UDS surface reads it through one facade and shows the result with a **source tag** (`[source: CDD]`, `[source: ODX]`, `[source: DTC table]`, or `[source: ISO]` when the text comes from ISO 14229 itself; nothing is guessed when no source explains a value):

- **Conversations**: the detail strip gains a `Catalog:` line with the service name, DID and routine names, scaled values with units (a single-DID read is decoded; structured ODX records are walked field by field), DTC texts, the meaning of a negative response code for that very service (the ISO name always stays next to a catalog text), session and security-level names, and "possible ECU job" when the observed services equal the declared sequence of an ODX job (observed evidence only). The search box also matches catalog text.
- **Trace, UDS column**: DID, routine, session, security-level and reset names, and negative response meanings, with the same tags.
- **Events and Conformance**: an event or finding whose frames belong to a diagnostic conversation shows that conversation's catalog reading (`Catalog:` line of the detail text; searchable).
- **DTC stories**: a *Description* column and a `Catalog:` line with the DTC text of the loaded catalog.
- **ECU identity**: a DID that a loaded catalog defines is shown with the catalog name instead of the standard name.
- **Flash, security and state**: security attempts show the level name; session and security lanes show the catalog name next to the state.
- **Export for AI**, the **HTML/PDF report** and the **CLI tables** (`conversations`, `events`, `dtc-story`, `conformance`, `identity`, and `report faults --catalog`) add the same readings, tagged. With redaction on, the decoded value of an identification DID (VIN, serial numbers) is replaced by `[redacted]`. Without a catalog nothing changes: no extra column or section appears.

If two loaded catalogs give different names for the same item, none is chosen: the item stays unnamed rather than depending on load order. A DTC snapshot or extended-data record is decoded with the layout declared for its record number.

**Event settings...** (top right of the workspace) edits the thresholds the event detectors use: bus-error bursts, error-passive and bus-off levels, network management frames, the power-state silence, and signal level rules (name, signal key, threshold, direction, hysteresis, minimum duration, severity). Invalid values are listed in red and keep **Apply** disabled. Applying re-runs the event detection on the loaded trace and marks the project as changed.

When two traces are compared (Statistics, Regression), the diagnostic differences between them (new, lost or changed conversations, DTCs and negative responses) are added to the regression findings.

#### Authentication and ResponseOnEvent (Flash / Security / State)

The sub-view "Authentication / ROE" lists UDS 0x29 Authentication exchanges (sub-function, outcome, the state the ECU reported, failures in a row) with the AUTH-001..005 findings, and the ResponseOnEvent (0x86) setups with the number of event-triggered responses attributed to each. Certificates and proofs are only counted. The flash session grid shows 0x38 file transfers in the "File (0x38)" column; paths are always displayed redacted as `[path]/name`.

#### WWH-OBD, OBD, J1939 and DoIP

UDS reads of 0xF4xx / 0xF5xx-0xF7xx / 0xF8xx identifiers are interpreted as OBD PIDs, on-board test results and info types (a loaded CDD/ODX definition always wins). The OBD and J1939 protocol tables name the mode, the DM / PGN and the transport kind (BAM, RTS/CTS, ETP). Open a .pcap / .pcapng to read UDS over Ethernet (DoIP): the conversations appear in the diagnostics view with the source "Ethernet / DoIP"; frame-level source evidence is not available for DoIP, only the capture packet index.

#### Event settings: cycle timing, E2E, gateway, drive cycles, plausibility

Events & Diagnostics > Settings opens the vehicle event settings. Below the bus-error, network-management, power-state and signal-rule groups you find: cycle timing (tolerance, timeout after N cycles, early bursts, optional learning of periods for messages without a DBC cycle time), E2E streams (one row per CAN ID with profile 1, 2, 4, 5, 6, 7 or 11, data ID, CRC or header byte, counter bit, payload length), gateway routes (source and destination channel and ID; "Suggest routes from the trace" proposes routes whose payload sequence reappears on another channel - these are inferred and marked as such), drive-cycle signals (ignition and engine keys, thresholds, bus-silence gap) and signal plausibility checks. Errors are listed by row and Apply stays disabled until the input is valid. In the DTC stories grid the "Cycle" column shows in which drive cycle a code was first reported.

#### Diagnostic reports, partial loads, queries and trace alignment

The analysis export zip includes `diagnostic-report.pdf` and `diagnostic-report.html` next to the summary report. **Open time window...** (Trace view, next to Open) asks for a start and end in seconds and loads only that range; a banner at the top of the window and the Import health list state how many frames were loaded and how many were left out. In the diagnostic conversations view the query box accepts the diagnostic query language (`svc=22`, `nrc=31|78`, `ecu=0x7E0`, `dur>50ms`, combined with AND, OR, NOT); an invalid query is explained next to the box and leaves the list unfiltered. **Save query** stores it in the project, the list next to it reloads it and **Remove** deletes it. When two traces are compared, the field "Clock offset (ms, blank = auto)" on the ID compare tab shifts the comparison trace; blank uses the offset saved in the project or estimates it from diagnostic requests present in both traces, and the result is shown and saved with the trace. The Authentication / ROE sub-view lists every ResponseOnEvent response with the setup it was attributed to.

#### J1939 diagnostics and UDS over J1939

- The J1939 event detectors follow DM1/DM2 and now also DM12 (emission-related active codes) and DM4 freeze-frame records (event kind `dtc.j1939.freeze-frame`). DM14-DM16 (memory access) and DM24-DM26 messages are decoded with layouts that are written from the public description and marked "unverified" until a trace of your own confirms them.
- **Settings > Events & Diagnostics > Event settings > J1939 UDS PGNs** lists the PGNs that carry UDS over J1939 transport sessions. No PGN is built in. "Detect from the trace" looks for transport sessions whose payload has a UDS request and a paired response; candidates seen as two or more pairs are *Probable*, a single pair is only *Hypothetical* and is never used automatically. "Confirm probable candidates" copies the probable ones into the list; Apply stores the list (application-wide) and re-runs the diagnostic analysis. The resulting conversations show "J1939 / UDS" in the ECU column and link to the real transport frames.

#### DTC formats

When an ECU announces a DTC format identifier in an earlier ReadDTCInformation count response, later list and record responses of that ECU use it: format 0x02 (J1939) is shown as SPN / FMI. The DTC is three bytes in every format: occurrence count and conversion method belong to J1939 DM messages, not to ReadDTCInformation. A format 0x02 response whose length fits only a four-byte layout is kept raw and flagged as non-standard. This layout is not verified against the standard.

#### ResponseOnEvent windows

The ResponseOnEvent setup list shows the eventWindowTime value together with a note ("infinite", "expired at ...", or why the window was not evaluated). A window is judged only for the values the program knows (infinite, current cycle, current and next cycle) and only when a cycle boundary was observed (a later drive cycle or a positive ECUReset response). Responses that arrive after the window had ended are labelled so. No value is ever converted to seconds.

#### IO control (0x2F) and catalog definition export

0x2F requests and responses are decoded with the state, status and enable-mask definitions of a loaded CDD or ODX. The catalog definition export workbook has an "IO Controls" sheet and a "DTC Record Layouts" sheet (shown only when the catalog has such entries).

#### Conformance workbook

Events & Diagnostics > Conformance has **Export XLSX...** next to Export CSV. The workbook has Summary, Findings and Rules sheets and contains the findings currently shown (after the severity, source and search filters). When identity masking is on, free text is redacted. The command line offers the same through `rbgcan conformance <trace> --xlsx <file.xlsx>`.

#### Event categories on the plot strip

Timing (cycle, timeout, loss), Gateway, E2E and Plausibility findings have their own marker kinds, legend entries and filter checkboxes on the plot event strip. Old projects load unchanged and all new kinds start enabled.


### Analysis tools (Trace page)

The **Analysis tools** expander on the Trace page is collapsed by default; open it to show the
buttons below. Each analysis opens an evidence table, with source frame numbers, in its own
window, and the tables can be exported as CSV. None of these tools transmits frames or queries
an ECU; they only read the loaded trace.

- **J1939 messages…** reassembles multi-packet J1939 messages (BAM and RTS/CTS), lists DM1/DM2
  fault codes and address claims, and gives their source frames. A 29-bit reading is one possible
  interpretation of the identifier, not proof of the network protocol.
- **XCP / CCP…** decodes XCP-on-CAN (classic CAN and CAN-FD) and CCP 2.1 calibration traffic.
  These protocols have no fixed CAN identifiers, so the tool looks for CONNECT handshakes (a
  master frame answered by a positive response within 200 ms) and lists each candidate identifier
  pair as a *Detection* row with a confidence value (at most 0.90) and its evidence frames; pairs
  with confidence 0.60 or more are decoded. Each command is paired with its response (XCP
  RES/ERR/EV/SERV, CCP CRM matched by command counter) with error-code names, latency, unanswered
  commands and an error summary; DAQ packets are grouped per PID and their payloads are not
  interpreted. Multi-byte XCP fields are shown as numbers only when a CONNECT response in the
  trace announces the byte order. The CLI equivalent is `rbgcan report xcp` (optionally with
  `--cmd-id`, `--res-id`, `--protocol`, `--daq-ids` to skip detection). Verified on hand-built
  frames only, not against a reference tool or real ECU logs.
- **OBD-II…** decodes OBD-II requests and responses (modes 01 to 0A) into PID values, DTCs and
  the VIN where present.
- **Counters & checksums…** looks at undocumented identifiers and lists *candidate* rolling
  counters and checksum/CRC bytes. Results are evidence to review, never a signal definition.
  Detection in this release covers Intel bit order and one-byte checksums only.
- **Bus load timeline…** shows per-second bus load for each channel. It uses the bitrate you type
  for that channel in **Statistics** (`bus load @ … kbit/s`). The bitrate is never detected from the
  file, so the result is an upper estimate that is only as good as that input. If an ASC file contains
  recorder-written `Statistic:` / `Status:` lines, the report adds *Logged load %*, *Logged controller
  state* and a *Load source* column (`logged` when the recorder wrote a value for that second,
  otherwise `estimated`), and the Statistics page shows the mean logged load next to the estimate.
  Logged values are the recorder's own figures; they are shown side by side and never replace the estimate.
- **Suggest best DBC…** ranks the loaded DBCs per channel by how well each explains this trace.
  It is a ranking aid: a high rank does not prove that the database matches the vehicle.
- **DBC coverage…** compares the trace with each loaded DBC: CAN IDs the DBC does not know (with frame
  and byte counts), payload bytes that no signal covers or that are missing because a frame is shorter than the
  declared length, and signals whose observed values leave their declared min/max. It reports what the
  files say; a "bytes not covered" entry can simply be a reserved field.
- **LIN frames… / LIN timing… / LIN diagnostics… / LIN signals (LDF)…** work on LIN records found
  in the trace. They are filled from **BLF** files (LIN_MESSAGE, LIN_MESSAGE2, CRC/send/receive
  errors, wake-up, sleep). Frames shows PID parity and whether the recorded checksum is classic or
  enhanced (diagnostic frames 0x3C/0x3D must be classic); Timing gives period and jitter per ID;
  Diagnostics reassembles node-configuration and UDS-on-LIN messages (single, first and
  consecutive frames) from 0x3C/0x3D; Signals asks for a LIN Description File (.ldf) and decodes
  its signals and encodings. Each row names its LIN frame number.
- **FlexRay matrix…** shows, per slot, the cycles seen, null frames, recorder-flagged error frames
  and inferred missing slots. The schedule is not known, so the repetition is inferred from the
  cycles actually seen; header/frame CRCs are not recomputed. FlexRay is read from BLF only.
- **CAN XL frames…** lists CAN XL frames (priority ID, VCID, SDT, SEC, RRS, acceptance field,
  payload). They are read from candump `-L` logs (`.log`/`.txt`) and SocketCAN pcap/pcapng captures;
  payloads must be 1..2048 bytes and invalid records are rejected and counted in the import health.
  The SDT is shown raw; a name appears only for 0x01 (content-based addressing) and 0x03 (CAN CC / CAN FD
  tunneling). CAN XL in BLF, ASC, MF4 and TRC files is counted as unsupported, not decoded.
- The import summary reports counts such as "1,204 LIN frames, 300 FlexRay frames imported". ASC
  LIN lines of the Vector converter form (`time Li id Rx|Tx len data... checksum = XX`, no channel
  number, so channel 1) are decoded; other ASC LIN, FlexRay and CAN XL lines are counted as
  unsupported, not decoded. BLF LIN_*2 error objects (types 58-62) are also counted as unsupported. Command line:
  `rbgcan report lin <trace> <out.csv> [--ldf f.ldf]`, `rbgcan report flexray <trace> <out.csv>` and
  `rbgcan report canxl <trace> <out.csv>`.
- Verification status: LIN_MESSAGE2/sleep BLF and the ASC `Li` form were cross-checked against a
  few small Vector-converter sample files (same frame in BLF and ASC); the other LIN objects and
  all FlexRay and CAN XL paths are tested on hand-built data only (no real FlexRay log, no real CAN XL capture).
- **E2E check…** checks the AUTOSAR E2E counter and CRC (profiles 1, 2 and 5) of one CAN ID.
  Enter the Data ID (hex), the expected cycle time, the CRC byte index and the counter start bit,
  or press **Apply detected settings** after a check suggests them. The verdict covers the counter,
  the CRC, lost or repeated frames and gaps. **Only problems** filters the per-frame table and
  **Export CSV…** saves it. E2E was verified on hand-built frames only, with CRC check values
  confirmed against an independent reference; compare results with your own E2E configuration.
- **Trace tools…** cuts a time range, shifts time, splits at gaps or remaps channels, then
  **Save as…** writes ASC, CSV, TRC, BLF or MF4. The original file is never modified. MF4 cannot
  hold every frame; frames it cannot represent are counted and reported.
- **Merge traces…** merges several trace files into a new file using the chosen mode (by time,
  sequential, separate channels). The sources are not modified.
- **Notes…** attaches analyst notes to a frame or time range (**Use selected Trace frame** fills
  the range). Notes are saved with the project and exported with **Export CSV…** or
  **Export Markdown…** (see section 7).

The same expander also holds trace import health, the A/B measure and the rule bookmarks described
above.

### Customize the navigation rail and small-screen layout

Drag a workspace button in the left rail to place it above or below another workspace. The
custom order is remembered between launches. This changes only visual order: saved sessions,
navigation commands and workspace identities remain stable.

**CAN Explorer** (last item of the rail) starts with a simple list of observed signals and their trend, like a
CANalyzer-style signal list; related signals can be searched and the synchronized advanced panes are optional.
See section 4 for the plot and signal tools.

The **Session & tools** expander contains Save/Load session, presets, report export, layouts,
theme, Welcome, Show next steps, About, and License and commercial use. It starts collapsed and remembers its state, preventing occasional
commands from taking permanent vertical space on a small display.

In Trace, drag the horizontal splitter immediately below the density overview to resize the
overview from a compact strip to a taller timing graph. Its height is saved locally. The raw
Trace table keeps a minimum usable height, so enlarging the overview cannot hide the frames.

### Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+O` | Open a trace |
| `Ctrl+Shift+O` | Load DBC files |
| `Ctrl+Alt+O` | Open a log session folder |
| `Ctrl+E` | Export report |
| `Ctrl+S` | Save the analysis project |
| `Ctrl+1` to `Ctrl+9` | Go to the 1st to 9th workspace in the navigation rail |
| `Ctrl+K` | Search everywhere |
| `Ctrl+F` | Focus the search box of the current workspace |
| `Ctrl+Enter` | Open the selected signal in Quick Plot (Signals) |
| `F1` | Guided tour |
| `Esc` | Clear a focused local search |
| `Esc` | Close a secondary window (not while typing in a text field; asks if you changed something) |
| `Ctrl+G` | Go to time (Trace) |
| `F3`, `Shift+F3` | Next / previous match (Trace), change (Signals) or correlation pair (UDS) |
| `Ctrl+0` | Reset plot zoom (Signals) |
| `M` | Toggle a marker on the selected frame (Trace) |
| `Space` | Start or pause replay (Trace, Signals, Byte Matrix) |
| `L` | Lock the active row on the plot (plot focused) |

## 3b. DBC Manager

The DBC Manager is a master-detail view:

- select a **database** on the left to scope the message table;
- select a **message** to scope the signal table;
- clear the selection to see everything.

Per database you can set:

- **Match by J1939 PGN** — matches frames by Parameter Group Number so the same PG sent by
  different source addresses still decodes. Enable it for J1939 databases.
- **Bus assignment** — restrict a DBC to one channel so multi-bus traces are not mis-decoded.

The *Unmatched trace IDs* panel lists every trace identifier no DBC matched, with a hint
explaining why (e.g. "same J1939 PGN — enable Match by PGN", or "excluded by channel
assignment"). DBCs with parser warnings show a ⚠ badge; hover it to read what was skipped.

### DBC consistency check

Open the DBC inspector (pop-out) and choose the **Consistency check** tab, then **Run consistency check**.
Every finding has a rule ID (`DBC-001` ... `DBC-074`), a severity (Error, Warning, Review), the message and
signal concerned and a detail text; **Export CSV** saves the list. Rules cover duplicate message IDs and names,
signal overlap, signals beyond the message length, physical min/max that the bit width cannot encode,
value descriptions out of range, undefined or unused nodes, attribute definitions/defaults/values,
multiplexing (including extended `SG_MUL_VAL_`) and J1939 consistency.
Rules that need the original file (nodes, attributes, orphan `VAL_` lines) run only when the DBC is still
readable at its original path; the summary line states how many rules were skipped. The check is
definition-only: it says nothing about what an ECU really sends, and "Review" items are hints, not defects.
The window runs without trace data, so the cycle-time-versus-observed rule (`DBC-051`) is skipped there; it is
available in the library.

### Fault reaction check

Checks a fault injection run on a test bench against the recording of the same measurement. The bench
report is a CSV file that any tool can write (see *Format of the fault test report* below); it supplies the time of each fault and the expected reaction;
RBG CAN Insight then looks for the reaction itself in the recorded frames and compares both verdicts.

1. Open the recording and the DBC of the test (needed for signal reactions and missing messages).
2. Choose **Fault test report…** on the Dashboard or **Fault reaction check** on the UDS page and open
   `RBG_Report_*.csv`. You can also drop the recording, DBC, CDD/ODX and report on the main window
   together, or name them on the command line of `RbgCanInsight.exe`.
3. Read the **Comparison** column: *Confirmed* means the recording gives the same verdict, *DIFFERENT*
   means it does not. Double-click a row to open the frame of the reaction in the Trace view.

4. **Save check result…** writes `<report>_CANInsight.csv` with one line per test: result of the check
   (`CONFIRMED`, `DIFFERENT`, `PARTIAL`, `NOT VERIFIABLE`), slowest reaction and recovery, number of runs and
   the recording. Other tools can read it; the verdict of the test bench is not changed.

5. **Compare with earlier report…** opens the report of an earlier run, for example with the previous ECU
   software, and adds three columns: verdict and time of then, difference in milliseconds, and *WORSE*,
   *SLOWER*, *Fixed*, *Faster*, *Unchanged*, *Limit changed* (the two runs used another time limit, so neither is better or worse) or *New*. Only the two bench reports are needed, no recording.

The comparison matches tests by requirement, disturbed signal, fault and expected reaction, not by their number.
With several loops the slowest one counts, and one failed loop makes the test fail. *SLOWER* needs more than 20 ms
(110 ms for DTCs) and more than 10 %, because the bench measures in steps of 10 ms and asks about DTCs every
100 ms. Tests of the earlier report that were not run now are named above the table.

| Reaction | Evidence in the recording |
| --- | --- |
| Signal | First received frame after the fault whose decoded value fulfils the condition |
| DTC | Positive answer to `0x19 02` with the DTC and its test-failed bit, or to KWP2000 `0x18` with the DTC (load the CDD/ODX of a KWP2000 ECU). Each ECU is judged on its own |
| DM1 | First DM1 (single frame or BAM/RTS-CTS) with the SPN and FMI |
| Message missing | Silence of the message for the stated time |

A verdict is given only when the recording proves it. *INCONCLUSIVE* and *Not verifiable* come with the
reason: reaction already present before the fault, recording ending too early, DBC missing, different
values on two channels, or a time within 1 ms of the limit (the report has whole milliseconds).
A DTC time is the time of the answer that showed it, so it depends on how often the DTCs were read.
**Time offset** is only for recordings that were cut or shifted. Reports without the
time columns are listed without a verdict. The check was tested with synthetic runs, not yet with a
recording from a vehicle.

**Format of the fault test report.** **Save example report…** writes a file with one test for each kind of
reaction and all columns named: use it as a pattern for the output of your test bench. Text file (ANSI or UTF-8), `;` as separator, one line per run, no quotation
marks. The header line must begin with the first eleven names of this table; the other columns are optional,
but without them only the comparison of two reports is possible.

| Column | Name | Content |
| --- | --- | --- |
| 1-2 | `loop`, `test` | Numbers from 1 |
| 3-4 | `requirement`, `message` | Requirement and disturbed message, as text |
| 5 | `fault` | 1 blocked, 2 forced value, 3 offset, 4 wrong length, 5 inverted bits, 6 frozen data, 7 duplicated |
| 6 | `changed_frames` | Number of disturbed frames |
| 7-9 | `reaction_ms`, `limit_ms`, `recovery_ms` | Whole milliseconds; 0 = did not happen |
| 10-11 | `verdict`, `remark` | `PASS`, `FAIL` or `INCONCLUSIVE`; free text |
| 12-13 | `signal`, `expected` | Disturbed signal; expected reaction as text |
| 14-17 | | Start, fault, fault removed, end: milliseconds since the start of the measurement, 0 = did not happen |
| 21-22, 24 | | Signal reaction: message, signal, value |
| 25 | | DTC reaction: DTC in hexadecimal |
| 29 | | Kind of reaction: 0 signal, 1 DTC, 2 DM1, 3 message missing |
| 30 | | Signal comparison: 0 equal, 1 different, 2 greater, 3 smaller |
| 31-32 | | DM1 reaction: SPN and FMI (above 31 = any) |
| 33-34, 36 | | Limits in milliseconds: reaction, recovery, silence of a missing message |

A complete line has at least 42 columns; columns that are not named here may be empty. Without columns 18 to 42
the run is listed, but its reaction cannot be checked against the recording.

### Catalog consistency check (CDD / ODX / PDX)

On the UDS page choose **Catalog check**. The window runs the documented `CAT-001`..`CAT-026` rules over
all loaded diagnostic descriptions and lists findings with severity (Error, Warning, Review), ECU, object
and detail; **Export CSV** saves them. Rules cover duplicate DIDs, DTCs, routines and services per ECU,
DIDs without length or type, overlapping fields or fields beyond the DID length, invalid bit positions,
minimum above maximum, zero scaling factor, inconsistent value tables, DTCs without text or with numbers
above 24 bits, guessed service IDs, services lacking a session/security pre-condition when others declare
one, conditions that name undefined services, impossible CAN identifiers of diagnostic connections,
unresolved or ambiguous type references and fields without physical conversion. Like the DBC check
it reviews the description only. It works on what the readers retained, is **not** an ODX XSD validation
and was not compared with Vector tools; "Review" items are hints. The same check is available as
`rbgcan check-cdd`.

### Inspect recorded DBC bits and exact 64-bit raw codes

Select a DBC message and signal to open the bit-layout inspector. Its recorded
example is tied to one concrete source frame and CAN channel; an inactive mux
branch shows raw source bits but is **not** presented as a decoded observation.
The inspector reports exact integer decimal and hexadecimal raw codes from the
original payload for both Intel and Motorola signal layouts, including signed
64-bit values. Source-backed `VAL_` descriptions use exact integer lookup.

The physical value and time-series graph still use floating-point scaling.
For integer codes outside the unambiguous IEEE-754 range (above 2^53−1 in
magnitude), the inspector explicitly marks physical scaling as approximate.
The exact raw bit pattern is retained in the inspector; do not use the rounded
time-series raw number to verify a large 64-bit state. IEEE-754 signals expose
their exact bit pattern separately and do not treat those bits as an integer
`VAL_` code.

DBC engineering validation checks that classic `mN` multiplex branches have
a valid integer root selector and that the selected code fits its width. For
extended `SG_MUL_VAL_` definitions, it checks named controllers and ranges.
An invalid/missing selector is reported for review; ambiguous branches must
not be treated as definitely active or definitely bit-exclusive. Signed
selectors use signed coded values, not the same bits reinterpreted as unsigned.

## 3c. Pop-out windows

Some analysis views open in their own window so the main workspace stays where it is. A pop-out
shows the loaded analysis; it does not change the trace file. DBC editing from the signal inspector
follows the rules in section 3b.

- **DBC signal inspector** — select a message and signal in the DBC Manager, then press
  **Signal inspector ↗**. The window shows the bit layout, encoding and units, value meanings
  (`VAL_`), observed raw values and source attributes. Its buttons include **Add to chart**,
  **Quick Plot ↗**, **Related DIDs** (recorded UDS-to-CAN correlations involving this signal),
  **Source frame**, and **Open first source frame** / **Open last source frame** for the observed
  raw codes.
- **UDS transaction detail** — double-click a transaction in **UDS Analysis → Transactions**. Its
  full request, response and decoded DID detail opens in a window.
- **Statistics reports** — on the Statistics page press **Reports in a window ↗**. The nominal-cycle,
  transition, network-matrix, trigger, sequence and compare reports open together in one larger window.

Other windows (Quick Plot, Signal charts, Derived signals, Signal analysis, E2E check, Trace tools,
Notes, Merge DBC versions, Compare signal, Trace health, Spec vs trace, Signal overlay) are described
in the section where their button appears.

## 4. Find and plot recorded signals

### The quickest path

Press **Ctrl+K** (or **Search everywhere**) and type a signal name, CAN ID,
message, ECU or DID. Recorded-signal results are taken from actual decoded
Trace timelines, **including constant signals**: the Change Matrix is a
separate result for change investigation. Each recorded result identifies
its DBC, physical CAN channel and 11-/29-bit message ID, so identically
named signals on different buses or original recordings cannot be silently mixed.

Click **Open** on the result (or use Up/Down + Enter) to focus the exact
signal in **Signals & Plot** and add it to the main chart. No other plotted
signals are removed. Click **Clear** to restart universal search without
closing it, or **Close** / Esc to dismiss it.

Alternatively, enter **Signals & Plot** and use the search box. Space-separated
terms are combined as AND on the **same observed series**, for example
`ch2 EngCoolantTemp`, `0x100 Mode`, `ECM EngineLoad` or
`logger:2 EngCoolantTemp`. In a **multi-file analysis**, choose a physical recording directly from the
**Recording** dropdown (**All recordings**, **Logger 1**, **Logger 2**…).
The signal table and main plot follow the chosen logger together; selecting
a different logger does **not** discard previously checked plotted curves.
Returning to All recordings restores those selections without reimport.
You can also search `logger:1`, `logger:2` (1-based) within the
selected scope. The separate **Recording** column identifies each file.
Matching CAN IDs, channels and timestamps from different recordings no longer
merge into one decoded signal curve. Quick Plot shows the logger explicitly.
This does not imply synchronized logger clocks or shared ECU identity.
The signal table begins with **Signal**, **Value @ cursor** and
**Last source**, followed by an explicit **↗ Plot** action for a
dedicated Quick Plot and a checkbox for the main comparison chart.
`Changing only` and `Plotted only` narrow the table.
**Clear filters** returns to all observed signals **without deleting
the chart selections, watch list or time position**. The visible/total
result count explains the current filter scope.

### Saved diagnostic investigations in Data Studio

In **Data Studio → Compare**, set the original logger, DTC search/status
and DID↔DBC hypothesis filters. Choose **Save DTC + DID review** to save
the parameters in the active analysis tab (a tab is created if needed).
The native session stores a compact recipe, **not** DTC tables or copied
CAN frames. Opening that analysis again restores the saved filters and
returns to Compare, using the currently imported original evidence.
A saved logger path that cannot be matched to an imported recording
is **rejected**, never silently changed to All recordings. Use **Save
session** to persist these notebook tabs to disk.

### DTC snapshot CAN byte evidence in Data Studio

Choose **Data Studio → Compare → DTC investigation**, select a fault and
a precise recorded event. Only snapshot/extended-data records belonging
to that event appear below. A clear/status-only event never inherits
a record from a different read. Select a record or field; **Source CAN
frames** and **Verified CAN byte evidence** display the original frame
and payload-byte offsets when the entire ISO-TP response was verified.
Use **Open record in Trace** or **Open field in Trace** to navigate to
the original CAN evidence (first frame for multiframe data). Unverified
values retain raw bytes, not a purportedly verified measurement.

### UDS, DTC and CDD/ODX ↔ DBC in Data Studio

Use **Data Studio → Compare** for source-scoped diagnostic investigation
without running a cloud cluster or connecting to a live ECU.

- **DTC investigation:** one history per original physical logger, ECU,
  channel and fault code. Check the CDD/ODX definition source, status,
  0x14 clear operations and snapshot/extended-data availability; choose a
  timeline event to open its exact recorded CAN frame. **Open in UDS**
  displays the same DTC in the specialist Fault memory view.
- **DID ↔ CAN/DBC investigation:** review the CDD/ODX DID definition,
  DBC candidate signal, actual source identifier, original paired
  UDS/CAN frames and numeric fit. Use the two source-frame actions
  to inspect the request/response or CAN signal evidence, or choose
  **Inspect in UDS** for the complete pair-by-pair view.

The recording picker scopes both tables and does not silently assign
unverified matches to a logger. A strong statistical match is a
**hypothesis**, not proof that two ECU quantities are identical.
Use **Save DTC + DID review** to save the diagnostic filters as a tab recipe.
The saved analysis library also preserves tabs and their recipes along with
source fingerprints. Reopening requires the original files; changed sources
require confirmation and missing sources prevent reopening. CAN frames and
computed results are not stored in the saved analysis.

### Open the exact CAN curve from a DTC snapshot lead

In the DTC snapshot → DID → CAN/DBC candidate grid, select a candidate
and choose **Plot exact CAN source**. This opens the decoded signal
that supplied the independent correlation, matching the original
recording, physical bus, observed wire ID/format and complete DBC
signal identity. A source mismatch or duplicate match is rejected;
the graph is focused on a recorded paired CAN sample, *not* an assumed
snapshot time. Use **Investigate selected candidate in UDS ↔ CAN** to
inspect the underlying time-series DID and CAN witnesses.

### DTC status bit evidence and clear operations

Select a recorded DTC event in **Data Studio → Compare** to inspect the
eight ISO 14229 status flags and their changes from the preceding
comparable status. An acknowledged 0x14 ClearDiagnosticInformation is
**not** a read-back of the DTC's state via 0x19: the explanatory text
marks that distinction and starts a new comparison baseline after clear.

### DTC snapshot → DID → CAN/DBC leads in Data Studio

In **Data Studio → Compare → DTC investigation**, select a fault and the
specific recorded **0x19 snapshot event**. The new **DTC snapshot DID →
CAN/DBC candidates** grid joins only verified snapshot DID source bytes
to independently source-paired DID↔CAN/DBC hypotheses in the **same
physical recording**. It shows the selected raw/engineering snapshot field,
CDD/ODX file, DBC signal, CAN channel and separately recorded value-pair
count. A shared DID and same logger are *navigation leads*, not proof
that the snapshot value was itself paired with the DBC signal. An unknown
physical logger, absent source spans or rejected/unpaired fit produces
no link. You can investigate a selected hypothesis in UDS ↔ CAN and
navigate to its real source frames. Each event is isolated from later
reads and clear operations.

### Change Matrix provenance in a multi-file session

In **Change Matrix**, the **Recording** dropdown provides All recordings or
one original logger. Activity, changed/missing classifications, detailed
source-frame links and CSV/XLSX export follow that physical source. The
Recording and CAN columns identify every finding. Exports append original
source path and CAN channel without changing legacy output columns.
If an imported logger has no DBC signal evidence, the matrix explains this
instead of inventing missing signals from another logger's CAN IDs.
The selector does not synchronize independent recorder clocks.

### Reading the plot correctly

By default analog curves use **sample-and-hold**: the value remains the
last *actually decoded sample* until a new recorded frame arrives.
You can enable **Linear lines** for smoother visual interpolation, but
interpolated slopes are **not additional recorded measurements**.
Enum/multiplex/short digital fields are shown as stepped logic lanes.
Multiple analog signals with different units can use independent Y scales.

The chart remains navigable through a quiet interval after a selected
ECU stops transmitting. When no plotted signal has a **new sample**
in the current window, the UI says so rather than inventing observations.
**Last source** tells you how long ago the value was recorded; its tooltip
identifies the original frame and timestamp. Quick Plot shows the same
source provenance in its side panel.

**Legend.** The **?** button in the plot corner opens a legend of every symbol the plot and its event strip use (sample point, full-scale raw value, recorded change dot, bookmark, UDS request and response, negative response, DTC, bus error frame, traffic gap). When you zoom out, sample points are thinned automatically so the plot stays readable; zoom in to see every recorded sample.

**Hover tooltip.** Pointing at a curve shows labelled rows: signal, value, time, frame number, source (channel, identifier width and identifier) and raw/DBC details.

**Event strip.** A thin strip above the plot marks diagnostic requests and responses, negative responses, DTCs, bus error frames, traffic gaps longer than one second and your bookmarks, on the same time axis as the plot. Nearby events merge into one mark with a count. Clicking a merged mark zooms into it; clicking a single mark opens its frame in the Trace or UDS view. The **Events** button next to the strip chooses which event types are shown. The strip has a fixed height, so nothing moves while you work with it.

Pointer and keyboard actions:

- **Click:** X1 cursor; **Shift-click/right-click:** X2 cursor, for
  elapsed time and observed values at both timestamps. With both cursors set, each signal's readout also shows
  `min / max / avg / n` between X1 and X2 (avg is time-weighted over the held signal; min/max include the value held
  at the earlier cursor; nothing is invented before a signal's first recorded sample).
- **Keyboard cursors** (plot focused): **Shift+←/→** moves X1 one pixel, **Ctrl+←/→** moves X2
  (**PageUp/PageDown** with the same modifier = 10 pixels); **Shift/Ctrl+↑/↓** jumps X1/X2 to the previous/next
  recorded sample of the active signal. **Tab / Shift+Tab** choose the active signal (marked ► in the legend) and
  **L** cycles its line style: default, steps (hold), line, dots. Line styles are remembered for the session only.
- **Ctrl-click:** jump to Trace at the clicked time.
- **Mouse wheel:** zoom; **Shift-wheel:** pan; **Ctrl+0:** reset plot zoom.
- **F3 / Shift+F3** in Signals & Plot: next/previous actual recorded
  change for the selected signal.
- **Ctrl+Enter** in Signals & Plot: open the selected signal's Quick Plot.
- **Ctrl+F:** focus search in the current workspace; **Esc** clears a
  focused local search; **Ctrl+K:** universal search; **F1:** guided tour.

### Raw full-scale markers are not error diagnoses

The hollow **○RAW** marker indicates the all-ones raw bit pattern of a
DBC signal, *not necessarily* an invalid reading. Some DBCs explicitly
assign that code to “unavailable”; others permit it as valid data.
Check the actual `VAL_` descriptions and source definition before
concluding that a sensor failed. The source frame remains available in
Trace and the DBC inspector.

Use the **★** action from Trace or Byte Matrix signal details to pin
important signals in the watch list. The watch list displays the selected
time's last recorded signal values; it is **offline replay**, not live
bus acquisition.

### Display settings

The chart's linear/hold choice, Y-axis mode, legend visibility and
cumulative replay mode are saved as local display preferences.
Search and result-hiding filters are deliberately not restored on
the next launch, so the app does not unexpectedly reopen with hidden
recorded signals.

### Signal analysis, charts and derived signals

These three tools sit beside the chart on **Signals & Plot**. They use only recorded samples.

- **Signal analysis…** opens a window for the selected signal with statistics, a time-weighted
  histogram (each value counts for the time it was held), constant runs and a dominant frequency.
  The frequency is an estimate from the recorded sample times.
- **Charts…** opens a window with three views:
  - **Histogram** — distribution of one signal, weighted by **Time held (seconds)** or
    **Per sample (count)**, with 1 to 500 bins. **Export CSV…** saves the bins.
  - **XY plot** — one signal against another, with the correlation and a regression fit.
    Correlation shows that two values move together, not that one causes the other.
  - **Spectrum** — frequency content with the top peaks. Choose the FFT window (Hann is the
    suggested default), the resampling mode (**Hold last value** or **Interpolate**) and
    **Remove average** to hide the constant offset. Frequencies above half the resampled rate
    cannot be resolved.
- **Derived signals…** computes a new signal from recorded ones with a formula. The window
  shows error positions while you type and a preview chart. **Open in Quick Plot** opens the result
  marked as not recorded, and **Export CSV…** saves it.

Expression syntax:

- Variables are signal names (letters, digits and underscores) or any name in backticks. A name
  containing a dot must be in backticks, for example `` `Engine.Speed` ``. A dot outside backticks
  is a syntax error.
- Operators: `+ - * / %`, comparisons `< <= > >= == !=`, logic `&& ||`, `!`, and parentheses.
  Comparisons and logic give 1 for true and 0 for false.
- Functions: `abs(x)`, `min(a, b)`, `max(a, b)`, `sqrt(x)`, `pow(a, b)`, `clamp(x, lo, hi)`,
  `if(condition, a, b)`.
- Time functions: `prev(x)` (previous value), `delta(x)` (change since the previous point),
  `rate(x)` (change per second between points) and `avg(x, seconds)` (average over a time window).

Examples (the window offers them as buttons; replace the placeholder names with your signals):

- `a - b` — difference of two signals.
- `rate(speed)` — rate of change of a signal.
- `avg(temp, 2)` — two-second average.
- `if(speed > 50, 1, 0)` — 1 while the speed is above 50, otherwise 0.

Evaluation: the result is sampled at the union of the timestamps of the signals used. Each signal
keeps its last recorded value between samples (no interpolation). The result is undefined (blank)
before the first sample of an input, and undefined values propagate. Division or modulo by zero
gives an undefined result. Time functions act on the points of the result, not on the raw frames.

## 5. Analyze the Change Matrix

Open **Change Matrix** to see every decoded signal classified as:

- Stable
- Variable
- Anomalous
- Missing

The matrix shows sample count, change count, first and last value, min/max, amplitude, largest step and first/last change time.

Select a row to inspect individual changes with from value, to value, delta, timestamp and source frame index.

Use the matrix filters to focus on changed, stable, anomalous or missing signals. Export the result as CSV or Excel.

## 5b. Byte Matrix (temporal)

The Byte Matrix shows, per bus/ID, the payload byte state **at the selected point of the
timeline** — drag the slider or press Play to watch bytes change over time, consistently
with the trace and plot views. Changed bytes are highlighted and the tooltip lists the
flipped bits.

Select a Byte Matrix row to see decoded signals for that bus/ID at the current replay
position. From there you can plot, watch or open a dedicated quick plot for each signal.

## 5c. Statistics

The Statistics workspace lists per-identifier figures computed from the loaded trace:
frame count, average rate, min/avg/max period, jitter and DLC range. Columns are sortable;
the search box filters by ID, message name or channel.

Without a database a 29-bit identifier shows the PGN and source address as SAE J1939 would read them,
marked with "?" because the bus may use another protocol. **Presence** says when a periodic identifier
(at least 5 frames) was silent at the start or at the end of its channel's recording for more than 1 s,
5 average periods and twice its longest gap.

Use **Compare trace...** to load a second offline trace and compare frame counts and
message rates per bus/ID. The comparison table marks IDs as added, missing, changed or
similar. If CAN databases are loaded, the app also compares decoded signal timelines and
shows sample count, last value, value delta, range and activity status per signal.

### KWP2000 documents

If the loaded CDD or ODX describes a KWP2000 ECU (services such as ReadECUIdentification 0x1A,
ReadDataByLocalIdentifier 0x21, WriteDataByLocalIdentifier 0x3B), the UDS analysis pairs and names these
services with their one-byte local identifier. The protocol is chosen from the loaded documents only; with
no KWP2000 document loaded the analysis stays UDS. Local-identifier payloads are shown as hex, not decoded.
Verified with the service list of `kwp2000-bed.cdd` and synthetic frames; no real KWP2000-over-CAN capture was
available.

## 6. Correlate DID to CAN Signals

Open **DID ↔ CAN Mapping** (navigation rail) and load one or more CDD or ODX files.

Run **Auto-correlate** after DBC files are loaded. If a trace is also loaded, trace evidence is included in the score.
When the trace contains ISO-TP UDS positive ReadDataByIdentifier responses (`0x62 DID`),
RBG CAN Insight extracts observed DID values offline and uses them as additional mapping
evidence. The compact **In trace** numeric preview does not establish ECU
source identity; its label explicitly notes this uncertainty. Raw-only fields,
conflicting DID records, unexpected extra response bytes and wide integers
without exact double representation are never shown as physical scalar values.

Each row shows:

- DID
- diagnostic parameter name
- description
- unit and range
- candidate CAN signal
- CAN message
- conservative association indicator (automatic matches capped at 50%)
- raw candidate match score (ranking evidence, not signal identity probability)
- reason
- review status

You can confirm, reject or manually choose a candidate. **Confirm** records an
explicit analyst review, not an automatic scoring outcome. The raw **Match score**
remains visible even when the association indicator is capped at 50%.
Save the reviewed map as `.rbgmap.json`, reload it later, or export it to CSV/XLSX.
For backwards compatibility, the saved `Confidence` number is the raw candidate
ranking score; `Status` records the separate review decision.

Newly saved mappings also carry versioned SHA-256 **semantic definition fingerprints**
for the DID and DBC signal. Reloading a saved mapping can only retain a Confirmed or
Rejected decision if the current ECU/DID and unambiguous CAN signal match both
fingerprints. Changes to bit placement, scales, declared value meanings, multiplexing,
fields or diagnostic engineering hierarchies force **To verify**, with a visible
**Review warning**; notes and the candidate identity are preserved for inspection.
Legacy maps without fingerprints still load, but previously reviewed associations
must be reviewed again. When multiple files define the same ECU/DID or several
DBC signals match the saved identity, ambiguous entries are not silently assigned.
Fingerprints summarize the subset of definitions the parser understands; they are
not full file hashes, signatures or proof of OEM source authenticity.

Use **Plot candidate** to send the selected mapping candidate directly to Signals and Plot.

### Compare saved mappings

Choose **Compare saved maps…** in DID-CAN Mapping, then choose the
baseline `.rbgmap.json` and the newer/current `.rbgmap.json`. The comparison
does not require any trace, DBC or CDD/ODX to be loaded; the original maps
remain untouched. The comparison first appears as an **in-app read-only preview** below the
Mapping table; expand the preview to inspect each group without Excel.
Choose **Export comparison…** to save it as **XLSX** or **CSV ZIP**.
A summary worksheet and detailed table include DID/ECU, both CAN targets and review
states, notes, match scores, definition fingerprints, change category and
explicit review flags.

One DID+ECU repeated on either side is **Ambiguous**, not automatically
paired across different variants; missing historical fingerprint fields are
**Unverifiable**, not proof that nothing changed. Added and removed mappings
are distinguished from genuine source-definition drift. A matching semantic
fingerprint covers only fields understood by the parser, not opaque OEM
sections or file authenticity. This is a comparison aid, not independent
confirmation of DID/CAN identity.

### Compare DBC definitions

Open the **DBC Manager** and choose **Compare DBCs…**. Select first the
baseline DBC and then the updated DBC. A read-only, expandable table
compares messages by exact arbitration ID **and 11-/29-bit format**, then
signal names within the same frame. It distinguishes added, removed,
changed and unchanged definitions; renamed or moved signals are not
silently paired across different CAN IDs. Review fields cover DLC,
transmitter, cycle, bit placement, signedness, endianess, value type,
scale, unit, range, multiplexing, `VAL_` value meanings, attributes
and source comments. Decoding-related differences are separated from
metadata-only differences.

The **Export DBC diff…** action writes a multi-sheet XLSX or UTF-8 CSV
ZIP: summary, all definition differences with before/after values, and
parser warning lines. Neither input file is modified, and the
comparison does not replace the loaded decoder database.

Select one difference and use **Inspect baseline** or **Inspect current**
to open its exact message and signal in the active DBC Manager. Navigation
works only if the selected version is already loaded from the same full
source path and its parsed definitions still match the comparison snapshot.
A same-named database from another folder, wrong CAN format, ambiguous
signal, unloaded version, or modified source snapshot is explicitly
rejected. The action clears stale DBC search filters and immediately
opens the selected definition. A trace is still required for recorded
on-bus evidence. A matching
parsed definition does **not** prove unsupported vendor-specific
statements or other opaque data are identical. The comparison does not
establish compatibility with every OEM or Vector database, or every display
size and scaling setting.

### Compare CDD, ODX and PDX definition versions

In **UDS Analysis → Diagnostic Catalog**, choose **Compare CDD / ODX…**.
Select the baseline description, then the current description. The operation
does **not** replace currently loaded catalogs, and no trace or ECU connection
is required. An expandable, read-only table shows affected DID/ECU identifiers,
fields, Engineering PAR and nested Sub-PAR paths, DTC snapshot/extended fields,
routine input/output definitions, services, access prerequisites, variants
and transport profiles. **Changes only** hides unchanged definitions in the
preview; the full report still includes them. You can also independently
filter by ECU/variant, definition type (e.g. Engineering PAR, DTC, routine)
and multi-word search across paths, changed fields and before/after values.
The visible/total counter reflects preview filtering only; export retains
all source rows.

**Inspect baseline** and **Inspect current** (after selecting a row in the
comparison preview) open the exact already-loaded DID, DTC, routine or nested
field/Engineering PAR in the Catalog Explorer. The selected CDD/ODX/PDX
version must have been **loaded independently** into the active workspace.
The source path, ECU and identifier must resolve to exactly one definition;
a missing or ambiguous child is not silently replaced by another PAR.
An absent version, removed field or unsupported service/variant target
produces an explanatory status message without changing the inspector.

From the selected Catalog Explorer **DID**, use **Correlate DID ↔ CAN**
to focus only that DID's original source and ECU in Mapping. **Inspect selected
DID** in Mapping returns to exactly this source's definition; it does not select
the first same-number DID from another ECU. The mapping search field or
review-status filter can be changed to leave exact-source focus and return
to normal multi-catalog search. A numeric DID shared by different ECUs or
variants is never enough by itself to claim a matching CAN association.

**Recorded DID evidence** in Catalog Explorer focuses all recorded positive
UDS response samples for the selected DID, including any different endpoint
groups, without silently treating one as proof of catalog ECU identity.
The DID samples view offers **Source frame** (the last complete positive
reply frame for the selected sample group) and **Clear DID filter**.
No result means no complete positive sample was recovered in the loaded trace,
not that the ECU lacks that diagnostic identifier. Trace and catalog sources
are untouched.

**Export comparison…** saves an Excel workbook or UTF-8 CSV ZIP containing
a summary, detailed before/after definitions, and known extraction/definition
issues. The exporter stages the result before moving it into place so a failed
write cannot truncate an existing report.

Interpret the comparison conservatively: a DID or DTC marked **Changed** may
be affected by a nested field even when its scalar attributes are identical.
Repeated DID+ECU or routine identities across source variants are **Ambiguous**;
all their children remain unpaired rather than being matched arbitrarily.
PAR hierarchy paths may encode positional ordinal indices, so reordering
can require manual investigation. Source-declared bit positions in unresolved
Engineering PARs are **not** evidence of verified response-record offsets,
and unchanged parsed data does not certify opaque OEM sections or actual
ECU behavior.

Compatibility with representative OEM files and independent diagnostic tools
is not established by the comparison alone; review exported results before
relying on them.

### Engineering Parameters and Sub-PARs

> Availability depends on the version you are running. Validate interpretation
> against representative CDD/ODX files before relying on the results.

With one or more CDD/ODX/PDX descriptions loaded, open the **Diagnostic Catalog** tab under UDS Analysis. Use the **ECU/variant selector** beside catalog search to focus one ECU; **PARs XLSX** and full diagnostic definitions XLSX follow both the ECU selector and current search. The selected-DID export remains scoped to the selected definition. The compact **Fields/PARs** count shows how many field definitions and source-backed engineering parameter nodes the application recovered for a DID. The right inspector separates **Declared fields** (physical decoding evidence) from **Engineering PARs** (source-backed nested definitions); select a PAR row to inspect its source ID, explicitly declared PAR code, origin, type, path, description and unresolved reference status.

- **PARs XLSX:** export all Engineering PARs and nested Sub-PARs, their extraction coverage, and source-declared raw value meanings, matching the current catalog search and ECU selector; no CAN trace is required.
- **Export definitions XLSX:** export all diagnostic worksheets plus Engineering Parameters, PAR Extraction Coverage and Engineering PAR Values.
- **Export DID XLSX:** from the selected DID detail, export that DID only, its nested field/engineering definitions and extraction coverage; ECU, source file, DID and display name isolate equal numeric IDs.

The Engineering PARs inspector includes a **PAR meanings** table for the selected node. It shows raw lower/upper bounds and source descriptions, including declared ranges and missing limits. Source data comes from ODX `TEXTTABLE` and CANdela CDD `TEXTTBL/TEXTMAP`, when the datatype is linked to that PAR. For CDD the source English `TUV` text is preferred, falling back to another declared language. A missing text label is retained as an incomplete definition rather than silently discarded. The catalog and exports can be searched by meaning (e.g., `Reserved`) without dropping the other definitions of the matched DID.

The **Engineering Parameters** sheet includes source, ECU, DID, top-level PAR and its description, each sub-PAR, parameter ID, original names and descriptions, level, parent/path, data type, type reference, declared bit length, unit and every originating read/write service. The original CDD/ODX source byte, bit and bit-offset declarations are shown in separate columns marked **unverified**: they are not automatically UDS payload-relative positions. Every nested node receives its own row; equal names in different branches remain distinct. For write-only ODX DIDs (service `0x2E`), Engineering PARs are read from the actual write-request payload; protocol header constants are excluded.

For dynamic ODX arrays and end-of-PDU structures, the tool exports each **template** Sub-PAR once. Its number of runtime occurrences and bit positions remain unverified. The coverage worksheet separately counts **unresolved references**, **variable-length definitions**, and missing source descriptions/PAR codes.

**PAR Extraction Coverage** also counts source value meanings and flags unverifiable boundaries, contradictory ranges, unsupported wide/decimal codes or missing text as partial. Exact numeric lookup is restricted to unambiguous, representable values; a contradictory exact code overlapping a differently labelled range is not decoded. CDD fields with source-backed coded length/meaning but no verified record-relative bit offset remain raw-only.

**PAR Extraction Coverage** is essential before interpreting a workbook as complete: **SOURCE EXTRACTED** means only that the available structures were read, not that the OEM definition has been independently verified. If multiple services describe the same DID differently, **PARTIAL** warns about preserved parallel engineering structures and can disable unsafe automatic physical decoding. If identical Read/Write structures are deduplicated, both source services remain listed. **PARTIAL**, **FALLBACK** and **NO PAR TREE** require source review. Unresolved variant-sensitive ODX references remain marked rather than guessed. Never use raw-only descriptions as validated payload bit offsets or physical conversion rules.

Very large exports are automatically split into consecutively named Excel worksheets at the Excel row limit. This preserves the original row order and repeats headings on every part; large-file opening and OEM compatibility still need local Windows tests.

More information: [Engineering Parameters export engineering checkpoint](ENGINEERING_PARAMETERS_EXPORT_2026-11-05.md).

### Export for AI

On the dashboard (or from the **Next steps** card), **Export for AI…** (enabled once a trace is loaded) writes one Markdown (`.md`) file, by default `<trace-name>-ai-context.md`. The document describes the loaded recording already interpreted with the loaded DBC files: sources (file names only, never full paths), DBC messages and nodes, per-ID bus statistics (period, jitter, payload changes, unknown IDs, estimated bus load), per-signal statistics with value-table meanings and out-of-range warnings, timing gaps and error frames, and a sampled timeline of signal value changes plus a short raw frame excerpt. Attach it to an AI chat to ask questions about the recording.

All times are seconds from the first frame. Statistics cover every frame; the timeline and the raw excerpt are evenly sampled, and a "Truncation notes" section states everything that was limited. Counter, checksum and UDS analysis are not part of this document.

**Privacy:** the file contains decoded data from your trace (signal names, values, identifiers). The application stays offline and never sends it anywhere, but review the file before sharing it with an external AI service.

## 7. Presets and Reports

### Offline investigation views

The UDS Analysis workspace also provides four read-only investigation views:

- **Findings** combines diagnostic, transport, DTC, routine, timing, signal-range and catalog
  irregularities. Double-click a finding with source evidence to open the corresponding Trace frame.
- **Sequence** reconstructs the recorded order of session, security, fault-memory, routine, data,
  communication and transfer operations. It describes observed traffic; it does not replay it.
- **ECU snapshot** lists identification values reconstructed from recorded DID responses, including
  standard identification DIDs and catalog parameters whose names indicate hardware, software,
  calibration, variant, supplier or serial information.
- **Catalog coverage** compares observed services, DIDs, DTCs and routines with loaded CDD/ODX
  definitions. Unresolved identifiers remain explicit.

Use **Save preset** and **Load preset** to preserve the active workspace, replay speeds,
plot window and watch list.

Use **Export report** to create a ZIP analysis package with:

- `summary.md`
- `report.html`
- `statistics.csv`
- `top-movers.csv`
- `dbc-coverage.csv`
- `unmatched-ids.csv`
- `watch-list.csv`
- `mapping.csv`
- `diagnostic-analysis.json` — structured UDS evidence and source-frame references
- `offline-findings.csv`
- `diagnostic-sequence.csv`
- `ecu-snapshot.csv`
- `diagnostic-catalog-coverage.csv`
- `uds-transactions.csv`
- `did-samples.csv`
- `fault-memory.csv`
- `routine-analysis.csv`
- `uds-can-correlation.csv` — metrics, verdict and explanation
- `diagnostic-report.pdf` — portable read-only diagnostic summary
- `rule-bookmarks.csv`
- `compare-trace.csv` when a comparison has been run
- `compare-signals.csv` when a decoded signal comparison has been run

### Projects and notes

- **Save project…** and **Open project…** on the Dashboard store the loaded trace, DBC, ARXML and
  CDD/ODX files, the filters and the notes as one project. Paths are stored relative to the project
  file and each file's SHA-256 is recorded. **Open project** checks the files and lists in plain
  language anything that changed or is missing before it loads.
- Analyst notes are exported from the **Notes…** window as CSV or Markdown.

### Project changes in the title bar

The window title ends with ` *` while the open project holds changes that were not saved (for example after applying event settings). Saving, opening or replacing the project clears the marker.

### Export formats

- **Trace → Export visible…** writes the currently filtered rows as ASC, CSV, TRC, BLF or MF4.
  MF4 frames that the format cannot represent are counted and reported, not silently dropped.
  MF4 output was checked by re-importing it with this application only, not in other MDF4 tools.
- **DID-CAN Mapping → Export ODX…** writes the loaded CDD/ODX definitions as an ODX 2.2 file. The
  file is checked for structure only; it is validated in our tests against a public community ODX 2.2 schema but **not** against the official (licensed) ASAM schema, so
  verify it with your diagnostic toolchain before use.

## 8. Command line (`rbgcan`)

`rbgcan` is a console program built from `tools/RbgCanInsight.Cli`. It reads the same trace formats
as the application and works offline. Exit codes: `0` success, `1` error (message only), `2` usage
error. Run `rbgcan --help` for the usage text:

```text
Usage: rbgcan <command> [arguments]
  --version | -V | version                   print the product version and exit 0
  convert <in> <out> [--assume-esi-active]   convert traces; the option explicitly writes unknown BLF ESI as Error Active
  info <trace> [--dbc a.dbc ...]             frame counts per channel, id count, time range, DBC coverage
  merge <out> <in1> <in2> ... [--assume-esi-active] time-merge traces (channels are offset per input)
  cut <in> <out> --from <sec> --to <sec> [--assume-esi-active] keep frames with from <= t < to
  shift <in> <out> --seconds <x> [--assume-esi-active] shift all timestamps; result must stay >= 0
  export-signals <trace> <dbc> <out.csv> [--signals A,B]   decoded physical values as CSV
  report j1939 <trace> <out.csv>             J1939 transport (BAM/RTS-CTS) reassembly, DM1/DM2 and address claims
  report xcp <trace> <out.csv> [--cmd-id <hex> --res-id <hex> [--protocol xcp|ccp] [--daq-ids <hex,hex>] [--channel <n>] [--extended true] [--timeout-ms <n>]] [--a2l <file.a2l>]
                                             XCP-on-CAN / CCP decoding; without ids the pair is auto-detected from CONNECT handshakes (heuristic)
  report obd <trace> <out.csv>               OBD-II requests and decoded responses
  report lin <trace> <out.csv> [--ldf f.ldf] LIN frames with PID/checksum verification (BLF input; optional LDF frame names)
  report flexray <trace> <out.csv>           FlexRay slot/cycle matrix with inferred missing slots and recorded errors (BLF input)
  report canxl <trace> <out.csv>             CAN XL frame list (candump -L logs and SocketCAN pcap/pcapng captures)
  report candidates <trace> <out.csv>        counter and checksum candidates per identifier
  report busload <trace> <out.csv> --kbps <n> [--data-kbps <n>]   bus load per channel and second (upper estimate)
  report suggest-dbc <trace> <out.csv> <dbc1> [dbc2 ...]          rank DBC files by how well they fit the trace
  report e2e <trace> <out.csv> --id <hex> [--channel <n>] --profile p1|p2|p4|p5|p6|p7|p11 --data-id <hex> [--cycle-ms <n>] [--header-byte <n>]
                                             AUTOSAR E2E check; prints one verdict line, exit 1 when problems are found
  report signal-stats <trace> <dbc> <out.csv> --signal Message.Signal   statistics, histogram, spectrum of one signal
  check-dbc <dbc> [--out report.csv] [--fail-on error|warning|review]   DBC consistency check (DBC-0xx rules); exit 1 when a finding at or above the level exists (default error)
  check-cdd <cdd|odx|pdx> [--out report.csv] [--fail-on error|warning|review]   catalog consistency check (CAT-0xx rules), same exit codes
  diag-check <trace> --catalog <cdd|odx|pdx> [--catalog ...] [--csv report.csv] [--fail-on error|warning|review] [--j1939-uds-pgns auto|none|<hex,...>]   check the UDS traffic against the CDD/ODX specification (SPC-0xx rules); exit 1 when a finding at or above the level exists (default warning)
  compare <a> <b> [--out report.csv]         compare two DBCs or two CDD/ODX/PDX descriptions (same kind); exit 1 when they differ
  export-odx <cdd|odx|pdx> <out.odx> [--ecu <name>]   write the catalog as ODX 2.2 and structurally validate it; exit 1 on problems
  import-vector <in> [--out project.rbgproj] [--report summary.json]   non-destructively import Vector snapshot/XVP/sysvar/CFG folder metadata
  report timing <trace> <out.csv> [--p2-ms <n>] [--p2star-ms <n>] [--s3-ms <n>] [--nbs-ms <n>] [--ncr-ms <n>]   UDS/ISO-TP timing findings (P2, P2*, NRC 0x78, S3, N_Bs, N_Cr, STmin); exit 1 on errors
  report faults <trace> <out.csv> [--catalog <cdd|odx>]...  per-ECU fault memory table with status bits and decoded snapshot / extended data (DTC text and layouts from the catalogs)
  fault-check <trace> <report.csv> <out|->  --dbc a.dbc [--dbc ...] [--catalog c.cdd ...] [--offset-ms <n>]   check the fault reactions of a fault test report (CSV)
                                             against the recording; exit 1 when a verdict differs or the recording shows a failure
  report html|pdf <trace> <out> [--dbc a.dbc ...] [--catalog c.odx ...] [--project p.rbgproj] [--redact] [--stamp <text>] [--max-rows <n>] [--title <text>]
                                             self-contained diagnostic report (summary, ECU identity, conversations, DTC stories, events, conformance, transfers, security, annotations); --redact masks VIN, serial numbers, paths and authors; no timestamp unless --stamp is given, so repeated runs are byte-identical
  conversations|events|dtc-story|conformance|identity <trace> <out|-> [--dbc a.dbc ...] [--catalog c.odx ...] [--project p.rbgproj] [--j1939-uds-pgns auto|none|<hex,...>] [--assert "<expr>" ...]
                                             decoded diagnostic tables; "-" writes the table to stdout (the summary line then goes to stderr); dtc-story takes --steps,
                                             conformance takes --fail-on error|warning|review and --xlsx <file.xlsx> (Summary, Findings and Rules sheets; --redact masks VINs and paths), identity takes --redact;
                                             --assert is a pass/fail check such as "events.count(BusState) == 0 && conversations.problems <= 2" (exit 1 when false)
  query <trace> "<expr>" [<out|->] [--frames] [--dbc ...] [--catalog ...] [--project p] [--j1939-uds-pgns auto|none|<hex,...>] [--assert "<expr>" ...]
                                             diagnostic query, e.g. "svc=22 did=F190|F18C", "nrc=31|78 OR dur>50ms", "dtc=P0420 -ecu=0x7E1", "text~\"vin\"";
                                             terms: svc sub did rid nrc dtc ecu kind dur t cert proto text; catalog names work (did=EngineSpeed); prints the matching
                                             conversations (or with --frames the frame numbers); exit 2 with position and suggestions when the query is invalid
  batch <script.rbgbatch.json> [--var name=value ...] [--summary <out.json|->] [--continue-on-error]
                                             run the steps of a JSON script ({"vars":{..},"steps":[{"command":"report","args":["busload","${trace}","out.csv","--kbps","500"]}]});
                                             ${name} substitution, stop on the first failing step unless continueOnError, "parallel":true steps run together up to --threads
Global options (any position): --format csv|json|jsonl   table files and "-" output (json: {"schema","headers","rows"}; jsonl: one object per row) and the result envelope of summary lines
                               --quiet   suppress summary lines on stdout (errors stay on stderr)
                               --threads <n>   concurrent steps for batch (default 1)
Exit codes: 0 ok, 1 findings or errors, 2 usage. Report commands print a single summary line on stdout.
```

Notes:

- `convert` writes only `.asc`, `.csv`, `.blf` and `.trc`; the output format is chosen by the
  extension of `<out>`. MF4 output is available in the application (Trace tools, Export visible).
- `info --dbc` (repeatable) reports the share of frames and of identifiers each DBC covers.
- `merge` keeps the input files unchanged and offsets channels per input so they do not collide.
- `export-signals` writes the columns `time_s,channel,message,signal,raw,physical,unit`.
  `--signals` takes a comma-separated list of signal names; without it, every decoded signal is written.

Examples:

```text
rbgcan info drive.blf --dbc powertrain.dbc
rbgcan convert drive.mf4 drive.asc
rbgcan merge combined.asc part1.blf part2.blf
rbgcan cut drive.blf window.blf --from 10 --to 25
rbgcan shift drive.asc shifted.asc --seconds 3.5
rbgcan export-signals drive.blf powertrain.dbc speed.csv --signals EngSpeed,VehicleSpeed
```

CI-oriented commands: `check-dbc` and `check-cdd` print one `PASS`/`FAIL` line and exit `0` when no finding
reaches the `--fail-on` level (default `error`), `1` otherwise, `2` for usage errors. `compare` exits `0`
when the two files are identical at the parsed-definition level and `1` when they differ (the CSV lists
only the differing rows; mixing a DBC with a CDD/ODX is a usage error). `export-odx` needs `--ecu` when
the file holds several ECU variants and exits `1` when its structural self-check (not an XSD validation)
reports problems. `report timing` exits `1` only for error-severity findings.

More report commands may be added in later releases. Check `rbgcan --help` for the commands in the
version you have installed.

## 9. Troubleshooting

**The trace shows no frames.**

- Check that the file extension is one of the supported formats and that the recording is complete.
- Open **Show or hide CAN trace import quality** on the Trace page. It lists the accepted channels
  and the rejected or skipped records. Some files contain only records the importer rejects (for example identifiers out of range),
so they import zero frames.
- Clear the search box with **Esc** and set **View** back to *All frames*. A text filter, *Latest per
  ID* or *Changes only* can make the list look empty.

**The DBC matches nothing (or only a few frames).**

- Open the DBC Manager and read the hint in the *Unmatched trace IDs* panel. A hint of "same J1939
  PGN" means you should enable **Match by J1939 PGN** for that database. "Excluded by channel
  assignment" means you should change its **Bus assignment**.
- Check the identifier format. 11-bit and 29-bit identifiers are different messages even when the
  numbers look alike.
- A ⚠ badge on a DBC means the parser skipped something; hover over the badge to read what.
- If no hint explains it, the database may be for another network. **Suggest best DBC…** shows which
  loaded database explains the trace best.

**A tool window says nothing was found.**

An empty result is not proof that the traffic is absent. Each tool needs specific evidence:

- **J1939 messages** needs multi-packet traffic (BAM or RTS/CTS) or DM1/DM2 frames.
- **OBD-II** needs diagnostic request and response frames in the trace.
- **Counters & checksums** needs identifiers whose payload changes over time. Detection covers
  Intel bit order and one-byte checksums only.
- **E2E check** needs the CAN ID to be in the trace, and the Data ID, CRC byte index and counter
  bit to match your configuration. Use **Apply detected settings** after a check, then compare.
- **Bus load timeline** needs frames on the channel and a bitrate typed for that channel in Statistics.
- **Signal analysis** and **Charts** need recorded samples for the selected signal.
- **Derived signals** are blank before the first sample of each input, and show an error position
  when the formula is incomplete or refers to a name that does not exist.

### Known limitations

- The layouts of J1939 DM14-DM16 and DM24-DM26, the SPN / FMI byte order of a format 0x02 DTC in ReadDTCInformation, WWH-OBD class and severity bits, ResponseOnEvent eventWindowTime values other than the three listed, and the PCAN TRC ER / EC row formats come from public descriptions and are checked only for internal consistency. Treat them as unverified until confirmed against a trace or the standard you license.
- J1939 UDS recognition looks at payload shape only; a single 8-byte frame is never guessed to be UDS.
- The CDD piecewise / interpolation dialects that are read are a closed list; anything else is kept raw with an issue naming the attribute.
- The HTML report written into the analysis ZIP as `report.html` is still produced by the older summary writer; the structured `diagnostic-report.html` comes from the shared report model.
- The FlaUI GUI tests and the packaging scripts were not run in the Linux environment this version was prepared in.

## Data Safety

RBG CAN Insight only reads offline files selected by the user. It does not connect to a vehicle,
configure hardware, transmit CAN frames or send diagnostic requests. In particular, the Fault
Memory and Routines views analyze recorded clear/start/stop/result traffic; they cannot perform
those operations.

## Portable Use

The portable release keeps the executable alone in the root folder:

```text
RBG-CAN-Insight_<version>_Portable/
├── RbgCanInsight.exe      ← launch this
├── README.txt
├── config/                recent files and user settings
├── logs/                  application logs (one file per day)
├── docs/                  this guide
└── runtime/               support files
```

Settings live in `config/` next to the executable, so the folder can be copied to another
Windows PC with preferences intact. If the folder is not writable (e.g. under Program
Files), the app falls back to `%LOCALAPPDATA%\RbgCanInsight`.

Build it with `pwsh tools/make-portable.ps1`.



