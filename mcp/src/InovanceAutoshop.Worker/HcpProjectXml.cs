using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace InovanceAutoshop.Worker;

public sealed record PlcModelDescriptor(
    string SeriesName,
    string GcmModal,
    string DisplayAlias,
    string HardwareFile,
    bool IsH530Architecture,
    int DefaultCapabilitySteps,
    string Description
);

public sealed record HcpFileRecord(
    int Id,
    int FileType,
    int ProgType,
    string Caption,
    string Alias,
    string FileName,
    int PouId,
    string CreateTime,
    string LastModifyTime,
    string FileDesc,
    int TimerMs = 0
);

public static class HcpProjectXml
{
    private static readonly byte[] HcpKey = Encoding.ASCII.GetBytes("SclSoftware");

    public static string DecryptHcpBytes(ReadOnlySpan<byte> raw)
    {
        if (raw.Length >= 2 && raw[0] == (byte)'<' && raw[1] == 0)
            return Encoding.Unicode.GetString(raw).TrimStart('\uFEFF').TrimEnd('\0');
        if (raw.Length >= 4 && raw[0] == 0xFF && raw[1] == 0xFE && raw[2] == (byte)'<')
            return Encoding.Unicode.GetString(raw).TrimStart('\uFEFF').TrimEnd('\0');

        byte[] dec = new byte[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            int x = raw[i] ^ ((i % 2 == 0) ? (i & 0xFF) : 0);
            dec[i] = (byte)((x - HcpKey[(i + 1) % HcpKey.Length]) & 0xFF);
        }
        return Encoding.Unicode.GetString(dec).TrimStart('\uFEFF').TrimEnd('\0');
    }

    public static byte[] EncryptHcpXml(string xmlText)
    {
        if (!xmlText.StartsWith('\uFEFF'))
            xmlText = "\uFEFF" + xmlText;

        byte[] plain = Encoding.Unicode.GetBytes(xmlText);
        byte[] enc = new byte[plain.Length];
        for (int i = 0; i < plain.Length; i++)
        {
            int x = (plain[i] + HcpKey[(i + 1) % HcpKey.Length]) & 0xFF;
            enc[i] = (byte)(x ^ ((i % 2 == 0) ? (i & 0xFF) : 0));
        }
        return enc;
    }

    public static XDocument LoadHcp(string hcpPath)
    {
        byte[] raw = File.ReadAllBytes(hcpPath);
        string xml = DecryptHcpBytes(raw);
        return XDocument.Parse(xml);
    }

    public static string SerializeHcpDocument(XDocument doc)
    {
        string body = System.Text.RegularExpressions.Regex.Replace(
            doc.ToString(),
            @"<([A-Za-z0-9_]+)\s*/>",
            "<$1></$1>");
        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + body + "\r\n";
    }

    public static void SaveHcp(XDocument doc, string hcpPath)
    {
        RecalculateMaxCounters(doc);
        File.WriteAllBytes(hcpPath, EncryptHcpXml(SerializeHcpDocument(doc)));
    }

    public static string WritePlainTempXmlForQueryer(XDocument doc, string hcpPath, bool filterUnboundH123Interrupts = false)
    {
        XDocument copy = new(doc);
        if (filterUnboundH123Interrupts)
        {
            copy.Root?.Elements("file")
                .Where(e => e.Element("ProgType")?.Value?.Trim() == "2" && e.Element("POUID")?.Value?.Trim() == "-1")
                .Remove();
        }
        string tempXmlPath = hcpPath + ".xml";
        File.WriteAllText(tempXmlPath, SerializeHcpDocument(copy), Encoding.Unicode);
        return tempXmlPath;
    }

