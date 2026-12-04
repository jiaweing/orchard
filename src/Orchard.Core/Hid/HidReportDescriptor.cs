namespace Orchard.Core.Hid;

/// <summary>
/// One input field of a HID report: which report it is in, and where. <see cref="BitOffset"/> counts from the
/// first byte of the report as it arrives, so it includes the report ID byte when the descriptor uses report IDs.
/// </summary>
public readonly record struct HidInputField(byte ReportId, int BitOffset, int BitSize, ushort UsagePage, ushort Usage)
{
    /// <summary>Reads this field's value from a report (little-endian bit order, as HID sends it). Null if the report is too short.</summary>
    public uint? Read(ReadOnlySpan<byte> report)
    {
        if (BitSize is < 1 or > 32 || BitOffset < 0 || (long)BitOffset + BitSize > (long)report.Length * 8)
        {
            return null;
        }

        uint value = 0;
        for (int i = 0; i < BitSize; i++)
        {
            int bit = BitOffset + i;
            if ((report[bit / 8] & (1 << (bit % 8))) != 0)
            {
                value |= 1u << i;
            }
        }

        return value;
    }
}

/// <summary>
/// A small HID report descriptor reader: enough to find where a usage sits in an input report. It handles
/// usage pages, report IDs, sizes and counts, usage lists and ranges, push and pop, and skips long items.
/// Only variable (not array) input fields are listed.
/// </summary>
public static class HidReportDescriptor
{
    private const int MaxFields = 4096;

    public static HidInputField? FindInput(ReadOnlySpan<byte> descriptor, byte reportId, ushort usagePage, ushort usage)
    {
        foreach (HidInputField f in InputFields(descriptor))
        {
            if (f.ReportId == reportId && f.UsagePage == usagePage && f.Usage == usage)
            {
                return f;
            }
        }

        return null;
    }

    public static IReadOnlyList<HidInputField> InputFields(ReadOnlySpan<byte> descriptor)
    {
        var fields = new List<HidInputField>();
        var globals = new Globals();
        var stack = new Stack<Globals>();
        var usages = new List<uint>();
        uint? usageMin = null;
        uint? usageMax = null;
        bool reportIdsUsed = false;
        var bitPosition = new Dictionary<byte, int>();

        int i = 0;
        while (i < descriptor.Length)
        {
            byte prefix = descriptor[i];
            if (prefix == 0xFE)
            {
                // Long item: [FE][size][tag][data...]. None are defined for HID 1.11; skip it.
                if (i + 1 >= descriptor.Length)
                {
                    break;
                }

                i += 3 + descriptor[i + 1];
                continue;
            }

            int size = (prefix & 0x03) == 3 ? 4 : prefix & 0x03;
            int type = (prefix >> 2) & 0x03;
            int tag = prefix >> 4;
            if (i + 1 + size > descriptor.Length)
            {
                break;
            }

            uint data = 0;
            for (int k = 0; k < size; k++)
            {
                data |= (uint)descriptor[i + 1 + k] << (8 * k);
            }

            i += 1 + size;
            switch (type)
            {
                case 0: // Main
                    if (tag == 0x8)
                    {
                        AddInput(data);
                    }

                    // Every main item ends the local items that went with it.
                    usages.Clear();
                    usageMin = usageMax = null;
                    break;

                case 1: // Global
                    switch (tag)
                    {
                        case 0x0: globals.UsagePage = (ushort)data; break;
                        case 0x7: globals.ReportSize = (int)Math.Min(data, 32u); break;
                        case 0x8: globals.ReportId = (byte)data; reportIdsUsed = true; break;
                        case 0x9: globals.ReportCount = (int)Math.Min(data, (uint)MaxFields); break;
                        case 0xA: stack.Push(globals); break;
                        case 0xB: if (stack.Count > 0) { globals = stack.Pop(); } break;
                    }

                    break;

                case 2: // Local
                    // A 4-byte usage carries its own page; a shorter one takes the page in effect right now.
                    uint full = size == 4 ? data : ((uint)globals.UsagePage << 16) | (data & 0xFFFF);
                    switch (tag)
                    {
                        case 0x0: usages.Add(full); break;
                        case 0x1: usageMin = full; break;
                        case 0x2: usageMax = full; break;
                    }

                    break;
            }
        }

        return fields;

        void AddInput(uint flags)
        {
            int start = bitPosition.GetValueOrDefault(globals.ReportId);
            int count = globals.ReportCount;
            int bits = globals.ReportSize;
            bitPosition[globals.ReportId] = start + (count * bits);

            bool constant = (flags & 0x01) != 0;
            bool variable = (flags & 0x02) != 0;
            if (constant || !variable || bits == 0)
            {
                return;
            }

            var list = new List<uint>(usages);
            if (usageMin is { } min && usageMax is { } max && max >= min && max - min < MaxFields)
            {
                for (uint u = min; u <= max; u++)
                {
                    list.Add(u);
                }
            }

            if (list.Count == 0)
            {
                return;
            }

            int idByte = reportIdsUsed ? 8 : 0;
            for (int n = 0; n < count && fields.Count < MaxFields; n++)
            {
                uint u = list[Math.Min(n, list.Count - 1)];
                fields.Add(new HidInputField(globals.ReportId, idByte + start + (n * bits), bits, (ushort)(u >> 16), (ushort)(u & 0xFFFF)));
            }
        }
    }

    private struct Globals
    {
        public ushort UsagePage;
        public int ReportSize;
        public int ReportCount;
        public byte ReportId;
    }
}
