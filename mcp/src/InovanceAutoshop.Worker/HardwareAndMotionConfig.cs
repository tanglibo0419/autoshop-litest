using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace InovanceAutoshop.Worker;

public sealed class MotionAxisSpec
{
    public int AxisId { get; set; }
    public string Name { get; set; } = "Axis_0";
    /// <summary>"Virtual", "Pulse", or "EtherCAT"</summary>
    public string AxisType { get; set; } = "Pulse";
    /// <summary>Physical pulse output channel (0..4 for Y0..Y4) when AxisType="Pulse"</summary>
    public int PulseChannel { get; set; }
    /// <summary>EtherCAT slave node address (1..N) when AxisType="EtherCAT", or -1 for Pulse/Virtual</summary>
    public int SlaveStationId { get; set; } = -1;
    public string SlaveModelName { get; set; } = "";
    public bool IsLinear { get; set; } = true;
    public int PulsesPerRev { get; set; } = 10000;
    public double UnitsPerRev { get; set; } = 10.0;
    public double ModuloPeriod { get; set; } = 360.0;
    public int GearNumerator { get; set; } = 1;
    public int GearDenominator { get; set; } = 1;
    public float MaxVelocity { get; set; } = 500.0f;
    public float MaxAcceleration { get; set; } = 5000.0f;
    public float EmergencyStopDecel { get; set; } = 10000.0f;
    public int HomingMode { get; set; } = 35;
    public float HomeVelocityHigh { get; set; } = 100.0f;
    public float HomeVelocityLow { get; set; } = 10.0f;
    public int HomeAcceleration { get; set; } = 50000;
    public bool EnableSoftLimit { get; set; }
    public double SoftLimitPositive { get; set; } = 1000.0;
    public double SoftLimitNegative { get; set; } = 0.0;
}

public sealed record LocalExpansionModuleCatalogEntry(
    string Id,
    string Name,
    string NormalizedName,
    int PowerMa,
    int ModuleBaseType,
    int ChannelCount,
    int ChToIoCount,
    string DescriptionCn,
    string DescriptionEn
);

public sealed class ConfiguredLocalModuleSpec
{
    public int Slot { get; set; }
    public string Model { get; set; } = "";
    public string ModuleId { get; set; } = "";
    public string StartInputAddr { get; set; } = "";
    public int InputPoints { get; set; }
    public string StartOutputAddr { get; set; } = "";
    public int OutputPoints { get; set; }
    public string Description { get; set; } = "";
}

public static class HardwareAndMotionConfig
{
    // EtherCat.dat format version for AutoShop V4.12 (matches CEtherCatMgr expected schema version 0x5B = 91)
    private const int DefaultEtherCatSchemaVersion = 0x5B;

    private static readonly byte[] EtherCatSectionSeparator = Convert.FromHexString(
        "000000000400000000");

    private static readonly byte[] EmptyAxisGroupsBlock = Convert.FromHexString(
        "000000500400000000000000" + // 0x50000000 = 0
        "010100500400000000000000" + // 0x50000101 = 0
        "000020500400000000000000" + // 0x50200000 = 0
        "010020500400000000000000" + // 0x50200001 = 0
        "020020500400000000000000"); // 0x50200002 = 0

    private static readonly byte[] EtherCatDatEofMarker = Convert.FromHexString(
        "004254890400000000000000000000000400000000");

    // V4.12-aligned 217-byte CBaseData + CLVTItem header (product version "2.4", file sys version "6.0", 0400ffff at exact offset 135)
    private static readonly byte[] Gl20Header210 = Convert.FromHexString(
        "4175746f53686f70000000000000000000000000322e340000362e30000000636c516f62747161" +
        "000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "000000000000000000000000000000000000000000000000000000000000000000000000000000" +
        "00000000000000000000000000000000000400ffff01000800434c56544974656d000000000100" +
        "000000000000000000018001000000010000000000000000000001800200000001000000000000" +
        "000000000180020000000100000000000000000000");

    public static byte[] BuildCleanZeroSlavePrefix(int schemaVersion = DefaultEtherCatSchemaVersion)
    {
        using var ms = new MemoryStream(192);
        WriteTlvInt32(ms, 0x00271001, schemaVersion);
        WriteTlvByte(ms, 0x10000001, 1);
        WriteTlvInt32(ms, 0x10000002, 2000);
        WriteTlvInt32(ms, 0x10000003, 50);
        WriteTlvByte(ms, 0x10000004, 0);
        WriteTlvByte(ms, 0x10000005, 0);
        WriteTlvByte(ms, 0x10000006, 1);
        WriteTlvInt32(ms, 0x10000007, 0x10000000);
        WriteTlvInt32(ms, 0x10000008, 0x20000000);
        WriteTlvByte(ms, 0x10000009, 0); // 0 physical EtherCAT slaves
        WriteTlvByte(ms, 0x1000000A, 0);
        WriteTlvInt32(ms, 0x1000000B, schemaVersion);
        WriteTlvByte(ms, 0x1000000C, 0);
        WriteTlvByte(ms, 0x1000000D, 0);
        WriteTlvUInt16(ms, 0x19000002, 0); // 0 runtime slave-bound axis entries
        WriteTlvUInt16(ms, 0x1900000C, 0);
        ms.Write(EtherCatSectionSeparator, 0, EtherCatSectionSeparator.Length);
        return ms.ToArray();
    }