    public static string FormatTimestamp(DateTime? dt = null) =>
        (dt ?? DateTime.Now).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public static XElement MakeFileNode(
        int id,
        int fileType,
        int progType,
        string caption,
        string fileName,
        int pouId,
        string? timestamp = null,
        string fileDesc = "",
        int timerMs = 0)
    {
        string ts = timestamp ?? FormatTimestamp();
        return new XElement("file",
            new XAttribute("id", id),
            new XElement("FileType", fileType),
            new XElement("ProgType", progType),
            new XElement("Author", ""),
            new XElement("Caption", caption),
            new XElement("Alias", caption),
            new XElement("CreateTime", ts),
            new XElement("FileName", fileName),
            new XElement("LastModifyTime", ts),
            new XElement("FileDesc", fileDesc),
            new XElement("POUID", pouId),
            new XElement("Timer", timerMs),
            new XElement("Encrypted", 0),
            new XElement("SysSTFunc", 0),
            new XElement("StbParentID", 0),
            new XElement("nStbRow", -1),
            new XElement("nStbCol", -1)
        );
    }

    public static XDocument CreateCleanProjectDocument(
        PlcModelDescriptor model,
        string projectDescription,
        string autoShopVersion,
        string? timestamp = null,
        string projectName = "Project")
    {
        string ts = timestamp ?? FormatTimestamp();
        string fullAsVer = autoShopVersion.StartsWith("AutoShop", StringComparison.OrdinalIgnoreCase)
            ? autoShopVersion
            : $"AutoShop V{autoShopVersion}";

        var historyNode = new XElement("historyversions",
            new XElement("v0",
                new XElement("projnameex", string.IsNullOrWhiteSpace(projectName) ? "Project" : projectName),
                new XElement("asversion", fullAsVer),
                new XElement("date", ts),
                new XElement("operate", "创建"),
                new XElement("lasttime", ts)));

        var root = new XElement("project",
            new XElement("Version", 1),
            new XElement("ProjectDesc", projectDescription ?? ""),
            new XElement("DefaultEditor", 0),
            new XElement("GCMModal", model.GcmModal),
            new XElement("CPUVersion", "RT1.0"),
            new XElement("Capbility", model.DefaultCapabilitySteps),
            new XElement("MaxFileID", 20),
            new XElement("MaxSubID", 1),
            new XElement("MaxIntID", 0),
            new XElement("MaxMCID", 0),
            new XElement("MaxCncID", 0),
            new XElement("HardwareFile", model.HardwareFile),
            new XElement("historycount", 1),
            historyNode,
            new XElement("TscFile", ""),
            new XElement("AuthorityType", 0),
            new XElement("AuthorityCode", ""),
            new XElement("VarAllocVersion", model.IsH530Architecture ? 1 : 0),
            new XElement("ProjVersion", fullAsVer),
            new XElement("ProjPassword", ""),
            new XElement("ProjEncodingFormat", "GB2312"),
            new XElement("HCPFileVer", 1)
        );

        if (model.IsH530Architecture)
        {
            root.Add(
                MakeFileNode(1, 1, 0, "MAIN", "MAIN.LD", 0, ts),
                MakeFileNode(2, 47, 3, "功能块实例", "功能块实例.fbi", -1, ts),
                MakeFileNode(3, 59, 3, "FCInstTbl", "FCInstTbl.fci", -1, ts),
                MakeFileNode(4, 30, 3, "MainVar", "MainVar.gvt", -1, ts),
                MakeFileNode(5, 5, 3, "系统参数", "Config.sdt", -1, ts),
                MakeFileNode(6, 3, 3, "符号表", "VarList.gdt", -1, ts),
                MakeFileNode(7, 57, 3, "软元件位注释表", "ElemBitComm.gdtx", -1, ts),
                MakeFileNode(8, 7, 3, "交叉引用表", "CrossTable.crs", -1, ts),
                MakeFileNode(9, 39, 3, "元件使用表", "ElemUseInfo.esi", -1, ts),
                MakeFileNode(10, 41, 3, "MAIN", "MAIN.mon", -1, ts),
                MakeFileNode(11, 25, 3, "Port Comm Param", "PortConfig.cfg", -1, ts),
                MakeFileNode(12, 54, 3, "", "varid.vid", -1, ts)
            );
        }
        else
        {
            root.Add(
                MakeFileNode(1, 1, 0, "MAIN", "MAIN.LD", 0, ts),
                MakeFileNode(2, 3, 3, "符号表", "VarList.gdt", -1, ts),
                MakeFileNode(3, 6, 3, "MAIN", "MAIN.mon", -1, ts),
                MakeFileNode(4, 5, 3, "系统参数", "Config.sdt", -1, ts),
                MakeFileNode(5, 7, 3, "交叉引用表", "CrossTable.crs", -1, ts),
                MakeFileNode(6, 8, 3, "变频器连接表", "DeviceTable.dev", -1, ts),
                MakeFileNode(7, 9, 3, "元件使用表", "ElemUseInfo.esi", -1, ts),
                MakeFileNode(8, 25, 3, "Port Comm Param", "PortConfig.cfg", -1, ts)
            );
        }

        var doc = new XDocument(new XDeclaration("1.0", "UTF-16", null), root);
        RecalculateMaxCounters(doc);
        return doc;
    }

