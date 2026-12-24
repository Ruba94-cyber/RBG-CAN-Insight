# RBG CAN Insight 6.4.0

## New

- **Compare two bench reports:** in **Fault reaction check** the button **Compare with earlier report…** opens the report of an earlier run, for example with the previous ECU software. Every test shows what it was then, the difference in milliseconds and whether it got worse, slower, faster or was fixed. Tests that were not run this time are named. The Excel and CSV export contains the same columns.

- **Independent of other tools:** the button that saves the result of the check is now called **Save check result…**, and the user guide describes the format of the fault test report, so any test bench can write one. **Save example report…** gives a file to start from. The saved result file has not changed.

## Corrections

- Names with accents in fault test reports (requirement, signal) are read correctly, whether the file is ANSI or UTF-8.
- Fault reaction check: the kind of fault is in Italian too, the buttons no longer touch when they wrap, and the column titles are readable in Italian.

## Limits

- The comparison was tested with synthetic reports, not with a campaign on a vehicle or test bench.
