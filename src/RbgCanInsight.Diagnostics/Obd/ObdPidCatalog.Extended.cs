namespace RbgCanInsight.Diagnostics.Obd;

// Extended mode 01 / 02 PID table (SAE J1979 / ISO 15031-5 public PID formulas), mode 05 test ids and
// mode 08 test ids. Table-driven; an unknown PID or a PID whose layout is not listed here stays raw.
public static partial class ObdPidCatalog
{
    private static readonly Dictionary<byte, ObdPidDefinition> O2TestResults = new()
    {
        [0x00] = new(0x00, "Supported mode 05 test IDs [01-20]", 4, "", "bit-encoded", ObdValueKind.SupportedPids),
        [0x01] = new(0x01, "Rich-to-lean sensor threshold voltage", 1, "V", "A*0.005", ObdValueKind.Numeric, d => d[0] * 0.005),
        [0x02] = new(0x02, "Lean-to-rich sensor threshold voltage", 1, "V", "A*0.005", ObdValueKind.Numeric, d => d[0] * 0.005),
        [0x03] = new(0x03, "Low sensor voltage for switch time calculation", 1, "V", "A*0.005", ObdValueKind.Numeric, d => d[0] * 0.005),
        [0x04] = new(0x04, "High sensor voltage for switch time calculation", 1, "V", "A*0.005", ObdValueKind.Numeric, d => d[0] * 0.005),
        [0x05] = new(0x05, "Rich-to-lean sensor switch time", 1, "s", "A*0.04", ObdValueKind.Numeric, d => d[0] * 0.04),
        [0x06] = new(0x06, "Lean-to-rich sensor switch time", 1, "s", "A*0.04", ObdValueKind.Numeric, d => d[0] * 0.04),
        [0x07] = new(0x07, "Minimum sensor voltage for test cycle", 1, "V", "A*0.005", ObdValueKind.Numeric, d => d[0] * 0.005),
        [0x08] = new(0x08, "Maximum sensor voltage for test cycle", 1, "V", "A*0.005", ObdValueKind.Numeric, d => d[0] * 0.005),
        [0x09] = new(0x09, "Time between sensor transitions", 1, "s", "A*0.04", ObdValueKind.Numeric, d => d[0] * 0.04),
    };

    private static readonly Dictionary<byte, ObdPidDefinition> ControlOfSystem = new()
    {
        [0x00] = new(0x00, "Supported mode 08 test IDs [01-20]", 4, "", "bit-encoded", ObdValueKind.SupportedPids),
        [0x01] = new(0x01, "Evaporative system leak test control", 0, "", "manufacturer / J1979 defined bytes",
            ObdValueKind.Composite, null, d => Convert.ToHexString(d)),
    };

    private static readonly string[] ObdStandards = BuildStandards();

    private static string[] BuildStandards()
    {
        var a = new string[0x22];
        a[1] = "OBD-II (CARB)"; a[2] = "OBD (EPA)"; a[3] = "OBD and OBD-II"; a[4] = "OBD-I";
        a[5] = "not OBD compliant"; a[6] = "EOBD (Europe)"; a[7] = "EOBD and OBD-II"; a[8] = "EOBD and OBD";
        a[9] = "EOBD, OBD and OBD-II"; a[10] = "JOBD (Japan)"; a[11] = "JOBD and OBD-II";
        a[12] = "JOBD and EOBD"; a[13] = "JOBD, EOBD and OBD-II"; a[17] = "Engine Manufacturer Diagnostics (EMD)";
        a[18] = "EMD+"; a[19] = "Heavy Duty OBD Child/Partial (HD OBD-C)"; a[20] = "Heavy Duty OBD (HD OBD)";
        a[21] = "World Wide Harmonized OBD (WWH OBD)"; a[23] = "Heavy Duty EOBD Euro I (HD EOBD-I)";
        a[24] = "HD EOBD-I with NOx control"; a[25] = "HD EOBD-II"; a[26] = "HD EOBD-II with NOx control";
        a[28] = "OBD Brazil 1 (OBDBr-1)"; a[29] = "OBD Brazil 2 (OBDBr-2)"; a[30] = "Korean OBD (KOBD)";
        a[31] = "India OBD I (IOBD I)"; a[32] = "India OBD II (IOBD II)"; a[33] = "HD EOBD-IV";
        return a;
    }

    private static readonly string[] FuelTypes =
    [
        "not available", "gasoline", "methanol", "ethanol", "diesel", "LPG", "CNG", "propane", "battery/electric",
        "bi-fuel gasoline", "bi-fuel methanol", "bi-fuel ethanol", "bi-fuel LPG", "bi-fuel CNG", "bi-fuel propane",
        "bi-fuel electricity", "bi-fuel electric and combustion", "hybrid gasoline", "hybrid ethanol",
        "hybrid diesel", "hybrid electric", "hybrid running electric and combustion", "hybrid regenerative",
        "bi-fuel diesel"
    ];

    private static string Lookup(string[] table, int index) =>
        index >= 0 && index < table.Length && !string.IsNullOrEmpty(table[index]) ? table[index] : $"unknown (0x{index:X2})";