    public static List<HcpFileRecord> GetFileRecords(XDocument doc)
    {
        var list = new List<HcpFileRecord>();
        if (doc.Root == null) return list;

        foreach (XElement e in doc.Root.Elements("file"))
        {
            int id = ParseInt(e.Attribute("id")?.Value, 0);
            int ft = ParseInt(e.Element("FileType")?.Value, 0);
            int pt = ParseInt(e.Element("ProgType")?.Value, 3);
            string cap = e.Element("Caption")?.Value?.Trim() ?? "";
            string alias = e.Element("Alias")?.Value?.Trim() ?? cap;
            string fn = e.Element("FileName")?.Value?.Trim() ?? "";
            int pouId = ParseInt(e.Element("POUID")?.Value, -1);
            string ct = e.Element("CreateTime")?.Value?.Trim() ?? "";
            string mt = e.Element("LastModifyTime")?.Value?.Trim() ?? "";
            string desc = e.Element("FileDesc")?.Value?.Trim() ?? "";
            int timerMs = ParseInt(e.Element("Timer")?.Value, 0);
            list.Add(new HcpFileRecord(id, ft, pt, cap, alias, fn, pouId, ct, mt, desc, timerMs));
        }
        return list;
    }

    public static HcpFileRecord UpsertFileNode(
        XDocument doc,
        int fileType,
        int progType,
        string caption,
        string fileName,
        int? explicitPouId = null,
        string fileDesc = "",
        int? timerMs = null)
    {
        XElement root = doc.Root ?? throw new InvalidOperationException("Invalid .hcp XML root.");
        string ts = FormatTimestamp();

        XElement? existing = root.Elements("file").FirstOrDefault(e =>
            string.Equals(e.Element("FileName")?.Value?.Trim(), fileName, StringComparison.OrdinalIgnoreCase) ||
            (ParseInt(e.Element("FileType")?.Value, -1) == fileType &&
             !string.IsNullOrEmpty(caption) &&
             string.Equals(e.Element("Caption")?.Value?.Trim(), caption, StringComparison.OrdinalIgnoreCase)));

        if (existing != null)
        {
            SetChild(existing, "FileType", fileType.ToString(CultureInfo.InvariantCulture));
            SetChild(existing, "ProgType", progType.ToString(CultureInfo.InvariantCulture));
            SetChild(existing, "Caption", caption);
            SetChild(existing, "Alias", caption);
            SetChild(existing, "FileName", fileName);
            SetChild(existing, "LastModifyTime", ts);
            if (!string.IsNullOrEmpty(fileDesc))
                SetChild(existing, "FileDesc", fileDesc);
            if (explicitPouId.HasValue)
                SetChild(existing, "POUID", explicitPouId.Value.ToString(CultureInfo.InvariantCulture));
            if (timerMs.HasValue)
                SetChild(existing, "Timer", timerMs.Value.ToString(CultureInfo.InvariantCulture));

            RecalculateMaxCounters(doc);
            return new HcpFileRecord(
                ParseInt(existing.Attribute("id")?.Value, 0),
                fileType,
                progType,
                caption,
                caption,
                fileName,
                ParseInt(existing.Element("POUID")?.Value, -1),
                existing.Element("CreateTime")?.Value ?? ts,
                ts,
                fileDesc,
                ParseInt(existing.Element("Timer")?.Value, 0));
        }

        int nextId = root.Elements("file")
            .Select(e => ParseInt(e.Attribute("id")?.Value, 0))
            .DefaultIfEmpty(0)
            .Max() + 1;

        int pouId;
        if (explicitPouId.HasValue)
        {
            pouId = explicitPouId.Value;
        }
        else if (progType == 1)
        {
            var usedSubIds = root.Elements("file")
                .Where(e => ParseInt(e.Element("ProgType")?.Value, -1) == 1)
                .Select(e => ParseInt(e.Element("POUID")?.Value, -1))
                .Where(v => v >= 0)
                .ToHashSet();

            bool isH530 = IsH530Document(doc);
            pouId = 0;
            if (!isH530 && TryExtractTrailingInt(caption, out int parsedNum))
                pouId = parsedNum;
            while (usedSubIds.Contains(pouId))
                pouId++;
        }
        else if (progType == 0)
        {
            pouId = 0;
        }
        else
        {
            pouId = -1;
        }

        int resolvedTimer = timerMs ?? 0;
        XElement node = MakeFileNode(nextId, fileType, progType, caption, fileName, pouId, ts, fileDesc, resolvedTimer);

        XElement? lastProgNode = root.Elements("file")
            .LastOrDefault(e => ParseInt(e.Element("ProgType")?.Value, 3) is 0 or 1 or 2 or 7 or 8 ||
                                ParseInt(e.Element("FileType")?.Value, 0) is 31 or 89);
        if (lastProgNode != null)
            lastProgNode.AddAfterSelf(node);
        else
            root.Add(node);

        RecalculateMaxCounters(doc);
        return new HcpFileRecord(nextId, fileType, progType, caption, caption, fileName, pouId, ts, ts, fileDesc, resolvedTimer);
    }

