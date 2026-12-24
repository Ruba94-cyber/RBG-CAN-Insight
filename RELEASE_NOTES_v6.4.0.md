# RBG CAN Insight 6.4.0

## New

- **J1939 faults are in the DTC history:** **DTC stories**, the diagnostic report and the export for AI now include DM1, DM2, DM4, DM12 and DM23 codes and their clears, together with UDS and OBD-II. DM3 never clears a code that is still active, a code still listed after DM11 is shown as back, and with several loggers or CAN channels each has its own ECUs. Before, a truck recording with only J1939 faults showed no DTC story. A J1939 code shows the failure mode named by SAE J1939-73.
- **KWP2000 fault codes** are in the DTC history too, marked KWP2000: services 0x18, 0x13, 0x17 and the clear 0x14, when a loaded CDD or ODX describes a KWP2000 ECU. The status byte is shown as recorded and not interpreted. Lists of supported codes (0x18 mode 1 or 3) are not faults, and a single status query (0x17) only updates a code already listed.
- **Who sends what without a database:** **Statistics** shows for 29-bit identifiers the PGN and source address as J1939 would read them (marked with "?"), and a new **Presence** column says when a periodic identifier stopped or started during the recording.
- **Italian DTC report:** with the interface in Italian the DTC report and the J1939 failure modes are in Italian, with the official name next to the translation.
- **What changed around a fault:** in **DTC stories**, **Signals around first report** lists the signals that changed within 5 s; **Signals around** does the same for a diagnostic conversation.
- **DTC report for a colleague:** **Export DTC report…** saves the DTC history, the signals around each first report and the DTC requests as HTML or PDF.
- **UDS answers in plain words:** a negative response is explained, and "response pending" replies are counted with the time until the final answer.

- **Compare two bench reports:** in **Fault reaction check** the button **Compare with earlier report…** opens the report of an earlier run, for example with the previous ECU software. Every test shows what it was then, the difference in milliseconds and whether it got worse, slower, faster or was fixed. Tests that were not run this time are named. When the time limit of a test changed, it says **Limit changed** instead of worse or better. The Excel and CSV export contains the same columns.

- **Independent of other tools:** the button that saves the result of the check is now called **Save check result…**, and the user guide describes the format of the fault test report, so any test bench can write one. **Save example report…** gives a file to start from. The saved result file has not changed.

## Corrections

- **DTC stories** and **Flash and security**: the first row is selected on arrival, but its detail stayed empty and **Open frame** disabled until another row was picked.
- The window of nearby signal changes is in Italian.

- Names with accents in fault test reports (requirement, signal) are read correctly, whether the file is ANSI or UTF-8.
- Fault reaction check: the kind of fault is in Italian too, the buttons no longer touch when they wrap, and the column titles are readable in Italian.

## Limits

- The new DTC functions were tested with synthetic recordings, not with a recording from a vehicle.
- UDS code names, DTC status bit names and texts from your files stay in English. The full diagnostic report stays in English.
- KWP2000 was tested with synthetic frames only. In a PDF, letters outside Western European alphabets print as "?".

- The comparison was tested with synthetic reports, not with a campaign on a vehicle or test bench.
