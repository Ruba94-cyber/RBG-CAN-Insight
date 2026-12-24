# RBG CAN Insight 6.3.0

## Correction

- **False ISO-TP conformance findings are gone.** Cyclic signal frames whose first bytes now and then resemble a diagnostic request were judged as transport frames; the bundled demo alone showed more than 1,000 such findings. Only identifiers whose frames mostly have the transport shape are judged now. Findings on diagnostic identifiers (0x700-0x7FF, 0x18DAxxxx) do not change.

## Italian interface

- The interactive guide (12 chapters), the status messages, the computed summaries, the events, the findings, the next steps, the choices of the drop-down lists and the windows opened from the Trace tools are now in Italian too.
- Still in English: the exported reports, some rare detailed messages, and names that come from your files (signals, DTC, DID, notes), which are never changed.

## Interface

- **Trace:** the frame table keeps at least two fifths of the page; frame numbers and 29-bit identifiers are fully visible; the density text no longer mixes with the bars.
- **UDS and Events:** the open view is highlighted; the search boxes have their own space and are no longer squeezed in narrow windows.
- **Events:** the details of a selected event are readable in the dark theme.
- **Next steps:** the card folds up when you move to another page, so it does not cover the content.
- **Times** of the fault timeline and of the routine steps are in seconds, like everywhere else.
- Drop-down lists of catalogs, recordings and channels no longer go blank after a file is loaded.
- Dashboard: the third button of the DBC card is no longer cut off. Signals: the hint of an empty plot is centred.

## Limits

- As in 6.2.0, the path from the CANalyzer suite to DITM was tested with a synthetic run, not with a recording from a vehicle or test bench.