    private static string Fmt(double v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static void AddExtended(List<ObdPidDefinition> list)
    {
        static double U16(byte[] d, int i = 0) => d[i] * 256.0 + d[i + 1];
        static double S16(byte[] d, int i = 0) => (short)(d[i] << 8 | d[i + 1]);
        static double Trim(byte b) => (b - 128) * 100.0 / 128;
        static double Ratio(byte[] d, int i) => 2.0 / 65536 * U16(d, i);

        void Num(byte pid, string name, int len, string unit, string formula, Func<byte[], double> f,
            Func<byte[], string>? describe = null) =>
            list.Add(new(pid, name, len, unit, formula, ObdValueKind.Numeric, f, describe));
        void Comp(byte pid, string name, int len, string formula, Func<byte[], string> describe) =>
            list.Add(new(pid, name, len, "", formula, ObdValueKind.Composite, null, describe));

        Comp(0x12, "Commanded secondary air status", 1, "bit-encoded", d => d[0] switch
        {
            0x01 => "upstream of catalytic converter",
            0x02 => "downstream of catalytic converter",
            0x04 => "from the outside atmosphere or off",
            0x08 => "pump commanded on for diagnostics",
            _ => $"unknown (0x{d[0]:X2})"
        });
        Comp(0x13, "Oxygen sensors present (2 banks)", 1, "A.0-3 bank 1 sensors 1-4, A.4-7 bank 2",
            d => Banks(d[0], 2));
        Comp(0x1D, "Oxygen sensors present (4 banks)", 1, "2 bits per bank pair", d => Banks(d[0], 4));
        Comp(0x1E, "Auxiliary input status", 1, "A.0 power take-off", d => $"PTO {((d[0] & 1) != 0 ? "active" : "inactive")}");
        Comp(0x1C, "OBD requirements to which vehicle is designed", 1, "enumerated", d => Lookup(ObdStandards, d[0]));

        // 0x14-0x1B: narrow-band O2 sensors, A voltage and B short term fuel trim (SAE J1979).
        string[] bankSensor = ["bank 1 sensor 1", "bank 1 sensor 2", "bank 1 sensor 3", "bank 1 sensor 4",
            "bank 2 sensor 1", "bank 2 sensor 2", "bank 2 sensor 3", "bank 2 sensor 4"];
        for (var i = 0; i < 8; i++)
        {
            var name = $"Oxygen sensor ({bankSensor[i]}) voltage / short term fuel trim";
            Num((byte)(0x14 + i), name, 2, "V", "A/200 V; (B-128)*100/128 % (B=FF: not used)",
                d => d[0] / 200.0,
                d => $"{Fmt(d[0] / 200.0)} V, " + (d[1] == 0xFF ? "trim not used" : $"trim {Fmt(Trim(d[1]))} %"));
        }
        Num(0x22, "Fuel rail pressure (relative to manifold vacuum)", 2, "kPa", "0.079*(256*A+B)", d => 0.079 * U16(d));
        Num(0x23, "Fuel rail gauge pressure (diesel / GDI)", 2, "kPa", "10*(256*A+B)", d => 10 * U16(d));
        for (var i = 0; i < 8; i++)
        {
            var name = $"Oxygen sensor ({bankSensor[i]}) equivalence ratio / voltage";
            Num((byte)(0x24 + i), name, 4, "λ", "2/65536*(256*A+B) ; 8/65536*(256*C+D) V", d => Ratio(d, 0),
                d => $"λ {Fmt(Ratio(d, 0))}, {Fmt(8.0 / 65536 * U16(d, 2))} V");
        }
        Num(0x2C, "Commanded EGR", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x2D, "EGR error", 1, "%", "(A-128)*100/128", d => Trim(d[0]));
        Num(0x2E, "Commanded evaporative purge", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x30, "Warm-ups since DTCs cleared", 1, "count", "A", d => d[0]);
        Num(0x32, "Evap system vapor pressure", 2, "Pa", "signed(256*A+B)/4", d => S16(d) / 4);
        for (var i = 0; i < 8; i++)
        {
            var name = $"Oxygen sensor ({bankSensor[i]}) equivalence ratio / current";
            Num((byte)(0x34 + i), name, 4, "λ", "2/65536*(256*A+B) ; (256*C+D)/256-128 mA", d => Ratio(d, 0),
                d => $"λ {Fmt(Ratio(d, 0))}, {Fmt(U16(d, 2) / 256 - 128)} mA");
        }
        string[] cat = ["bank 1 sensor 1", "bank 2 sensor 1", "bank 1 sensor 2", "bank 2 sensor 2"];
        for (var i = 0; i < 4; i++)
            Num((byte)(0x3C + i), $"Catalyst temperature ({cat[i]})", 2, "°C", "(256*A+B)/10-40", d => U16(d) / 10 - 40);

        list.Add(new(0x41, "Monitor status this drive cycle", 4, "", "byte A reserved; B-D as PID 01",
            ObdValueKind.MonitorStatus));
        Num(0x44, "Commanded equivalence ratio", 2, "λ", "2/65536*(256*A+B)", d => Ratio(d, 0));
        Num(0x47, "Absolute throttle position B", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x48, "Absolute throttle position C", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x4B, "Accelerator pedal position F", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x4C, "Commanded throttle actuator", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x4D, "Time run with MIL on", 2, "min", "256*A+B", d => U16(d));
        Num(0x4E, "Time since DTCs cleared", 2, "min", "256*A+B", d => U16(d));
        Comp(0x51, "Fuel type", 1, "enumerated", d => Lookup(FuelTypes, d[0]));
        Num(0x52, "Ethanol fuel percentage", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x53, "Absolute evap system vapor pressure", 2, "kPa", "(256*A+B)/200", d => U16(d) / 200);
        Num(0x54, "Evap system vapor pressure (alternate)", 2, "Pa", "(256*A+B)-32767", d => U16(d) - 32767);
        string[] o2trim = ["Short term secondary O2 trim", "Long term secondary O2 trim"];
        string[] o2banks = ["banks 1 / 3", "banks 2 / 4"];
        for (var i = 0; i < 4; i++)
        {
            var name = $"{o2trim[i % 2]} ({o2banks[i / 2]})";
            Num((byte)(0x55 + i), name, 2, "%", "(A-128)*100/128 ; (B-128)*100/128", d => Trim(d[0]),
                d => $"{Fmt(Trim(d[0]))} % / {Fmt(Trim(d[1]))} %");
        }
        Num(0x59, "Fuel rail absolute pressure", 2, "kPa", "10*(256*A+B)", d => 10 * U16(d));
        Num(0x5A, "Relative accelerator pedal position", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x5B, "Hybrid battery pack remaining life", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);

        // Torque, sensor-supported-bit PIDs and aftertreatment (SAE J1979, compression-ignition set).
        Num(0x61, "Driver's demand engine - percent torque", 1, "%", "A-125", d => d[0] - 125);
        Num(0x62, "Actual engine - percent torque", 1, "%", "A-125", d => d[0] - 125);
        Num(0x63, "Engine reference torque", 2, "Nm", "256*A+B", d => U16(d));
        Num(0x64, "Engine percent torque data", 5, "%", "A-125 idle ; B-E points 1-4 (each -125)", d => d[0] - 125,
            d => $"idle {d[0] - 125} %, point 1 {d[1] - 125} %, point 2 {d[2] - 125} %, point 3 {d[3] - 125} %, point 4 {d[4] - 125} %");
        Comp(0x65, "Auxiliary input / output supported", 2, "bit-encoded", d => Convert.ToHexString(d));
        Comp(0x66, "Mass air flow sensor", 5, "A support ; (256*B+C)/32 g/s sensor A ; (256*D+E)/32 g/s sensor B",
            d => $"sensor A {((d[0] & 1) != 0 ? Fmt(U16(d, 1) / 32) + " g/s" : "n/a")}, " +
                 $"sensor B {((d[0] & 2) != 0 ? Fmt(U16(d, 3) / 32) + " g/s" : "n/a")}");
        Comp(0x67, "Engine coolant temperature (2 sensors)", 3, "A support ; B-40 ; C-40",
            d => $"sensor 1 {((d[0] & 1) != 0 ? (d[1] - 40) + " °C" : "n/a")}, sensor 2 {((d[0] & 2) != 0 ? (d[2] - 40) + " °C" : "n/a")}");
        Comp(0x6F, "Turbocharger compressor inlet pressure", 3, "A support ; B kPa ; C kPa",
            d => $"sensor 1 {((d[0] & 1) != 0 ? d[1] + " kPa" : "n/a")}, sensor 2 {((d[0] & 2) != 0 ? d[2] + " kPa" : "n/a")}");
        Comp(0x83, "NOx sensor concentration", 5, "A support ; (256*B+C) ppm ; (256*D+E) ppm",
            d => $"bank 1 sensor 1 {((d[0] & 1) != 0 ? Fmt(U16(d, 1)) + " ppm" : "n/a")}, " +
                 $"bank 1 sensor 2 {((d[0] & 2) != 0 ? Fmt(U16(d, 3)) + " ppm" : "n/a")}");
        Num(0x8D, "Throttle position G", 1, "%", "100*A/255", d => 100.0 * d[0] / 255);
        Num(0x8E, "Engine friction - percent torque", 1, "%", "A-125", d => d[0] - 125);
    }

    private static string Banks(byte b, int banks)
    {
        var parts = new List<string>();
        if (banks == 2)
        {
            for (var i = 0; i < 8; i++)
                if ((b & (1 << i)) != 0) parts.Add($"B{i / 4 + 1}S{i % 4 + 1}");
        }
        else
        {
            for (var i = 0; i < 8; i++)
                if ((b & (1 << i)) != 0) parts.Add($"B{i / 2 + 1}S{i % 2 + 1}");
        }
        return parts.Count == 0 ? "none" : string.Join(", ", parts);
    }
}