    public static bool RenameFileNode(XDocument doc, string oldNameOrFile, string newCaption, string newFileName, out HcpFileRecord? updated)
    {
        updated = null;
        if (doc.Root == null) return false;

        XElement? target = doc.Root.Elements("file").FirstOrDefault(e =>
        {
            string fn = e.Element("FileName")?.Value?.Trim() ?? "";
            string cap = e.Element("Caption")?.Value?.Trim() ?? "";
            return string.Equals(fn, oldNameOrFile, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cap, oldNameOrFile, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(Path.GetFileNameWithoutExtension(fn), oldNameOrFile, StringComparison.OrdinalIgnoreCase);
        });

        if (target == null) return false;
        string actualFn = target.Element("FileName")?.Value?.Trim() ?? "";
        if (string.Equals(actualFn, "MAIN.LD", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cannot rename MAIN.LD primary program block.");

        string ts = FormatTimestamp();
        SetChild(target, "Caption", newCaption);
        SetChild(target, "Alias", newCaption);
        SetChild(target, "FileName", newFileName);
        SetChild(target, "LastModifyTime", ts);

        updated = new HcpFileRecord(
            ParseInt(target.Attribute("id")?.Value, 0),
            ParseInt(target.Element("FileType")?.Value, 0),
            ParseInt(target.Element("ProgType")?.Value, 3),
            newCaption,
            newCaption,
            newFileName,
            ParseInt(target.Element("POUID")?.Value, -1),
            target.Element("CreateTime")?.Value ?? ts,
            ts,
            target.Element("FileDesc")?.Value ?? "",
            ParseInt(target.Element("Timer")?.Value, 0));
        return true;
    }

    public static bool RemoveFileNode(XDocument doc, string nameOrFile, out HcpFileRecord? removed)
    {
        removed = null;
        if (doc.Root == null) return false;

        XElement? target = doc.Root.Elements("file").FirstOrDefault(e =>
        {
            string fn = e.Element("FileName")?.Value?.Trim() ?? "";
            string cap = e.Element("Caption")?.Value?.Trim() ?? "";
            return string.Equals(fn, nameOrFile, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(cap, nameOrFile, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(Path.GetFileNameWithoutExtension(fn), nameOrFile, StringComparison.OrdinalIgnoreCase);
        });

        if (target == null) return false;
        string actualFn = target.Element("FileName")?.Value?.Trim() ?? "";
        if (string.Equals(actualFn, "MAIN.LD", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Cannot delete MAIN.LD primary program block.");

        removed = new HcpFileRecord(
            ParseInt(target.Attribute("id")?.Value, 0),
            ParseInt(target.Element("FileType")?.Value, 0),
            ParseInt(target.Element("ProgType")?.Value, 3),
            target.Element("Caption")?.Value?.Trim() ?? "",
            target.Element("Alias")?.Value?.Trim() ?? "",
            actualFn,
            ParseInt(target.Element("POUID")?.Value, -1),
            target.Element("CreateTime")?.Value ?? "",
            target.Element("LastModifyTime")?.Value ?? "",
            target.Element("FileDesc")?.Value ?? "");

        target.Remove();
        RecalculateMaxCounters(doc);
        return true;
    }

    public static bool IsH530Document(XDocument doc)
    {
        string modal = doc.Root?.Element("GCMModal")?.Value?.Trim() ?? "";
        string hw = doc.Root?.Element("HardwareFile")?.Value?.Trim() ?? "";
        return IsH530ModalOrDll(modal, hw);
    }

    public static bool IsH530ModalOrDll(string modalName, string hardwareFile)
    {
        string m = modalName.ToUpperInvariant();
        string h = Path.GetFileNameWithoutExtension(hardwareFile).ToUpperInvariant();
        foreach (string token in new[] { m, h })
        {
            if (string.IsNullOrEmpty(token)) continue;
            if (token.StartsWith("H5U") || token.StartsWith("H6U") || token.StartsWith("H6E") ||
                token.StartsWith("E51") || token.StartsWith("E32") || token.StartsWith("EASY") ||
                token.StartsWith("ITU7"))
            {
                return true;
            }
            if (token.StartsWith("H3U") || token.StartsWith("H3S") ||
                token.StartsWith("H2U") || token.StartsWith("H2S") ||
                token.StartsWith("H1U") || token.StartsWith("H1S") ||
                token.StartsWith("H0U") || token.StartsWith("IOT") || token.StartsWith("MDI"))
            {
                return false;
            }
        }
        return false;
    }

    public static List<PlcModelDescriptor> LoadModelCatalog(string autoShopDir)
    {
        var list = new List<PlcModelDescriptor>();
        var seenModals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string xmlPath = Path.Combine(autoShopDir, "xml", "PlcSeriesModel.xml");
        string devDir = Path.Combine(autoShopDir, "device");

        if (File.Exists(xmlPath))
        {
            try
            {
                string xmlText = File.ReadAllText(xmlPath, HcppContainer.GbkEncoding);
                var doc = XDocument.Parse(xmlText);
                if (doc.Root != null)
                {
                    foreach (XElement seriesElem in doc.Root.Elements())
                    {
                        string seriesName = seriesElem.Attribute("name")?.Value?.Trim() ?? seriesElem.Name.LocalName;
                        foreach (XElement modelElem in seriesElem.Elements())
                        {
                            string modal = modelElem.Name.LocalName.Trim();
                            string alias = modelElem.Attribute("alias")?.Value?.Trim() ?? modal;
                            string desc = (modelElem.Element("DECS")?.Value ?? "")
                                .Replace("\\r\\n", " ")
                                .Replace("\r", " ")
                                .Replace("\n", " ")
                                .Trim();

                            string hwDll = ResolveHardwareDllForModal(devDir, modal);
                            if (string.IsNullOrEmpty(hwDll)) continue;

                            bool isH530 = IsH530ModalOrDll(modal, hwDll);
                            int cap = InferDefaultCapabilitySteps(modal, isH530);
                            list.Add(new PlcModelDescriptor(seriesName, modal, alias, hwDll, isH530, cap, desc));
                            seenModals.Add(modal);
                        }
                    }
                }
            }
            catch
            {
                // Fallback to device/*.dll scan
            }
        }

        if (Directory.Exists(devDir))
        {
            foreach (string dllPath in Directory.GetFiles(devDir, "*.dll").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string stem = Path.GetFileNameWithoutExtension(dllPath);
                if (seenModals.Contains(stem)) continue;
                bool isH530 = IsH530ModalOrDll(stem, stem + ".dll");
                int cap = InferDefaultCapabilitySteps(stem, isH530);
                list.Add(new PlcModelDescriptor(isH530 ? "H5U/Easy" : "H1U/H2U/H3U", stem, stem, stem + ".dll", isH530, cap, ""));
                seenModals.Add(stem);
            }
        }

        return list;
    }

    public static PlcModelDescriptor ResolveModel(string autoShopDir, string requestedModel)
    {
        var catalog = LoadModelCatalog(autoShopDir);
        if (catalog.Count == 0)
            throw new InvalidOperationException("No PLC device DLLs found in AutoShop device directory.");

        string q = (requestedModel ?? "H5U").Trim();
        if (string.IsNullOrEmpty(q)) q = "H5U";

        var exact = catalog.FirstOrDefault(m =>
            string.Equals(m.GcmModal, q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(m.DisplayAlias, q, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(m.HardwareFile), q, StringComparison.OrdinalIgnoreCase));
        if (exact != null) return exact;

        string upper = q.ToUpperInvariant();
        if (upper.Contains("XP") && upper.StartsWith("H2U"))
        {
            var h2xp = catalog.FirstOrDefault(m => m.GcmModal.Equals("H2U-XP", StringComparison.OrdinalIgnoreCase));
            if (h2xp != null) return h2xp;
        }
        if (upper.StartsWith("H1U"))
        {
            var h1xp = catalog.FirstOrDefault(m => m.GcmModal.Equals("H1U-XP", StringComparison.OrdinalIgnoreCase));
            if (h1xp != null) return h1xp;
        }
        if (upper.EndsWith("-A16") && upper.StartsWith("H5U"))
        {
            var a16 = catalog.FirstOrDefault(m => m.GcmModal.Equals("H5U-A16", StringComparison.OrdinalIgnoreCase));
            if (a16 != null) return a16;
        }
        if (upper.EndsWith("-A8S") && upper.StartsWith("H5U"))
        {
            var a8s = catalog.FirstOrDefault(m => m.GcmModal.Equals("H5U-A8S", StringComparison.OrdinalIgnoreCase));
            if (a8s != null) return a8s;
        }
        if (upper.EndsWith("-A8") && upper.StartsWith("H5U"))
        {
            var a8 = catalog.FirstOrDefault(m => m.GcmModal.Equals("H5U-A8", StringComparison.OrdinalIgnoreCase));
            if (a8 != null) return a8;
        }

        var prefixMatch = catalog
            .SelectMany(m => ExpandAliasPrefixes(m).Select(pfx => (Model: m, Prefix: pfx)))
            .Where(x => upper.StartsWith(x.Prefix, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Prefix.Length)
            .FirstOrDefault();
        if (prefixMatch.Model != null)
            return prefixMatch.Model;

        var sub = catalog.FirstOrDefault(m =>
            m.DisplayAlias.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            m.GcmModal.Contains(q, StringComparison.OrdinalIgnoreCase));
        if (sub != null) return sub;

        throw new ArgumentException(
            $"Unknown Inovance PLC model '{requestedModel}'. Call autoshop_list_models to see supported models (e.g. H5U, H5U-A8, Easy521, Easy320, Easy321-2416TN, H3U, H2U-XP, H1U-XP).");
    }

    private static IEnumerable<string> ExpandAliasPrefixes(PlcModelDescriptor m)
    {
        yield return m.GcmModal.ToUpperInvariant();
        string alias = m.DisplayAlias.ToUpperInvariant();
        yield return alias;
        int slashIdx = alias.IndexOf('/');
        if (slashIdx > 0)
        {
            string left = alias[..slashIdx];
            string rightSuffix = alias[(slashIdx + 1)..];
            yield return left;
            if (left.Length >= rightSuffix.Length)
            {
                string stem = left[..(left.Length - rightSuffix.Length)];
                yield return stem + rightSuffix;
                yield return stem;
            }
        }
        int dashIdx = alias.IndexOf('-');
        if (dashIdx > 0)
            yield return alias[..dashIdx];
    }

    private static string ResolveHardwareDllForModal(string devDir, string modal)
    {
        string direct = Path.Combine(devDir, modal + ".dll");
        if (File.Exists(direct)) return modal + ".dll";
        if (modal.Equals("H0U-XP", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(devDir, "H0U.dll")))
            return "H0U.dll";
        if (modal.Equals("IOT-WL", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(devDir, "IOT.dll")))
            return "IOT.dll";
        if (modal.Equals("MDI-Card", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(devDir, "MDICard.dll")))
            return "MDICard.dll";
        return "";
    }

    private static int InferDefaultCapabilitySteps(string modal, bool isH530)
    {
        string u = modal.ToUpperInvariant();
        if (isH530) return 200_000;
        if (u.StartsWith("H3")) return 64_000;
        if (u.Contains("S-XP")) return 8_000;
        return 16_000;
    }

    private static void RecalculateMaxCounters(XDocument doc)
    {
        XElement? root = doc.Root;
        if (root == null) return;

        int maxFileId = root.Elements("file")
            .Select(e => ParseInt(e.Attribute("id")?.Value, 0))
            .DefaultIfEmpty(1)
            .Max();

        int maxSubId = root.Elements("file")
            .Where(e => ParseInt(e.Element("ProgType")?.Value, -1) == 1)
            .Select(e => ParseInt(e.Element("POUID")?.Value, 0) + 1)
            .DefaultIfEmpty(1)
            .Max();

        int intCount = root.Elements("file")
            .Count(e => ParseInt(e.Element("ProgType")?.Value, -1) == 2);

        SetChild(root, "MaxFileID", Math.Max(maxFileId, 1).ToString(CultureInfo.InvariantCulture));
        SetChild(root, "MaxSubID", Math.Max(maxSubId, 1).ToString(CultureInfo.InvariantCulture));
        SetChild(root, "MaxIntID", intCount.ToString(CultureInfo.InvariantCulture));
    }

    public static void SetRootCounter(XDocument doc, string counterName, int value)
    {
        if (doc.Root != null)
            SetChild(doc.Root, counterName, value.ToString(CultureInfo.InvariantCulture));
    }

    private static void SetChild(XElement parent, string name, string value)
    {
        XElement? c = parent.Element(name);
        if (c != null) c.Value = value;
        else parent.Add(new XElement(name, value));
    }

    private static bool TryExtractTrailingInt(string s, out int num)
    {
        num = 0;
        int i = s.Length - 1;
        while (i >= 0 && char.IsDigit(s[i])) i--;
        if (i == s.Length - 1) return false;
        return int.TryParse(s[(i + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out num);
    }

    private static int ParseInt(string? s, int defVal) =>
        int.TryParse(s?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : defVal;
}