    public static List<MotionAxisSpec> ReadAxesFromProject(string projectDir)
    {
        var axes = new List<MotionAxisSpec>();
        string ecatPath = Path.Combine(projectDir, "EtherCat.dat");
        if (!File.Exists(ecatPath))
            return axes;

        byte[] buf = File.ReadAllBytes(ecatPath);
        int axisTablePos = FindTagOffset(buf, 0x70000000, startOffset: 0);
        if (axisTablePos < 0 || axisTablePos + 12 > buf.Length)
            return axes;

        uint countLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(axisTablePos + 4, 4));
        if (countLen != 4) return axes;
        int axisCount = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(axisTablePos + 8, 4));
        if (axisCount <= 0 || axisCount > 128) return axes;

        int pos = axisTablePos + 12;
        for (int a = 0; a < axisCount && pos + 8 <= buf.Length; a++)
        {
            uint startTag = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
            if (startTag != 0x80000000)
                break;

            var spec = new MotionAxisSpec { AxisId = a, Name = $"Axis_{a}" };
            int realFlag = 1;
            int localPulseFlag = 0;

            while (pos + 8 <= buf.Length)
            {
                uint tag = BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(pos, 4));
                int len = BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(pos + 4, 4));
                if ((tag >> 24) != 0x80 || len < 0 || pos + 8 + len > buf.Length)
                    break;

                ReadOnlySpan<byte> val = buf.AsSpan(pos + 8, len);
                switch (tag)
                {
                    case 0x80000101 when len == 4:
                        spec.SlaveStationId = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x80000103 when len == 4:
                        spec.PulseChannel = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x80000104 when len == 4:
                        spec.AxisId = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x80000107 when len > 0:
                        spec.SlaveModelName = HcppContainer.GbkEncoding.GetString(val).Trim('\0');
                        break;
                    case 0x80000108 when len == 4:
                        realFlag = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x8000010B when len == 4:
                        spec.EnableSoftLimit = BinaryPrimitives.ReadInt32LittleEndian(val) != 0;
                        break;
                    case 0x8000010C when len == 8:
                        spec.SoftLimitPositive = BinaryPrimitives.ReadDoubleLittleEndian(val);
                        break;
                    case 0x8000010D when len == 8:
                        spec.SoftLimitNegative = BinaryPrimitives.ReadDoubleLittleEndian(val);
                        break;
                    case 0x80000110 when len == 8:
                        spec.ModuloPeriod = BinaryPrimitives.ReadDoubleLittleEndian(val);
                        break;
                    case 0x80000111 when len == 4:
                        spec.IsLinear = BinaryPrimitives.ReadInt32LittleEndian(val) != 0;
                        break;
                    case 0x8000011B when len == 4:
                        spec.PulsesPerRev = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x8000011C when len == 8:
                        spec.UnitsPerRev = BinaryPrimitives.ReadDoubleLittleEndian(val);
                        break;
                    case 0x80000120 when len == 4:
                        spec.GearNumerator = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x80000121 when len == 4:
                        spec.GearDenominator = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x80000123 when len == 4:
                        spec.HomingMode = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x80000125 when len == 4:
                        spec.HomeVelocityLow = BinaryPrimitives.ReadSingleLittleEndian(val);
                        break;
                    case 0x80000126 when len == 4:
                        spec.HomeVelocityHigh = BinaryPrimitives.ReadSingleLittleEndian(val);
                        break;
                    case 0x80000128 when len == 4:
                        spec.HomeAcceleration = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                    case 0x80000129 when len > 0:
                        spec.Name = HcppContainer.GbkEncoding.GetString(val).Trim('\0');
                        break;
                    case 0x8000012A when len == 4:
                        spec.MaxVelocity = BinaryPrimitives.ReadSingleLittleEndian(val);
                        break;
                    case 0x8000012B when len == 4:
                        spec.MaxAcceleration = BinaryPrimitives.ReadSingleLittleEndian(val);
                        break;
                    case 0x8000012D when len == 4:
                        spec.EmergencyStopDecel = BinaryPrimitives.ReadSingleLittleEndian(val);
                        break;
                    case 0x8000013F when len == 4:
                        localPulseFlag = BinaryPrimitives.ReadInt32LittleEndian(val);
                        break;
                }

                pos += 8 + len;
                if (tag == 0x80000149)
                    break;
            }

            if (realFlag == 0)
                spec.AxisType = "Virtual";
            else if (localPulseFlag == 1)
                spec.AxisType = "Pulse";
            else
                spec.AxisType = "EtherCAT";

            axes.Add(spec);
        }

        return axes;
    }

    public static void WriteAxesToProject(string projectDir, XDocument hcpDoc, IReadOnlyList<MotionAxisSpec> axes, int? etherCatCycleUs = null)
    {
        string ecatPath = Path.Combine(projectDir, "EtherCat.dat");
        byte[] prefixAndSlaves;

        if (File.Exists(ecatPath))
        {
            byte[] existing = File.ReadAllBytes(ecatPath);
            int axisPos = FindTagOffset(existing, 0x70000000, startOffset: 0);
            if (axisPos > 0)
            {
                prefixAndSlaves = existing[..axisPos];
            }
            else
            {
                prefixAndSlaves = BuildCleanPrefixAndZeroSlaves();
            }
        }
        else
        {
            prefixAndSlaves = BuildCleanPrefixAndZeroSlaves();
        }

        if (etherCatCycleUs.HasValue && etherCatCycleUs.Value >= 250)
        {
            PatchTagInt32InPlace(prefixAndSlaves, 0x10000002, etherCatCycleUs.Value);
        }

        int existingSlaveCount = 0;
        int slaveTagPos = FindTagOffset(prefixAndSlaves, 0x20000000, startOffset: 0);
        if (slaveTagPos >= 0 && slaveTagPos + 12 <= prefixAndSlaves.Length)
            existingSlaveCount = BinaryPrimitives.ReadInt32LittleEndian(prefixAndSlaves.AsSpan(slaveTagPos + 8, 4));
        bool hasPhysicalSlaves = existingSlaveCount > 0;

        using var ms = new MemoryStream(prefixAndSlaves.Length + axes.Count * 960 + 64);
        ms.Write(prefixAndSlaves, 0, prefixAndSlaves.Length);

        WriteTlvInt32(ms, 0x70000000, axes.Count);
        foreach (MotionAxisSpec ax in axes)
        {
            WriteSingleAxisTlv(ms, ax, hasPhysicalSlaves);
        }

        ms.Write(EtherCatDatEofMarker, 0, EtherCatDatEofMarker.Length);
        byte[] bodyWithoutCrc = ms.ToArray();
        uint crc = HcppContainer.ComputeCrc32(bodyWithoutCrc);

        byte[] finalBytes = new byte[bodyWithoutCrc.Length + 4];
        Buffer.BlockCopy(bodyWithoutCrc, 0, finalBytes, 0, bodyWithoutCrc.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(finalBytes.AsSpan(bodyWithoutCrc.Length, 4), crc);
        File.WriteAllBytes(ecatPath, finalBytes);

        // Remove any legacy 2-byte etherCat.data stub so AutoShop V4.12 skips legacy CArchive deserialization and reads modern TLV EtherCat.dat cleanly.
        string ecatFlagPath = Path.Combine(projectDir, "etherCat.data");
        if (File.Exists(ecatFlagPath) && new FileInfo(ecatFlagPath).Length <= 4)
            File.Delete(ecatFlagPath);

        HcpProjectXml.UpsertFileNode(hcpDoc, fileType: 36, progType: 3, caption: "", fileName: "EtherCat.dat", explicitPouId: -1);
        HcpProjectXml.SetRootCounter(hcpDoc, "MaxMCID", axes.Count);
    }

    private static byte[] BuildCleanPrefixAndZeroSlaves()
    {
        byte[] cleanPrefix = BuildCleanZeroSlavePrefix();
        using var ms = new MemoryStream(cleanPrefix.Length + 128);
        ms.Write(cleanPrefix, 0, cleanPrefix.Length);
        // 0 EtherCAT slaves + empty 0x4000 tables + empty 0x5000 AxisGroup section
        WriteTlvInt32(ms, 0x20000000, 0);
        WriteTlvInt32(ms, 0x40000200, 0);
        WriteTlvInt32(ms, 0x40000300, 0);
        ms.Write(EmptyAxisGroupsBlock, 0, EmptyAxisGroupsBlock.Length);
        return ms.ToArray();
    }

    private static void WriteSingleAxisTlv(Stream s, MotionAxisSpec ax, bool hasPhysicalSlaves)
    {
        bool isVirtual = ax.AxisType.Equals("Virtual", StringComparison.OrdinalIgnoreCase);
        bool isEcat = ax.AxisType.Equals("EtherCAT", StringComparison.OrdinalIgnoreCase);
        bool isPulse = !isVirtual && !isEcat;

        // Only bind a servo axis to an EtherCAT slave station ID when physical ESI slave descriptors exist in 0x20000000;
        // otherwise keep boundSlave = -1 (unbound servo axis) so AutoShop GUI opens with zero missing-XML device popups.
        int boundSlave = (isEcat && hasPhysicalSlaves) ? (ax.SlaveStationId >= 0 ? ax.SlaveStationId : (ax.AxisId + 1)) : -1;
        int physChannel = isPulse ? ax.PulseChannel : (ax.PulseChannel > 0 ? ax.PulseChannel : ax.AxisId);
        string slaveName = (isEcat && hasPhysicalSlaves && !string.IsNullOrWhiteSpace(ax.SlaveModelName)) ? ax.SlaveModelName : "";
        string unitsStr = ax.UnitsPerRev.ToString("0.###", CultureInfo.InvariantCulture);

        WriteTlvInt32(s, 0x80000000, 0);
        WriteTlvInt32(s, 0x80000101, boundSlave);
        WriteTlvInt32(s, 0x80000102, 0);
        WriteTlvInt32(s, 0x80000103, physChannel);
        WriteTlvInt32(s, 0x80000104, ax.AxisId);
        WriteTlvInt32(s, 0x80000105, 0);
        WriteTlvInt32(s, 0x80000106, -1);
        WriteTlvStringGbk(s, 0x80000107, slaveName);
        WriteTlvInt32(s, 0x80000108, isVirtual ? 0 : 1);
        WriteTlvInt32(s, 0x80000109, 0);
        WriteTlvInt32(s, 0x8000010A, 1);
        WriteTlvInt32(s, 0x8000010B, ax.EnableSoftLimit ? 1 : 0);
        WriteTlvDouble(s, 0x8000010C, ax.SoftLimitPositive);
        WriteTlvDouble(s, 0x8000010D, ax.SoftLimitNegative);
        WriteTlvInt32(s, 0x8000010E, 1);
        WriteTlvFloat(s, 0x8000010F, 1000.0f);
        WriteTlvDouble(s, 0x80000110, ax.ModuloPeriod);
        WriteTlvInt32(s, 0x80000111, ax.IsLinear ? 1 : 0);
        WriteTlvInt32(s, 0x80000112, 0);
        WriteTlvFloat(s, 0x80000113, 3000.0f);
        WriteTlvInt32(s, 0x80000114, 5);
        WriteTlvInt32(s, 0x80000115, 3000);
        WriteTlvInt32(s, 0x80000116, 3000);
        WriteTlvInt32(s, 0x80000117, 0);
        WriteTlvInt32(s, 0x80000118, 4);
        WriteTlvInt32(s, 0x80000119, 0);
        WriteTlvInt32(s, 0x8000011A, isPulse ? 1 : 0);
        WriteTlvInt32(s, 0x8000011B, ax.PulsesPerRev > 0 ? ax.PulsesPerRev : 10000);
        WriteTlvDouble(s, 0x8000011C, ax.UnitsPerRev > 0 ? ax.UnitsPerRev : 10.0);
        WriteTlvStringGbk(s, 0x8000011D, unitsStr);
        WriteTlvDouble(s, 0x8000011E, ax.UnitsPerRev > 0 ? ax.UnitsPerRev : 10.0);
        WriteTlvStringGbk(s, 0x8000011F, unitsStr);
        WriteTlvInt32(s, 0x80000120, Math.Max(ax.GearNumerator, 1));
        WriteTlvInt32(s, 0x80000121, Math.Max(ax.GearDenominator, 1));
        WriteTlvInt32(s, 0x80000122, 1);
        WriteTlvInt32(s, 0x80000123, ax.HomingMode);
        WriteTlvInt32(s, 0x80000124, 0);
        WriteTlvFloat(s, 0x80000125, ax.HomeVelocityLow);
        WriteTlvFloat(s, 0x80000126, ax.HomeVelocityHigh);
        WriteTlvFloat(s, 0x80000127, 2.0f);
        WriteTlvInt32(s, 0x80000128, ax.HomeAcceleration);
        WriteTlvStringGbk(s, 0x80000129, ax.Name);
        WriteTlvFloat(s, 0x8000012A, ax.MaxVelocity);
        WriteTlvFloat(s, 0x8000012B, ax.MaxAcceleration);
        WriteTlvInt32(s, 0x8000012C, 1);
        WriteTlvFloat(s, 0x8000012D, ax.EmergencyStopDecel);
        WriteTlvFloat(s, 0x8000012E, 100.0f);
        for (uint t = 0x8000012F; t <= 0x80000135; t++)
            WriteTlvInt32(s, t, 0);
        WriteTlvInt32(s, 0x80000136, 1);
        WriteTlvInt32(s, 0x80000137, 1);
        WriteTlvInt32(s, 0x80000138, 0);
        WriteTlvFloat(s, 0x80000139, 1.0f);
        WriteTlvFloat(s, 0x8000013A, 1.0f);
        WriteTlvFloat(s, 0x8000013B, 2.0f);
        WriteTlvFloat(s, 0x8000013C, 2.0f);
        WriteTlvInt32(s, 0x8000013D, isPulse ? 1 : 4);
        WriteTlvInt32(s, 0x8000013E, isPulse ? 4 : 5);
        WriteTlvInt32(s, 0x8000013F, isPulse ? 1 : 0);
        WriteTlvInt32(s, 0x80000140, 0);
        WriteTlvStringGbk(s, 0x80000141, "");
        WriteTlvInt32(s, 0x80000142, 1);
        WriteTlvInt32(s, 0x80000143, 1);
        WriteTlvInt32(s, 0x80000144, 1);
        WriteTlvInt32(s, 0x80000145, 0);
        WriteTlvInt32(s, 0x80000146, 0);
        WriteTlvInt32(s, 0x80000147, 0);
        WriteTlvFloat(s, 0x80000148, 5.0f);
        WriteTlvInt32(s, 0x80000149, 20);
    }

    public static List<LocalExpansionModuleCatalogEntry> LoadLocalModuleCatalog(string autoShopDir)
    {
        var list = new List<LocalExpansionModuleCatalogEntry>();
        string xmlPath = Path.Combine(autoShopDir, "sys", "localModule.xml");
        if (!File.Exists(xmlPath))
            return list;

        try
        {
            string xmlText = File.ReadAllText(xmlPath, HcppContainer.GbkEncoding);
            var doc = XDocument.Parse(xmlText);
            foreach (XElement item in doc.Descendants("Item"))
            {
                string id = item.Attribute("id")?.Value?.Trim() ?? "";
                string rawName = item.Attribute("name")?.Value?.Trim() ?? "";
                if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(rawName))
                    continue;

                // Normalize "GL20(GL20S)-0808ETN" -> "GL20-0808ETN"
                string normName = System.Text.RegularExpressions.Regex.Replace(rawName, @"\([^)]*\)", "").Trim();
                int power = int.TryParse(item.Attribute("power")?.Value, out int pw) ? pw : 100;
                int baseType = int.TryParse(item.Attribute("ModuleBaseType")?.Value, out int bt) ? bt : 1;
                int chCnt = int.TryParse(item.Attribute("ChannelCount")?.Value, out int cc) ? cc : 1;
                int chIo = int.TryParse(item.Attribute("ChToIoCount")?.Value, out int ci) ? ci : 8;
                string chs = item.Element("Chs")?.Attribute("desc")?.Value?.Trim() ?? "";
                string enu = item.Element("Enu")?.Attribute("desc")?.Value?.Trim() ?? "";

                list.Add(new LocalExpansionModuleCatalogEntry(id, rawName, normName, power, baseType, chCnt, chIo, chs, enu));
            }
        }
        catch
        {
            // Ignore malformed vendor XML
        }

        return list;
    }

    public static List<ConfiguredLocalModuleSpec> WriteGl20LocalModules(
        string autoShopDir,
        string projectDir,
        XDocument hcpDoc,
        JsonElement modulesArray,
        int baseOctalInputWord = 1,
        int baseOctalOutputWord = 1)
    {
        var catalog = LoadLocalModuleCatalog(autoShopDir);
        var configured = new List<ConfiguredLocalModuleSpec>();

        int nextInPoint = baseOctalInputWord * 8;   // X10 (octal) = point 8
        int nextOutPoint = baseOctalOutputWord * 8; // Y10 (octal) = point 8

        using var ms = new MemoryStream(512);
        ms.Write(Gl20Header210, 0, Gl20Header210.Length);

        var items = modulesArray.EnumerateArray().ToList();
        WriteUInt32(ms, (uint)items.Count);

        int slot = 1;
        foreach (JsonElement m in items)
        {
            string reqModel = (m.TryGetProperty("model", out var mp) ? mp.GetString() : null)
                              ?? (m.TryGetProperty("name", out var np) ? np.GetString() : null)
                              ?? throw new ArgumentException("Each local module entry requires 'model' (e.g. 'GL20-0808ETN', 'GL20-1600END', 'GL20-0016ETN', 'GL20-4AD', 'GL20-4DA').");

            var cat = catalog.FirstOrDefault(c =>
                c.NormalizedName.Equals(reqModel.Trim(), StringComparison.OrdinalIgnoreCase) ||
                c.Name.Equals(reqModel.Trim(), StringComparison.OrdinalIgnoreCase) ||
                c.Id.Equals(reqModel.Trim(), StringComparison.OrdinalIgnoreCase) ||
                c.NormalizedName.Contains(reqModel.Trim(), StringComparison.OrdinalIgnoreCase));

            if (cat == null)
            {
                string examples = string.Join(", ", catalog.Take(10).Select(c => c.NormalizedName));
                throw new ArgumentException($"Unknown GL20/H5U local expansion module '{reqModel}'. Available examples: {examples}");
            }

            bool hasDi = cat.NormalizedName.Contains("1600", StringComparison.OrdinalIgnoreCase) ||
                         cat.NormalizedName.Contains("3200", StringComparison.OrdinalIgnoreCase) ||
                         cat.NormalizedName.Contains("0808", StringComparison.OrdinalIgnoreCase) ||
                         cat.NormalizedName.Contains("1616", StringComparison.OrdinalIgnoreCase) ||
                         cat.ModuleBaseType == 1;
            bool hasDo = cat.NormalizedName.Contains("0016", StringComparison.OrdinalIgnoreCase) ||
                         cat.NormalizedName.Contains("0032", StringComparison.OrdinalIgnoreCase) ||
                         cat.NormalizedName.Contains("0808", StringComparison.OrdinalIgnoreCase) ||
                         cat.NormalizedName.Contains("1616", StringComparison.OrdinalIgnoreCase) ||
                         cat.ModuleBaseType == 2;

            int diPts = 0, doPts = 0;
            if (cat.NormalizedName.Contains("3200")) diPts = 32;
            else if (cat.NormalizedName.Contains("1600") || cat.NormalizedName.Contains("1616")) diPts = 16;
            else if (cat.NormalizedName.Contains("0808")) diPts = 8;
            else if (hasDi && !hasDo) diPts = Math.Max(cat.ChannelCount * cat.ChToIoCount, 8);

            if (cat.NormalizedName.Contains("0032")) doPts = 32;
            else if (cat.NormalizedName.Contains("0016") || cat.NormalizedName.Contains("1616")) doPts = 16;
            else if (cat.NormalizedName.Contains("0808")) doPts = 8;
            else if (hasDo && !hasDi) doPts = Math.Max(cat.ChannelCount * cat.ChToIoCount, 8);

            string inAddr = "";
            string outAddr = "";
            int groupCount = (diPts > 0 ? 1 : 0) + (doPts > 0 ? 1 : 0);

            WriteUInt32(ms, (uint)slot);
            WriteUInt32(ms, 0u);
            WriteUInt32(ms, (uint)Math.Max(cat.ModuleBaseType, 1));
            WriteMfcAsciiString(ms, cat.Id);
            WriteUInt16(ms, 1);
            WriteUInt32(ms, (uint)slot);
            WriteUInt32(ms, (uint)groupCount);

            if (diPts > 0)
            {
                inAddr = $"X{Convert.ToString(nextInPoint, 8)}";
                nextInPoint += ((diPts + 7) / 8) * 8;
                WriteUInt32(ms, 1u);
                WriteMfcAsciiString(ms, inAddr);
                WriteUInt32(ms, (uint)diPts);
                WriteUInt32(ms, 2u);
                WriteUInt16(ms, 0x0004); // 4ms default input filter
            }

            if (doPts > 0)
            {
                outAddr = $"Y{Convert.ToString(nextOutPoint, 8)}";
                nextOutPoint += ((doPts + 7) / 8) * 8;
                WriteUInt32(ms, 2u);
                WriteMfcAsciiString(ms, outAddr);
                WriteUInt32(ms, (uint)doPts);
                WriteUInt32(ms, 2u);
                WriteUInt16(ms, 0x00FF);
            }

            WriteMfcAsciiString(ms, cat.NormalizedName);
            ms.Write(new byte[8]);
            WriteUInt16(ms, 1);
            WriteUInt16(ms, 1);
            ms.Write(new byte[18]);

            configured.Add(new ConfiguredLocalModuleSpec
            {
                Slot = slot,
                Model = cat.NormalizedName,
                ModuleId = cat.Id,
                StartInputAddr = inAddr,
                InputPoints = diPts,
                StartOutputAddr = outAddr,
                OutputPoints = doPts,
                Description = cat.DescriptionCn
            });
            slot++;
        }

        string gl20Path = Path.Combine(projectDir, "GL20ModuleCfg.data");
        File.WriteAllBytes(gl20Path, ms.ToArray());
        HcpProjectXml.UpsertFileNode(hcpDoc, fileType: 61, progType: 3, caption: "本地模块配置", fileName: "GL20ModuleCfg.data", explicitPouId: -1);
        return configured;
    }

    public static void UpdateEthernetAndComConfig(
        string projectDir,
        XDocument hcpDoc,
        string? plcIp,
        string? subnetMask,
        string? gateway,
        int? modbusTcpPort,
        JsonElement? comPortsElem)
    {
        // 1. Update config.ini for AutoShop online target IP
        if (!string.IsNullOrWhiteSpace(plcIp))
        {
            string iniPath = Path.Combine(projectDir, "config.ini");
            var sb = new StringBuilder();
            sb.AppendLine("[Comm_Param]");
            sb.AppendLine("Type=4");
            sb.AppendLine($"ip={plcIp!.Trim()}");
            sb.AppendLine("[Proj_Param]");
            sb.AppendLine("ShowSortMsg=1");
            File.WriteAllText(iniPath, sb.ToString(), HcppContainer.GbkEncoding);
            HcpProjectXml.UpsertFileNode(hcpDoc, fileType: 37, progType: 3, caption: "", fileName: "config.ini", explicitPouId: -1);
        }

        // 2. Ensure EtherCat.dat exists on H530 projects when configuring Ethernet/COM/Modbus parameters
        bool isH530 = HcpProjectXml.IsH530Document(hcpDoc);
        if (isH530 && (!string.IsNullOrWhiteSpace(plcIp) || comPortsElem.HasValue))
        {
            string ecatPath = Path.Combine(projectDir, "EtherCat.dat");
            if (!File.Exists(ecatPath))
            {
                WriteAxesToProject(projectDir, hcpDoc, Array.Empty<MotionAxisSpec>());
            }

            byte[] raw = File.ReadAllBytes(ecatPath);
            if (raw.Length > 32)
            {
                byte[] body = raw[..^4];
                if (!string.IsNullOrWhiteSpace(plcIp) && IPAddress.TryParse(plcIp, out IPAddress? ipObj))
                {
                    PatchIpTag17InPlace(body, 0x10280032, ipObj.GetAddressBytes(), 1);
                }
                if (!string.IsNullOrWhiteSpace(subnetMask) && IPAddress.TryParse(subnetMask, out IPAddress? maskObj))
                {
                    PatchIpTag17InPlace(body, 0x10280033, maskObj.GetAddressBytes(), 2);
                }
                if (!string.IsNullOrWhiteSpace(gateway) && IPAddress.TryParse(gateway, out IPAddress? gwObj))
                {
                    PatchIpTag17InPlace(body, 0x10280034, gwObj.GetAddressBytes(), 0);
                }
                if (modbusTcpPort.HasValue && modbusTcpPort.Value > 0)
                {
                    PatchTagUInt16InPlace(body, 0x10280015, (ushort)modbusTcpPort.Value);
                }

                if (comPortsElem.HasValue && comPortsElem.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement cp in comPortsElem.Value.EnumerateArray())
                    {
                        int portIdx = cp.TryGetProperty("port", out var pp) && pp.ValueKind == JsonValueKind.Number ? pp.GetInt32() : 0;
                        uint baseTag = portIdx == 1 ? 0x10100000u : 0x10080000u;

                        if (cp.TryGetProperty("stationId", out var stProp) && stProp.ValueKind == JsonValueKind.Number)
                            PatchTagByteInPlace(body, baseTag | 0x0006u, (byte)Math.Clamp(stProp.GetInt32(), 1, 247));

                        if (cp.TryGetProperty("baudRate", out var brProp) && brProp.ValueKind == JsonValueKind.Number)
                        {
                            byte baudCode = brProp.GetInt32() switch
                            {
                                4800 => 1,
                                9600 => 2,
                                19200 => 3,
                                38400 => 4,
                                57600 => 5,
                                115200 => 6,
                                _ => 2
                            };
                            PatchTagByteInPlace(body, baseTag | 0x0001u, baudCode);
                        }

                        if (cp.TryGetProperty("timeoutMs", out var toProp) && toProp.ValueKind == JsonValueKind.Number)
                            PatchTagUInt16InPlace(body, baseTag | 0x001Au, (ushort)Math.Clamp(toProp.GetInt32(), 50, 30000));
                    }
                }

                uint newCrc = HcppContainer.ComputeCrc32(body);
                byte[] updated = new byte[body.Length + 4];
                Buffer.BlockCopy(body, 0, updated, 0, body.Length);
                BinaryPrimitives.WriteUInt32LittleEndian(updated.AsSpan(body.Length, 4), newCrc);
                File.WriteAllBytes(ecatPath, updated);
            }
        }
    }

    public static object ReadHardwareSummary(string projectDir, XDocument hcpDoc)
    {
        var axes = ReadAxesFromProject(projectDir);
        string? configuredIp = null;
        string iniPath = Path.Combine(projectDir, "config.ini");
        if (File.Exists(iniPath))
        {
            foreach (string line in File.ReadAllLines(iniPath, HcppContainer.GbkEncoding))
            {
                if (line.StartsWith("ip=", StringComparison.OrdinalIgnoreCase))
                {
                    configuredIp = line[3..].Trim();
                    break;
                }
            }
        }

        string gl20Path = Path.Combine(projectDir, "GL20ModuleCfg.data");
        int localModuleCount = 0;
        if (File.Exists(gl20Path))
        {
            byte[] glBytes = File.ReadAllBytes(gl20Path);
            if (glBytes.Length >= Gl20Header210.Length + 4)
                localModuleCount = BinaryPrimitives.ReadInt32LittleEndian(glBytes.AsSpan(Gl20Header210.Length, 4));
        }

        return new
        {
            plcIp = configuredIp,
            hasEtherCatAndMotionConfig = File.Exists(Path.Combine(projectDir, "EtherCat.dat")),
            localExpansionModuleCount = localModuleCount,
            motionAxisCount = axes.Count,
            motionAxes = axes
        };
    }

    private static int FindTagOffset(ReadOnlySpan<byte> buf, uint targetTag, int startOffset)
    {
        int pos = startOffset;
        while (pos + 8 <= buf.Length)
        {
            uint tag = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(pos, 4));
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(pos + 4, 4));
            if (tag == targetTag)
                return pos;

            // Section separator after 0x1900098F (at 0x215E in clean prefix or 0x2FCC in full template):
            // 9-byte marker: tag=0x00000000, len=0x00000004 (or 0), followed by single flag byte (0x00 or 0x01)
            if (tag == 0 && (len == 0 || len == 4) && pos + 9 <= buf.Length && buf[pos + 8] <= 1)
            {
                pos += 9;
                continue;
            }
            if (len > (uint)(buf.Length - pos - 8))
                break;
            pos += 8 + (int)len;
        }
        return -1;
    }

    private static void PatchTagInt32InPlace(byte[] buf, uint targetTag, int newValue)
    {
        int off = FindTagOffset(buf, targetTag, 0);
        if (off >= 0 && off + 12 <= buf.Length && BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(off + 4, 4)) == 4)
            BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(off + 8, 4), newValue);
    }

    private static void PatchTagUInt16InPlace(byte[] buf, uint targetTag, ushort newValue)
    {
        int off = FindTagOffset(buf, targetTag, 0);
        if (off >= 0 && off + 10 <= buf.Length && BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(off + 4, 4)) == 2)
            BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(off + 8, 2), newValue);
    }

    private static void PatchTagByteInPlace(byte[] buf, uint targetTag, byte newValue)
    {
        int off = FindTagOffset(buf, targetTag, 0);
        if (off >= 0 && off + 9 <= buf.Length && BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(off + 4, 4)) == 1)
            buf[off + 8] = newValue;
    }

    private static void PatchIpTag17InPlace(byte[] buf, uint targetTag, byte[] ipv4Bytes, byte roleFlag)
    {
        int off = FindTagOffset(buf, targetTag, 0);
        if (off >= 0 && off + 8 + 17 <= buf.Length && BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(off + 4, 4)) == 17 && ipv4Bytes.Length == 4)
        {
            string ipStr = $"{ipv4Bytes[0]}.{ipv4Bytes[1]}.{ipv4Bytes[2]}.{ipv4Bytes[3]}";
            Span<byte> slot = buf.AsSpan(off + 8, 17);
            slot.Clear();
            byte[] ascii = Encoding.ASCII.GetBytes(ipStr);
            ascii.AsSpan(0, Math.Min(ascii.Length, 15)).CopyTo(slot);
            slot[14] = roleFlag;
        }
    }

    private static void WriteTlvByte(Stream s, uint tag, byte val)
    {
        Span<byte> b = stackalloc byte[9];
        BinaryPrimitives.WriteUInt32LittleEndian(b[..4], tag);
        BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(4, 4), 1u);
        b[8] = val;
        s.Write(b);
    }

    private static void WriteTlvUInt16(Stream s, uint tag, ushort val)
    {
        Span<byte> b = stackalloc byte[10];
        BinaryPrimitives.WriteUInt32LittleEndian(b[..4], tag);
        BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(4, 4), 2u);
        BinaryPrimitives.WriteUInt16LittleEndian(b.Slice(8, 2), val);
        s.Write(b);
    }

    private static void WriteTlvInt32(Stream s, uint tag, int val)
    {
        Span<byte> b = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(b[..4], tag);
        BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(4, 4), 4u);
        BinaryPrimitives.WriteInt32LittleEndian(b.Slice(8, 4), val);
        s.Write(b);
    }

    private static void WriteTlvFloat(Stream s, uint tag, float val)
    {
        Span<byte> b = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(b[..4], tag);
        BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(4, 4), 4u);
        BinaryPrimitives.WriteSingleLittleEndian(b.Slice(8, 4), val);
        s.Write(b);
    }

    private static void WriteTlvDouble(Stream s, uint tag, double val)
    {
        Span<byte> b = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(b[..4], tag);
        BinaryPrimitives.WriteUInt32LittleEndian(b.Slice(4, 4), 8u);
        BinaryPrimitives.WriteDoubleLittleEndian(b.Slice(8, 8), val);
        s.Write(b);
    }

    private static void WriteTlvStringGbk(Stream s, uint tag, string text)
    {
        byte[] strBytes = string.IsNullOrEmpty(text) ? Array.Empty<byte>() : HcppContainer.GbkEncoding.GetBytes(text);
        Span<byte> hdr = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(hdr[..4], tag);
        BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(4, 4), (uint)strBytes.Length);
        s.Write(hdr);
        if (strBytes.Length > 0)
            s.Write(strBytes, 0, strBytes.Length);
    }

    private static void WriteUInt32(Stream s, uint v)
    {
        Span<byte> b = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, v);
        s.Write(b);
    }

    private static void WriteUInt16(Stream s, ushort v)
    {
        Span<byte> b = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16LittleEndian(b, v);
        s.Write(b);
    }

    private static void WriteMfcAsciiString(Stream s, string str)
    {
        byte[] bytes = HcppContainer.GbkEncoding.GetBytes(str ?? "");
        if (bytes.Length < 255)
        {
            s.WriteByte((byte)bytes.Length);
        }
        else
        {
            s.WriteByte(0xFF);
            WriteUInt16(s, (ushort)bytes.Length);
        }
        s.Write(bytes, 0, bytes.Length);
    }
}
