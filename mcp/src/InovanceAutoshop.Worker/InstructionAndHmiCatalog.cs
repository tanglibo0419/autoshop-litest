using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace InovanceAutoshop.Worker;

public sealed record InstructionOperandDescriptor(
    int Index,
    string Name,
    string Direction,
    string DataType,
    string Description
);

public sealed record InstructionDescriptor(
    string Mnemonic,
    string Description,
    string ExecutionMode,
    int OperandCount,
    IReadOnlyList<InstructionOperandDescriptor> Operands,
    string LadderIlTemplate,
    string StCallTemplate
);

public sealed record SoftElemRangeDescriptor(
    string DevicePrefix,
    string NumberBase,
    string StartAddress,
    string EndAddress,
    string Description
);

public sealed record InterruptEventDescriptor(
    int EventId,
    string EventHex,
    string Name,
    bool SupportsTimerMs
);

public sealed record CpuReferencePack(
    string HardwareFile,
    bool IsH530,
    IReadOnlyList<InstructionDescriptor> Instructions,
    IReadOnlyList<SoftElemRangeDescriptor> SoftElemRanges,
    IReadOnlyList<InterruptEventDescriptor> InterruptEvents
);

public sealed record ExportedHmiTag(
    string TableName,
    string TagName,
    string DataType,
    string SoftElem,
    string ModbusAddressType,
    string ModbusAddress,
    bool Retain,
    string InitValue,
    string Comment
);

public static class InstructionAndHmiCatalog
{
    private static readonly ConcurrentDictionary<string, CpuReferencePack> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Converts IEC 61131-3 ARRAY syntax such as "ARRAY[0..9] OF INT" or "ARRAY[0..2, 0..3] OF REAL"
    /// (as well as C-style multi-bracket syntax "REAL[3][4]") into Inovance AutoShop H530 native
    /// syntax "INT[10]" / "REAL[3,4]".
    /// </summary>
    public static string NormalizeInovanceDataType(string rawType)
    {
        if (string.IsNullOrWhiteSpace(rawType))
            return "INT";

        string t = rawType.Trim();
        Match m = Regex.Match(t, @"^ARRAY\s*\[\s*([^\]]+)\s*\]\s*OF\s+(.+)$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            string dimsSpec = m.Groups[1].Value;
            string elemType = m.Groups[2].Value.Trim();
            var dimLengths = new List<int>();
            foreach (string part in dimsSpec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                Match rangeMatch = Regex.Match(part, @"^(-?\d+)\s*\.\.\s*(-?\d+)$");
                if (rangeMatch.Success &&
                    int.TryParse(rangeMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int low) &&
                    int.TryParse(rangeMatch.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int high) &&
                    high >= low)
                {
                    dimLengths.Add(high - low + 1);
                }
                else if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out int directLen) && directLen > 0)
                {
                    dimLengths.Add(directLen);
                }
                else
                {
                    throw new ArgumentException($"Invalid IEC ARRAY dimension '{part}' in type '{rawType}'. Use e.g. 'ARRAY[0..9] OF INT', 'INT[10]', or 'INT[2,3]'.");
                }
            }

            if (dimLengths.Count is < 1 or > 3)
                throw new ArgumentException($"AutoShop supports 1D to 3D arrays; got {dimLengths.Count} dimensions in '{rawType}'.");

