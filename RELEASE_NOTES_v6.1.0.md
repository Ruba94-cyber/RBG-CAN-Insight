# RBG CAN Insight 6.1.0

## Fault reaction check

- New **Fault reaction check** window (Dashboard and UDS page): opens the test report of the RBG CANalyzer Suite 1.0.0-rc.5 or later and measures every fault reaction again from the recorded frames: signal value, DTC, J1939 DM1 and missing message, with the recovery when the test asks for it.
- The verdict of the test bench is compared with the verdict of the recording. When the evidence is not sufficient the row says so and gives the reason; it is never counted as passed or failed.
- Double-click opens the frame of the reaction in the Trace view. The table is exported as Excel or CSV.
- CLI: `rbgcan fault-check <trace> <report.csv> <out|-> --dbc a.dbc [--catalog c.cdd]`.

## Opening files

- Files named on the command line of `RbgCanInsight.exe` are opened at start: recording, DBC/ARXML, CDD/ODX/PDX and fault test report.
- CDD, ODX and PDX files can now be dropped on the main window.

## Limits

- The check was tested with synthetic runs of the suite's code. It has not been validated with a recording from a vehicle or test bench.
