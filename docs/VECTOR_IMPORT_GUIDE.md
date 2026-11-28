# Vector Configuration Import Guide (RBG CAN Insight 5.3.0)

`RBG CAN Insight` is an **offline-only** CAN/UDS analysis studio. It does not connect to live vehicle interfaces or transmit frames, and its Vector importer is **non-destructive**: source files are never modified.

---

## 1. What can be imported

| File type | Import status | What RBG CAN Insight recovers |
| --- | --- | --- |
| `.vector-snapshot.json` | **Ready / Full** | Channel mapping, database paths, diagnostic descriptions, signal watch items, and visualization metadata prepared by an external snapshot. |
| `.xvp` (Vector Panel Designer XML) | **Ready / Partial** | Bound symbol names, `SymbolConfiguration` fields, `AlarmGeneralSettings` min/max axis bounds (mapped to `NativeAxisSetting`), and automatic **DBC signal cross-matching** against loaded databases. |
| `.vsysvar` (Vector System Variables XML) | **Ready / Partial** | System variable namespaces, types, start values, and `<valuetable>` enum entries. |
| `.cfg` (Vector binary configuration) | **Unsupported (explicitly reported)** | Proprietary binary `.cfg` files are identified safely without reading raw internals and reported as `Unsupported` in the summary dialog. |

---

## 2. How to import Vector files

You can start an import in two ways:
1. **Dashboard button:** Open the **Dashboard** workspace and click **`Import Vector…`** (`dashboard.importVector`).
2. **Drag & Drop:** Drag one or more `.xvp`, `.vsysvar`, `.vector-snapshot.json`, or `.cfg` files directly onto the `RBG CAN Insight` window.

*(Tip: load your `.dbc` / `.arxml` databases first so `.xvp` panel signals are automatically cross-matched against exact DBC signals.)*

---

## 3. Filtering, selecting, exporting `.rbgconfig`, and activating in the workspace

Inside the **Vector Configuration Import** summary dialog:
1. **Filter & Search:**
   - Use **Status filter** (`All`, `Ready`, `Partial`, `Unsupported`) to focus on actionable items.
   - Use the **Search** box to filter by panel, variable, signal, or file name.
2. **Selective Import:**
   - Toggle the **`Use`** checkbox on individual rows to choose exactly which items to import.
3. **Export reusable visualization config (`.rbgconfig`):**
   - Click **`Save visualization (.rbgconfig)…`** to export the selected signals, DBC bindings, and XVP alarm axis limits into a native `.rbgconfig` file that can be reloaded on any future trace.
4. **Apply to Workspace:**
   - Click **`Apply selected`** to import the chosen items into the active `RBG CAN Insight` session:
     - Matched XVP/DBC signals are automatically added to the **Signal Watch / Plot** list and can be inspected immediately in **Signals & Plot** or **Trace**.
     - Partial or unsupported entries remain transparently documented in the import report so nothing is silently dropped or guessed.
