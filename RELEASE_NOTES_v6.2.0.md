# RBG CAN Insight 6.2.0

## Recordings

- ASC files with `base dec` and with `timestamps relative` are read correctly. **6.1.0 and earlier misread identifiers, data or times of such files; open them again.**

## Italian interface

- The interface is available in Italian: **Language**, below Theme at the upper left, active at the next start. Menus, windows, tables, buttons and the main summaries are translated.
- Still in English: the 12-chapter guide, the reports, several computed status messages and some values inside tables.

## Fault reaction check and DITM

- **Save for DITM** writes `RBG_Report_..._CANInsight.csv` beside the test report: one line per test with the result of the check, the reaction time and the recording. DITM 7.12 adds it to the imported test; the verdict of the test bench is never changed.

## Interface

- Toolbars no longer cut off buttons in narrow windows; repeated buttons were removed.

## Limits

- The path from the CANalyzer suite to DITM was tested with a synthetic run, not with a recording from a vehicle or test bench.