            return $"{elemType}[{string.Join(",", dimLengths.Select(d => d.ToString(CultureInfo.InvariantCulture)))}]";
        }

        Match multiBracket = Regex.Match(t, @"^([A-Za-z_][A-Za-z0-9_]*)\s*((?:\[\s*\d+\s*\]){2,3})$");
        if (multiBracket.Success)
        {
            string elemType = multiBracket.Groups[1].Value;
            var dims = Regex.Matches(multiBracket.Groups[2].Value, @"\d+").Select(x => x.Value);
            return $"{elemType}[{string.Join(",", dims)}]";
        }

        Match commaBracket = Regex.Match(t, @"^([A-Za-z_][A-Za-z0-9_]*)\s*\[\s*(\d+(?:\s*,\s*\d+){0,2})\s*\]$");
        if (commaBracket.Success)
        {
            string elemType = commaBracket.Groups[1].Value;
            var dims = commaBracket.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries);
            return $"{elemType}[{string.Join(",", dims)}]";
        }

        return t;
    }

    public static CpuReferencePack GetOrLoadCpuReference(string autoShopDir, string requestedModel)
    {
        PlcModelDescriptor model = HcpProjectXml.ResolveModel(autoShopDir, requestedModel);
        return Cache.GetOrAdd(model.HardwareFile, _ => ParseHardwareDllResources(autoShopDir, model));
    }

    public static int ResolveInterruptEventId(string autoShopDir, XDocument hcpDoc, string? interruptEvent, int? explicitEventId)
    {
        if (explicitEventId.HasValue)
            return explicitEventId.Value;

        bool isH530 = HcpProjectXml.IsH530Document(hcpDoc);
        if (string.IsNullOrWhiteSpace(interruptEvent))
            return isH530 ? 0x0201 : 26; // Default: Timed Interrupt 1 (0x0201 on H530, Timed Interrupt 0 id=26 on H3U)

        string ev = interruptEvent.Trim();
        if (ev.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(ev[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hexVal))
            return hexVal;
        if (int.TryParse(ev, NumberStyles.Integer, CultureInfo.InvariantCulture, out int decVal))
            return decVal;

        string upper = ev.ToUpperInvariant().Replace("-", "_").Replace(" ", "");
        if (isH530)
        {
            // H530: Timed 1..4 = 0x0201..0x0204; X0..X3 Input = 0x0100..0x0103; Compare 1..16 = 0x0001..0x0010
            Match mTimed = Regex.Match(upper, @"(?:TIMED|TIMER|定时中断)_?([1-4])");
            if (mTimed.Success)
                return 0x0200 + int.Parse(mTimed.Groups[1].Value, CultureInfo.InvariantCulture);

            Match mInput = Regex.Match(upper, @"X([0-3])");
            if (mInput.Success)
                return 0x0100 + int.Parse(mInput.Groups[1].Value, CultureInfo.InvariantCulture);

            Match mCmp = Regex.Match(upper, @"(?:CMP|COMPARE|HSC|比较中断)_?(\d{1,2})");
            if (mCmp.Success && int.TryParse(mCmp.Groups[1].Value, out int cmpIdx) && cmpIdx is >= 1 and <= 16)
                return cmpIdx;

            return 0x0201;
        }
        else
        {
            // H123U (H3U/H2U/H1U): X0..X7 falling = 0..7, X0..X7 rising = 10..17, HSC 0..5 = 20..25, Timed 0..2 = 26..28, Pulse Y0..Y4 = 30..34
            Match mTimed = Regex.Match(upper, @"(?:TIMED|TIMER|定时中断)_?([0-3])");
            if (mTimed.Success)
            {
                int idx = int.Parse(mTimed.Groups[1].Value, CultureInfo.InvariantCulture);
                if (idx >= 1 && !upper.Contains("0")) idx = Math.Min(idx - 1, 2);
                return 26 + Math.Clamp(idx, 0, 2);
            }
            Match mInRise = Regex.Match(upper, @"X([0-7]).*(?:RISE|RISING|UP|上升)");
            if (mInRise.Success)
                return 10 + int.Parse(mInRise.Groups[1].Value, CultureInfo.InvariantCulture);
            Match mInFall = Regex.Match(upper, @"X([0-7])");
            if (mInFall.Success)
                return int.Parse(mInFall.Groups[1].Value, CultureInfo.InvariantCulture);
            Match mHsc = Regex.Match(upper, @"(?:HSC|高速计数)_?([0-5])");
            if (mHsc.Success)
                return 20 + int.Parse(mHsc.Groups[1].Value, CultureInfo.InvariantCulture);

            return 26;
        }
    }

    public static object SearchInstructionsAndSystemCatalog(
        string autoShopDir,
        string requestedModel,
        string? query,
        string? category,
        int limit)
    {
        PlcModelDescriptor model = HcpProjectXml.ResolveModel(autoShopDir, requestedModel);
        CpuReferencePack pack = GetOrLoadCpuReference(autoShopDir, requestedModel);
        int maxItems = Math.Clamp(limit <= 0 ? 25 : limit, 1, 200);
        string q = (query ?? "").Trim();
        string cat = (category ?? "all").Trim().ToLowerInvariant();

        IEnumerable<InstructionDescriptor> insFiltered = pack.Instructions;
        if (!string.IsNullOrEmpty(q))
        {
            insFiltered = insFiltered
                .Select(ins => (Ins: ins, Score: ScoreInstructionMatch(ins, q)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Ins.Mnemonic.Length)
                .Select(x => x.Ins);
        }

        var matchedInstructions = (cat is "all" or "instruction" or "instructions" or "motion" or "mc")
            ? insFiltered
                .Where(i => cat is not ("motion" or "mc") || i.Mnemonic.StartsWith("MC_", StringComparison.OrdinalIgnoreCase) || i.Description.Contains("轴") || i.Description.Contains("定位") || i.Description.Contains("脉冲"))
                .Take(maxItems)
                .ToList()
            : new List<InstructionDescriptor>();

        var systemDataTypes = (cat is "all" or "sys_type" or "datatype" or "system")
            ? SearchSystemXmlTypes(autoShopDir, q, Math.Min(maxItems, 20))
            : Array.Empty<object>();

        var systemVars = (cat is "all" or "sys_var" or "sysvar" or "system")
            ? SearchSystemXmlVars(autoShopDir, q, Math.Min(maxItems, 20))
            : Array.Empty<object>();

        var localModules = (cat is "all" or "module" or "modules" or "gl20")
            ? HardwareAndMotionConfig.LoadLocalModuleCatalog(autoShopDir)
                .Where(m => string.IsNullOrEmpty(q) ||
                            m.NormalizedName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            m.DescriptionCn.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                            m.DescriptionEn.Contains(q, StringComparison.OrdinalIgnoreCase))
                .Take(Math.Min(maxItems, 25))
                .Select(m => (object)new
                {
                    id = m.Id,
                    model = m.NormalizedName,
                    powerMa = m.PowerMa,
                    descriptionCn = m.DescriptionCn,
                    descriptionEn = m.DescriptionEn
                })
                .ToArray()
            : Array.Empty<object>();

        return new
        {
            ok = true,
            model = model.DisplayAlias,
            gcmModal = model.GcmModal,
            hardwareFile = model.HardwareFile,
            architecture = model.IsH530Architecture ? "H530" : "H123U",
            query = q,
            totalInstructionsInCpu = pack.Instructions.Count,
            matchedInstructionCount = matchedInstructions.Count,
            instructions = matchedInstructions,
            softElementRanges = (cat is "all" or "device" or "soft_elem" or "address") ? pack.SoftElemRanges : Array.Empty<SoftElemRangeDescriptor>(),
            interruptEvents = (cat is "all" or "interrupt" or "int") ? pack.InterruptEvents : Array.Empty<InterruptEventDescriptor>(),
            systemDataTypes,
            systemVariables = systemVars,
            localExpansionModules = localModules
        };
    }

    private static int ScoreInstructionMatch(InstructionDescriptor ins, string q)
    {
        if (ins.Mnemonic.Equals(q, StringComparison.OrdinalIgnoreCase)) return 100;
        if (ins.Mnemonic.StartsWith(q, StringComparison.OrdinalIgnoreCase)) return 80;
        if (ins.Mnemonic.Contains(q, StringComparison.OrdinalIgnoreCase)) return 60;
        if (ins.Description.Contains(q, StringComparison.OrdinalIgnoreCase)) return 40;
        if (ins.Operands.Any(o => o.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || o.Description.Contains(q, StringComparison.OrdinalIgnoreCase)))
            return 20;
        return 0;
    }

    private static CpuReferencePack ParseHardwareDllResources(string autoShopDir, PlcModelDescriptor model)
    {
        string dllPath = Path.Combine(autoShopDir, "device", model.HardwareFile);
        if (!File.Exists(dllPath))
            return new CpuReferencePack(model.HardwareFile, model.IsH530Architecture, [], [], []);

        byte[] raw = File.ReadAllBytes(dllPath);
        var instructions = new List<InstructionDescriptor>();
        var softRanges = new List<SoftElemRangeDescriptor>();
        var interrupts = new List<InterruptEventDescriptor>();

        // 1. Extract <HARDWAREDEF>...</HARDWAREDEF>
        string? hwXml = ExtractEmbeddedXmlBlock(raw, "<HARDWAREDEF>", "</HARDWAREDEF>");
        if (!string.IsNullOrEmpty(hwXml))
        {
            try
            {
                XDocument hwDoc = XDocument.Parse(SanitizeVendorXml(hwXml!));
                XElement? intTable = hwDoc.Descendants("IntTable").FirstOrDefault();
                if (intTable != null)
                {
                    foreach (XElement intElem in intTable.Elements("Int"))
                    {
                        string desc = intElem.Element("Description")?.Value?.Trim() ?? "";
                        string inUse = intElem.Element("InUse")?.Value?.Trim() ?? "1";
                        if (inUse == "0" || desc == "保留") continue;

                        string? baseCodeStr = intElem.Element("IntBaseCode")?.Value?.Trim();
                        if (!string.IsNullOrEmpty(baseCodeStr))
                        {
                            int baseCode = baseCodeStr.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                                ? int.Parse(baseCodeStr[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                                : int.Parse(baseCodeStr, CultureInfo.InvariantCulture);
                            int start = int.TryParse(intElem.Element("start")?.Value, out int s) ? s : 0;
                            int end = int.TryParse(intElem.Element("end")?.Value, out int e) ? e : start;
                            for (int k = start; k <= end; k++)
                            {
                                int code = baseCode + k;
                                string name = desc.Contains("%o", StringComparison.Ordinal)
                                    ? desc.Replace("%o", Convert.ToString(k, 8))
                                    : desc.Replace("%d", k.ToString(CultureInfo.InvariantCulture));
                                interrupts.Add(new InterruptEventDescriptor(code, $"0x{code:X4}", name, baseCode == 0x0200));
                            }
                        }
                        else if (int.TryParse(intElem.Attribute("id")?.Value, out int h123Id))
                        {
                            interrupts.Add(new InterruptEventDescriptor(
                                h123Id,
                                $"0x{h123Id:X2}",
                                desc,
                                desc.Contains("定时", StringComparison.Ordinal)));
                        }
                    }
                }

                foreach (XElement elem in hwDoc.Descendants("Element"))
                {
                    string name = elem.Attribute("name")?.Value?.Trim() ?? elem.Element("Name")?.Value?.Trim() ?? "";
                    string start = elem.Element("Start")?.Value?.Trim() ?? elem.Attribute("start")?.Value?.Trim() ?? "";
                    string end = elem.Element("End")?.Value?.Trim() ?? elem.Attribute("end")?.Value?.Trim() ?? "";
                    string sys = elem.Element("System")?.Value?.Trim() ?? "";
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(end))
                    {
                        bool isOct = name is "X" or "Y";
                        softRanges.Add(new SoftElemRangeDescriptor(
                            name,
                            isOct ? "Octal (0..7, 10..17)" : "Decimal",
                            $"{name}{(string.IsNullOrEmpty(start) ? "0" : start)}",
                            $"{name}{end}",
                            sys));
                    }
                }
            }
            catch
            {
                // Fallback defaults if vendor XML contains quirks
            }
        }

        if (softRanges.Count == 0)
        {
            if (model.IsH530Architecture)
            {
                softRanges.AddRange([
                    new("X", "Octal (X0..X7, X10..X17)", "X0", "X1777", "物理数字量输入 (八进制)"),
                    new("Y", "Octal (Y0..Y7, Y10..Y17)", "Y0", "Y1777", "物理数字量输出 (八进制)"),
                    new("M", "Decimal", "M0", "M7999", "内部辅助继电器"),
                    new("B", "Decimal", "B0", "B32767", "扩展位软元件"),
                    new("S", "Decimal", "S0", "S4095", "步进状态继电器"),
                    new("D", "Decimal", "D0", "D7999", "16位数据寄存器 (支持双字/浮点)"),
                    new("R", "Decimal", "R0", "R32767", "扩展数据寄存器")
                ]);
            }
            else
            {
                softRanges.AddRange([
                    new("X", "Octal (X0..X7, X10..X17)", "X0", "X377", "物理数字量输入 (八进制)"),
                    new("Y", "Octal (Y0..Y7, Y10..Y17)", "Y0", "Y377", "物理数字量输出 (八进制)"),
                    new("M", "Decimal", "M0", "M7679", "内部辅助继电器 (M8000常ON, M8002上电脉冲)"),
                    new("S", "Decimal", "S0", "S4095", "状态继电器"),
                    new("T", "Decimal", "T0", "T511", "定时器 (T0..T199: 100ms; T200..T245: 10ms)"),
                    new("C", "Decimal", "C0", "C255", "计数器"),
                    new("D", "Decimal", "D0", "D7999", "数据寄存器"),
                    new("R", "Decimal", "R0", "R32767", "扩展文件寄存器")
                ]);
            }
        }

        // 2. Extract <INSTRUCTION_DESC>...</INSTRUCTION_DESC>
        string? insXml = ExtractEmbeddedXmlBlock(raw, "<INSTRUCTION_DESC>", "</INSTRUCTION_DESC>");
        if (!string.IsNullOrEmpty(insXml))
        {
            // Parse each instruction node reliably via regex + XElement so single malformed vendor nodes never abort the whole catalog
            var nodeMatches = Regex.Matches(insXml!, @"<([A-Za-z_][A-Za-z0-9_]*)\s*>\s*<name>.*?</\1>", RegexOptions.Singleline);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (Match m in nodeMatches)
            {
                try
                {
                    XElement el = XElement.Parse(SanitizeVendorXml(m.Value));
                    string mnem = el.Element("name")?.Value?.Trim() ?? el.Name.LocalName;
                    if (string.IsNullOrEmpty(mnem) || !seen.Add(mnem))
                        continue;

                    string desc = (el.Element("desc")?.Value ?? "").Replace("\\n", " ").Replace("\r", " ").Replace("\n", " ").Trim();
                    string execMode = el.Element("exec_mode")?.Value?.Trim() ?? "RungIn";
                    var operands = new List<InstructionOperandDescriptor>();

                    int idx = 0;
                    foreach (XElement opEl in el.Elements("operand"))
                    {
                        string opName = opEl.Element("name")?.Value?.Trim() ?? $"Op{idx + 1}";
                        string opDesc = (opEl.Element("desc")?.Value ?? "").Replace("\\n", " ").Replace("\r", " ").Replace("\n", " ").Trim();
                        int dtCode = int.TryParse(opEl.Element("data_type")?.Value, out int dtc) ? dtc : 0;
                        int ioCode = int.TryParse(opEl.Element("io_type")?.Value, out int ioc) ? ioc : 0;
                        int paramType = int.TryParse(opEl.Element("param_type")?.Value, out int ptc) ? ptc : 0;

                        string dtStr = MapInsDataType(dtCode, paramType, opName);
                        string dirStr = ioCode switch
                        {
                            1 => "OUT",
                            2 => "IN_OUT",
                            _ => "IN"
                        };
                        operands.Add(new InstructionOperandDescriptor(idx++, opName, dirStr, dtStr, opDesc));
                    }

                    string ldTpl = BuildLadderIlTemplate(mnem, operands);
                    string stTpl = BuildStCallTemplate(mnem, execMode, operands, model.IsH530Architecture);
                    instructions.Add(new InstructionDescriptor(mnem, desc, execMode, operands.Count, operands, ldTpl, stTpl));
                }
                catch
                {
                    // Skip individual malformed vendor XML entry
                }
            }
        }

        return new CpuReferencePack(model.HardwareFile, model.IsH530Architecture, instructions, softRanges, interrupts);
    }

    private static string MapInsDataType(int dtCode, int paramType, string opName)
    {
        if (paramType == 1 || opName.Equals("Axis", StringComparison.OrdinalIgnoreCase))
            return "AXIS_REF (Configured Axis Name / AxisId)";
        if (opName is "PT" or "ET" && dtCode == 16)
            return "DINT / TIME (ms, e.g. K1500 or DINT var)";

        return dtCode switch
        {
            1 => "BOOL",
            2 => "BYTE / SINT (8-bit)",
            4 => "INT (16-bit)",
            8 => "UINT / WORD (16-bit)",
            16 => "DINT / DWORD (32-bit)",
            32 => "REAL (32-bit float)",
            64 => "LREAL (64-bit float)",
            36 or 52 or 60 => "ANY_NUM (INT/DINT/REAL)",
            _ when (dtCode & 32) != 0 => "REAL",
            _ when (dtCode & 16) != 0 => "DINT",
            _ when (dtCode & 4) != 0 => "INT",
            _ when (dtCode & 8) != 0 => "WORD / UINT",
            _ when (dtCode & 1) != 0 => "BOOL",
            _ => $"TYPE_0x{dtCode:X}"
        };
    }

    private static string BuildLadderIlTemplate(string mnem, IReadOnlyList<InstructionOperandDescriptor> ops)
    {
        if (ops.Count == 0)
            return $"LD M8000\n{mnem}";
        string args = string.Join(" ", ops.Select(o => $"<{o.Name}>"));
        return $"LD <EnableCond>\n{mnem} {args}";
    }

    private static string BuildStCallTemplate(string mnem, string execMode, IReadOnlyList<InstructionOperandDescriptor> ops, bool isH530)
    {
        if (!isH530)
            return "(H123U architecture supports Ladder Diagram only)";

        var parts = new List<string>();
        if (execMode.Equals("Enable", StringComparison.OrdinalIgnoreCase) && !ops.Any(o => o.Name.Equals("Enable", StringComparison.OrdinalIgnoreCase)))
            parts.Add("Enable := <bEnable>");
        else if (execMode.Equals("Execute", StringComparison.OrdinalIgnoreCase) && !ops.Any(o => o.Name.Equals("Execute", StringComparison.OrdinalIgnoreCase)))
            parts.Add("Execute := <bTrigger>");

        foreach (var o in ops)
        {
            string op = o.Direction == "OUT" ? "=>" : ":=";
            parts.Add($"{o.Name} {op} <{o.Name}>");
        }
        return $"{mnem}({string.Join(", ", parts)});";
    }

    private static object[] SearchSystemXmlTypes(string autoShopDir, string query, int maxItems)
    {
        string p = Path.Combine(autoShopDir, "xml", "SysDataTypeDef.xml");
        if (!File.Exists(p)) return Array.Empty<object>();
        try
        {
            XDocument doc = XDocument.Parse(File.ReadAllText(p, HcppContainer.GbkEncoding));
            var results = new List<object>();
            foreach (XElement dt in doc.Root?.Elements() ?? Enumerable.Empty<XElement>())
            {
                string name = dt.Attribute("Name")?.Value ?? dt.Attribute("name")?.Value ?? dt.Name.LocalName;
                string comment = dt.Attribute("Comment")?.Value ?? dt.Attribute("desc")?.Value ?? "";
                if (!string.IsNullOrEmpty(query) &&
                    !name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !comment.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                var fields = dt.Elements()
                    .Take(16)
                    .Select(f => new
                    {
                        name = f.Attribute("Name")?.Value ?? f.Attribute("name")?.Value ?? f.Name.LocalName,
                        dataType = f.Attribute("DataType")?.Value ?? f.Attribute("type")?.Value ?? "",
                        comment = f.Attribute("Comment")?.Value ?? f.Attribute("desc")?.Value ?? ""
                    })
                    .ToArray();

                results.Add(new { name, comment, fields });
                if (results.Count >= maxItems) break;
            }
            return results.ToArray();
        }
        catch
        {
            return Array.Empty<object>();
        }
    }

    private static object[] SearchSystemXmlVars(string autoShopDir, string query, int maxItems)
    {
        string p = Path.Combine(autoShopDir, "xml", "SysVarDef.xml");
        if (!File.Exists(p)) return Array.Empty<object>();
        try
        {
            XDocument doc = XDocument.Parse(File.ReadAllText(p, HcppContainer.GbkEncoding));
            var results = new List<object>();
            foreach (XElement v in doc.Descendants("Var"))
            {
                string name = v.Attribute("Name")?.Value ?? v.Attribute("name")?.Value ?? "";
                string dt = v.Attribute("DataType")?.Value ?? v.Attribute("type")?.Value ?? "";
                string comment = v.Attribute("Comment")?.Value ?? v.Attribute("desc")?.Value ?? "";
                if (string.IsNullOrEmpty(name)) continue;
                if (!string.IsNullOrEmpty(query) &&
                    !name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !dt.Contains(query, StringComparison.OrdinalIgnoreCase) &&
                    !comment.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;

                results.Add(new { name, dataType = dt, comment });
                if (results.Count >= maxItems) break;
            }
            return results.ToArray();
        }
        catch
        {
            return Array.Empty<object>();
        }
    }

    private static string? ExtractEmbeddedXmlBlock(byte[] raw, string openTag, string closeTag)
    {
        byte[] openBytes = Encoding.ASCII.GetBytes(openTag);
        byte[] closeBytes = Encoding.ASCII.GetBytes(closeTag);

        int start = raw.AsSpan().IndexOf(openBytes);
        if (start < 0) return null;
        int relEnd = raw.AsSpan(start).IndexOf(closeBytes);
        if (relEnd < 0) return null;

        int totalLen = relEnd + closeBytes.Length;
        return HcppContainer.GbkEncoding.GetString(raw, start, totalLen);
    }

    private static string SanitizeVendorXml(string xml) =>
        Regex.Replace(xml, @"&(?!amp;|lt;|gt;|quot;|apos;|#)", "&amp;");

    // =========================================================================
    // HMI TAG EXPORT (WEINTEK EASYBUILDER PRO / INOTOUCHPAD / AUTOSHOP CSV / JSON)
    // =========================================================================

    public static (string FormattedContent, IReadOnlyList<ExportedHmiTag> Tags) FormatHmiExport(
        IReadOnlyList<ExportedHmiTag> rawTags,
        string format,
        string plcDeviceName,
        bool onlyMappedOrHmi)
    {
        var filtered = onlyMappedOrHmi
            ? rawTags.Where(t => !string.IsNullOrEmpty(t.SoftElem) ||
                                 t.TableName.Contains("HMI", StringComparison.OrdinalIgnoreCase) ||
                                 t.TagName.StartsWith("hmi", StringComparison.OrdinalIgnoreCase) ||
                                 t.TagName.StartsWith("g_", StringComparison.OrdinalIgnoreCase))
                     .ToList()
            : rawTags.ToList();

        string fmt = (format ?? "ebpro_csv").Trim().ToLowerInvariant();
        if (fmt is "ebpro" or "ebpro_csv" or "weintek")
        {
            var sb = new StringBuilder();
            // Weintek EasyBuilder Pro Standard Tag CSV Header:
            // TagName,DeviceName,AddressType,Address,Comment,DataFormat
            foreach (ExportedHmiTag t in filtered)
            {
                string addrType = !string.IsNullOrEmpty(t.SoftElem) ? SplitAlphaPrefix(t.SoftElem, out _) : t.ModbusAddressType;
                string addrNum = !string.IsNullOrEmpty(t.SoftElem) ? SplitNumericPart(t.SoftElem) : t.ModbusAddress;
                if (string.IsNullOrEmpty(addrType))
                {
                    addrType = "Symbolic";
                    addrNum = t.TagName;
                }
                string ebFormat = MapEbProDataFormat(t.DataType);
                sb.AppendLine($"{CsvEscape(t.TagName)},{CsvEscape(plcDeviceName)},{CsvEscape(addrType)},{CsvEscape(addrNum)},{CsvEscape(t.Comment)},{CsvEscape(ebFormat)}");
            }
            return (sb.ToString(), filtered);
        }

        if (fmt is "autoshop_csv" or "inotouch" or "inotouch_csv" or "csv")
        {
            var sb = new StringBuilder();
            sb.AppendLine("TableName,TagName,DataType,SoftElem,ModbusType,ModbusAddress,Retain,InitValue,Comment");
            foreach (ExportedHmiTag t in filtered)
            {
                sb.AppendLine(string.Join(",",
                    CsvEscape(t.TableName),
                    CsvEscape(t.TagName),
                    CsvEscape(t.DataType),
                    CsvEscape(t.SoftElem),
                    CsvEscape(t.ModbusAddressType),
                    CsvEscape(t.ModbusAddress),
                    t.Retain ? "TRUE" : "FALSE",
                    CsvEscape(t.InitValue),
                    CsvEscape(t.Comment)));
            }
            return (sb.ToString(), filtered);
        }

        return ("", filtered);
    }

    public static (string ModbusType, string ModbusAddr) ComputeInovanceModbusMapping(string softElem, bool isH530)
    {
        if (string.IsNullOrWhiteSpace(softElem))
            return ("", "");

        string prefix = SplitAlphaPrefix(softElem.Trim().ToUpperInvariant(), out string numPart);
        if (string.IsNullOrEmpty(prefix) || string.IsNullOrEmpty(numPart))
            return ("", "");

        if (prefix is "X" or "Y")
        {
            try
            {
                int octVal = Convert.ToInt32(numPart, 8);
                // Inovance standard Modbus mapping: X -> 1x / 0xF800, Y -> 0x / 0xFC00 (1-based 0x/1x display)
                return prefix == "X"
                    ? ("1x", (octVal + 1).ToString(CultureInfo.InvariantCulture))
                    : ("0x", (0xFC00 + octVal + 1).ToString(CultureInfo.InvariantCulture));
            }
            catch
            {
                return ("", "");
            }
        }

        if (!int.TryParse(numPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int addr))
            return ("", "");

        return prefix switch
        {
            "M" => ("0x", (addr + 1).ToString(CultureInfo.InvariantCulture)),
            "B" => ("0x", (0x3000 + addr + 1).ToString(CultureInfo.InvariantCulture)),
            "S" => ("0x", (0xE000 + addr + 1).ToString(CultureInfo.InvariantCulture)),
            "D" => ("4x", (addr + 1).ToString(CultureInfo.InvariantCulture)),
            "R" => ("4x", (0x3000 + addr + 1).ToString(CultureInfo.InvariantCulture)),
            _ => ("", "")
        };
    }

    public static string AdvanceSoftElemAddress(string baseSoftElem, int bitOffset)
    {
        if (string.IsNullOrWhiteSpace(baseSoftElem) || bitOffset <= 0)
            return baseSoftElem;

        string prefix = SplitAlphaPrefix(baseSoftElem.Trim().ToUpperInvariant(), out string numPart);
        if (prefix is "X" or "Y")
        {
            try
            {
                int pt = Convert.ToInt32(numPart, 8) + bitOffset;
                return prefix + Convert.ToString(pt, 8);
            }
            catch { return ""; }
        }

        if (!int.TryParse(numPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int num))
            return "";

        if (prefix is "M" or "B" or "S")
            return $"{prefix}{num + bitOffset}";

        if (prefix is "D" or "R")
            return $"{prefix}{num + (bitOffset / 16)}";

        return "";
    }

    public static int EstimatePrimitiveBitLength(string dataType)
    {
        string u = dataType.Trim().ToUpperInvariant();
        return u switch
        {
            "BOOL" or "BIT" => 1,
            "BYTE" or "SINT" or "USINT" => 16, // word-aligned in D/R registers
            "INT" or "UINT" or "WORD" => 16,
            "DINT" or "UDINT" or "DWORD" or "REAL" or "TIME" => 32,
            "LINT" or "ULINT" or "LWORD" or "LREAL" => 64,
            _ when u.StartsWith("STRING", StringComparison.Ordinal) => 32 * 8,
            _ => 16
        };
    }

    private static string MapEbProDataFormat(string dataType)
    {
        string u = dataType.Trim().ToUpperInvariant();
        int br = u.IndexOf('[');
        if (br > 0 && !u.StartsWith("STRING", StringComparison.Ordinal))
            u = u[..br];
        return u switch
        {
            "BOOL" or "BIT" => "Bit",
            "INT" => "16-bit Signed",
            "UINT" or "WORD" => "16-bit Unsigned",
            "DINT" => "32-bit Signed",
            "UDINT" or "DWORD" => "32-bit Unsigned",
            "REAL" => "32-bit Float",
            "LREAL" => "64-bit Float",
            _ when u.StartsWith("STRING", StringComparison.Ordinal) => "ASCII",
            _ => "16-bit Signed"
        };
    }

    private static string SplitAlphaPrefix(string s, out string rest)
    {
        int i = 0;
        while (i < s.Length && char.IsLetter(s[i])) i++;
        rest = s[i..];
        return s[..i];
    }

    private static string SplitNumericPart(string s)
    {
        SplitAlphaPrefix(s, out string rest);
        return rest;
    }

    private static string CsvEscape(string? val)
    {
        if (string.IsNullOrEmpty(val)) return "";
        if (val.Contains(',') || val.Contains('"') || val.Contains('\n') || val.Contains('\r'))
            return "\"" + val.Replace("\"", "\"\"") + "\"";
        return val;
    }
}
