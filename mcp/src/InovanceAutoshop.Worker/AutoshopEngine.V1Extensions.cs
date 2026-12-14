using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using static InovanceAutoshop.Worker.NativeInterop;

namespace InovanceAutoshop.Worker;

public sealed unsafe partial class AutoshopEngine
{
    // Additional v1.0 InterfaceMgr.dll exports
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _fnLoadEnum;
    private delegate* unmanaged[Cdecl]<IntPtr, void> _fnOnAddEnumType;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _fnLoadFC;
    private delegate* unmanaged[Cdecl]<IntPtr, void> _fnGenerateFCInst;
    private delegate* unmanaged[Cdecl]<void> _fnSaveFcInstTbl;
    private delegate* unmanaged[Cdecl]<IntPtr, int, int> _fnDelUDTypeByName;
    private delegate* unmanaged[Cdecl]<IntPtr, int> _fnDelVarTblByName;
    private delegate* unmanaged[Cdecl]<IntPtr, void> _fnRemoveElemAlias;

    private void InitializeV1NativeExports()
    {
        // Bind msvcr90.dll operator new(size_t) for VC++90 std::list<CStringW> allocation inside HeadlessAxisMgrCallBack(op=2)
        IntPtr hCrt = GetModuleHandleW("msvcr90.dll");
        if (hCrt == IntPtr.Zero)
        {
            foreach (System.Diagnostics.ProcessModule pm in System.Diagnostics.Process.GetCurrentProcess().Modules)
            {
                if (pm.ModuleName.Equals("msvcr90.dll", StringComparison.OrdinalIgnoreCase))
                {
                    hCrt = pm.BaseAddress;
                    break;
                }
            }
        }
        if (hCrt != IntPtr.Zero)
        {
            CrtOperatorNew = (delegate* unmanaged[Cdecl]<uint, IntPtr>)GetProcAddress(hCrt, "??2@YAPAXI@Z");
        }

        _fnLoadEnum = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)GetProcAddress(
            _hIm, "?LoadEnum@IH530SysResMgr@@SAPAVCH530UDTypeData@@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@Z");
        _fnOnAddEnumType = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetProcAddress(
            _hIm, "?OnAddEnumType@IH530SysResMgr@@SAXV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@Z");
        _fnLoadFC = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)GetProcAddress(
            _hIm, "?LoadFC@IH530SysResMgr@@SAPAVCH530UDTypeData@@V?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@Z");
        FnLoadFcStatic = _fnLoadFC;
        _fnGenerateFCInst = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetProcAddress(
            _hIm, "?GenerateFCInstance@IH530SysResMgr@@SAXPAVCH530UDType@@@Z");
        _fnSaveFcInstTbl = (delegate* unmanaged[Cdecl]<void>)GetProcAddress(
            _hIm, "?SaveFcInstTable@IH530SysResMgr@@SAXXZ");
        _fnDelUDTypeByName = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)GetProcAddress(
            _hIm, "?DelUDTypeByName@IH530SysResMgr@@SAHV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@W4EnumGCMDataType@@@Z");
        _fnDelVarTblByName = (delegate* unmanaged[Cdecl]<IntPtr, int>)GetProcAddress(
            _hIm, "?DelVarTblByName@IH530SysResMgr@@SAHV?$CStringT@_WV?$StrTraitMFC_DLL@_WV?$ChTraitsCRT@_W@ATL@@@@@ATL@@@Z");
        _fnRemoveElemAlias = (delegate* unmanaged[Cdecl]<IntPtr, void>)GetProcAddress(
            _hIm, "?RemoveElemAlias@IH530SysResMgr@@SAXPAVCH530Var@@@Z");
    }

    internal static string NormalizeInovanceDataType(string rawType) =>
        InstructionAndHmiCatalog.NormalizeInovanceDataType(rawType);

    private static List<string> GetAllH530VarTableNames(XDocument doc)
    {
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            string stem = Path.GetFileNameWithoutExtension(name.Trim());
            if (!string.IsNullOrWhiteSpace(stem) && seen.Add(stem))
                list.Add(stem);
        }

        AddName("MainVar");
        foreach (HcpFileRecord rec in HcpProjectXml.GetFileRecords(doc))
        {
            if (rec.FileType == 30 && rec.FileName.EndsWith(".gvt", StringComparison.OrdinalIgnoreCase))
            {
                AddName(!string.IsNullOrWhiteSpace(rec.Caption) ? rec.Caption : rec.FileName);
            }
        }
        return list;
    }

    // =========================================================================
    // V1.0-A: UPSERT ENUMS (.enum, FileType=89, ProgType=3)
    // =========================================================================

    private object HandleUpsertEnums(JsonElement args)
    {
        string projectPath = RequireStr(args, "projectPath");
        bool? packOverride = GetNullableBool(args, "packHcpp");
        if (!args.TryGetProperty("enums", out JsonElement enumsElem) || enumsElem.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("'enums' array is required.");

        ProjectWorkspaceContext ws = HcppContainer.ResolveWorkspace(projectPath, isCreate: false, packHcppOverride: packOverride);
        XDocument doc = HcpProjectXml.LoadHcp(ws.HcpPath);
        if (!HcpProjectXml.IsH530Document(doc))
            throw new InvalidOperationException("Custom IEC ENUM definitions are only supported on H530-architecture PLCs (H5U / Easy500 / Easy300 / ITU7000).");

        if (_fnLoadEnum == null)
            throw new InvalidOperationException("InterfaceMgr.dll does not export IH530SysResMgr::LoadEnum.");

        using var session = OpenProjectSession(ws, doc, isH530: true);
        var savedEnums = new List<object>();

        foreach (JsonElement eItem in enumsElem.EnumerateArray())
        {
            string enumName = RequireStr(eItem, "name").Trim();
            JsonElement membersArr;
            if (eItem.TryGetProperty("members", out var mProp) && mProp.ValueKind == JsonValueKind.Array)
                membersArr = mProp;
            else if (eItem.TryGetProperty("values", out var vProp) && vProp.ValueKind == JsonValueKind.Array)
                membersArr = vProp;
            else
                throw new ArgumentException($"Enum '{enumName}' requires a 'members' (or 'values') array.");

            IntPtr pEnum = _fnLoadEnum(MakeByValCStringW(enumName));
            if (pEnum == IntPtr.Zero)
                throw new InvalidOperationException($"Failed to initialize CH530EnumTypeData for '{enumName}'.");

            ClearUdMembers(pEnum);

            int idx = 0;
            long nextAutoVal = 0;
            var addedMembers = new List<object>();
            foreach (JsonElement m in membersArr.EnumerateArray())
            {
                string mName;
                long mVal;
                string mComment = "";

                if (m.ValueKind == JsonValueKind.String)
                {
                    mName = m.GetString()!.Trim();
                    mVal = nextAutoVal++;
                }
                else
                {
                    mName = RequireStr(m, "name").Trim();
                    string? rawVal = GetStr(m, "value") ?? GetStr(m, "initValue");
                    if (!string.IsNullOrWhiteSpace(rawVal) && long.TryParse(rawVal, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsedVal))
                    {
                        mVal = parsedVal;
                        nextAutoVal = mVal + 1;
                    }
                    else
                    {
                        mVal = nextAutoVal++;
                    }
                    mComment = GetStr(m, "comment") ?? "";
                }

                AddEnumMember(pEnum, idx++, mName, mVal.ToString(CultureInfo.InvariantCulture), mComment);
                addedMembers.Add(new { name = mName, value = mVal, comment = mComment });
            }

            if (_fnOnAddEnumType != null)
                _fnOnAddEnumType(MakeByValCStringW(enumName));

            string enumFile = enumName + ".enum";
            string enumPath = Path.Combine(ws.ProjectDir, enumFile);
            if (!BaseDataSave(pEnum, enumPath))
                throw new InvalidOperationException($"Failed to save enum file '{enumPath}'.");

            HcpProjectXml.UpsertFileNode(doc, fileType: 89, progType: 3, caption: enumName, fileName: enumFile, explicitPouId: -1);
            savedEnums.Add(new { name = enumName, fileName = enumFile, memberCount = addedMembers.Count, members = addedMembers });
        }

        HcpProjectXml.SaveHcp(doc, ws.HcpPath);
        HcppPackSummary? packed = ws.CommitIfNeeded();

        return new
        {
            ok = true,
            hcpPath = ws.HcpPath,
            hcppPath = packed?.HcppPath,
            upsertedEnumCount = savedEnums.Count,
            enums = savedEnums
        };
    }

    private void AddEnumMember(IntPtr pEnumData, int idx, string memName, string valueStr, string comment)
    {
        IntPtr pInfoData = pEnumData + 0x34;
        IntPtr pInner = *(IntPtr*)(pEnumData + 0x38);
        IntPtr pMemInfo = ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(pInfoData, 3))(pInfoData, idx);
        if (pInner != IntPtr.Zero)
            ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr, void>)GetVSlot(pInner, 21))(pInner, idx, MakeByValCStringW(memName));
        if (pMemInfo != IntPtr.Zero)
        {
            ((delegate* unmanaged[Thiscall]<IntPtr, IntPtr, void>)GetVSlot(pMemInfo, 6))(pMemInfo, MakeByValCStringW(valueStr));
            if (!string.IsNullOrEmpty(comment))
                ((delegate* unmanaged[Thiscall]<IntPtr, IntPtr, void>)GetVSlot(pMemInfo, 4))(pMemInfo, MakeByValCStringW(comment));
        }
    }

    private object ReadH530EnumDetails(string enumName)
    {
        if (_fnLoadEnum == null)
            return new { name = enumName, members = Array.Empty<object>() };

        IntPtr pEnum = _fnLoadEnum(MakeByValCStringW(enumName));
        if (pEnum == IntPtr.Zero)
            return new { name = enumName, members = Array.Empty<object>() };

        IntPtr pInfoData = pEnum + 0x34;
        int cnt = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(pInfoData, 1))(pInfoData);
        var members = new List<object>(Math.Max(cnt, 0));
        for (int i = 0; i < cnt; i++)
        {
            IntPtr pVi = ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(pInfoData, 2))(pInfoData, i);
            if (pVi == IntPtr.Zero) continue;
            members.Add(new
            {
                name = CallVarInfoStrGetter(pVi, 1),
                value = CallVarInfoStrGetter(pVi, 5),
                comment = CallVarInfoStrGetter(pVi, 3)
            });
        }
        return new { name = enumName, memberCount = members.Count, members };
    }

    // =========================================================================
    // V1.0-B: DELETE VARIABLES (H530 .gvt/.fbi & H123U VarList.gdt)
    // =========================================================================

    private object HandleDeleteVariables(JsonElement args)
    {
        string projectPath = RequireStr(args, "projectPath");
        string tableName = (GetStr(args, "tableName") ?? "MainVar").Trim();
        bool? packOverride = GetNullableBool(args, "packHcpp");
        if (!args.TryGetProperty("names", out JsonElement namesElem) || namesElem.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("'names' string array is required.");

        var toDelete = namesElem.EnumerateArray()
            .Select(x => x.GetString()?.Trim() ?? "")
            .Where(s => !string.IsNullOrEmpty(s))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        ProjectWorkspaceContext ws = HcppContainer.ResolveWorkspace(projectPath, isCreate: false, packHcppOverride: packOverride);
        XDocument doc = HcpProjectXml.LoadHcp(ws.HcpPath);
        bool isH530 = HcpProjectXml.IsH530Document(doc);

        using var session = OpenProjectSession(ws, doc, isH530);
        var deleted = new List<string>();

        if (isH530)
        {
            // Check specified table + all user GVT tables + FB instance table
            var tableNames = GetAllH530VarTableNames(doc);
            if (!tableNames.Contains(tableName, StringComparer.OrdinalIgnoreCase))
                tableNames.Insert(0, tableName);

            var dirtyTables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string tbl in tableNames)
            {
                IntPtr pGvt = _fnLoadVarTbl(MakeByValCStringW(tbl));
                if (pGvt == IntPtr.Zero) continue;
                IntPtr pInfoData = pGvt + 0x34;
                int cnt = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(pInfoData, 1))(pInfoData);
                var fnRemoveAt = (delegate* unmanaged[Thiscall]<IntPtr, int, void>)GetVSlot(pInfoData, 4);
                for (int i = cnt - 1; i >= 0; i--)
                {
                    IntPtr pVi = ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(pInfoData, 2))(pInfoData, i);
                    if (pVi == IntPtr.Zero) continue;
                    string vn = CallVarInfoStrGetter(pVi, 1);
                    if (toDelete.Contains(vn))
                    {
                        IntPtr pVarObj = _fnGetVarByName != null ? _fnGetVarByName(MakeByValCStringW(vn)) : IntPtr.Zero;
                        if (pVarObj != IntPtr.Zero && _fnRemoveElemAlias != null)
                            _fnRemoveElemAlias(pVarObj);
                        fnRemoveAt(pInfoData, i);
                        deleted.Add(vn);
                        dirtyTables.Add(tbl);
                    }
                }
            }

            // Also check FB Instance table
            IntPtr pFbi = _fnGetFbInstTbl != null ? _fnGetFbInstTbl() : IntPtr.Zero;
            bool fbiDirty = false;
            if (pFbi != IntPtr.Zero)
            {
                IntPtr pInfoData = pFbi + 0x34;
                int cnt = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(pInfoData, 1))(pInfoData);
                var fnRemoveAt = (delegate* unmanaged[Thiscall]<IntPtr, int, void>)GetVSlot(pInfoData, 4);
                for (int i = cnt - 1; i >= 0; i--)
                {
                    IntPtr pVi = ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(pInfoData, 2))(pInfoData, i);
                    if (pVi == IntPtr.Zero) continue;
                    string vn = CallVarInfoStrGetter(pVi, 1);
                    if (toDelete.Contains(vn))
                    {
                        fnRemoveAt(pInfoData, i);
                        deleted.Add(vn);
                        fbiDirty = true;
                    }
                }
                if (fbiDirty)
                    BaseDataSave(pFbi, Path.Combine(ws.ProjectDir, "功能块实例.fbi"));
            }

            if (dirtyTables.Count > 0)
            {
                CommitH530VarTables(ws.ProjectDir, doc, dirtyTables);
            }
        }
        else
        {
            IntPtr gvtList = ((delegate* unmanaged[Thiscall]<IntPtr, IntPtr>)GetVSlot(session.Dmc, 19))(session.Dmc);
            if (gvtList != IntPtr.Zero)
            {
                var fnGetSize = (delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(gvtList, 13);
                var fnGetAt = (delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(gvtList, 14);
                var fnRemoveAt = (delegate* unmanaged[Thiscall]<IntPtr, int, int, void>)GetVSlot(gvtList, 19);
                int cnt = fnGetSize(gvtList);
                for (int i = cnt - 1; i >= 0; i--)
                {
                    IntPtr item = fnGetAt(gvtList, i);
                    if (item == IntPtr.Zero) continue;
                    string nm = CallCStringGetter(item, 7);
                    string addr = CallCStringGetter(item, 8);
                    if (toDelete.Contains(nm) || toDelete.Contains(addr))
                    {
                        fnRemoveAt(gvtList, i, 1);
                        deleted.Add(!string.IsNullOrEmpty(nm) ? nm : addr);
                    }
                }

                string gdtPath = Path.Combine(ws.ProjectDir, "VarList.gdt");
                fixed (char* pGdt = gdtPath)
                    ((delegate* unmanaged[Thiscall]<IntPtr, char*, int>)GetVSlot(session.Dmc, 35))(session.Dmc, pGdt);
            }
        }

        HcpProjectXml.SaveHcp(doc, ws.HcpPath);
        HcppPackSummary? packed = ws.CommitIfNeeded();

        return new
        {
            ok = true,
            deletedCount = deleted.Count,
            deleted,
            hcpPath = ws.HcpPath,
            hcppPath = packed?.HcppPath
        };
    }

    // =========================================================================
    // V1.0-C: RENAME POU / DATA TYPE / VARIABLE TABLE
    // =========================================================================

    private static object HandleRenamePou(JsonElement args)
    {
        string projectPath = RequireStr(args, "projectPath");
        string oldName = RequireStr(args, "oldName").Trim();
        string newName = RequireStr(args, "newName").Trim();
        bool? packOverride = GetNullableBool(args, "packHcpp");

        ProjectWorkspaceContext ws = HcppContainer.ResolveWorkspace(projectPath, isCreate: false, packHcppOverride: packOverride);
        XDocument doc = HcpProjectXml.LoadHcp(ws.HcpPath);

        var rec = HcpProjectXml.GetFileRecords(doc).FirstOrDefault(r =>
            string.Equals(r.Caption, oldName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(r.FileName, oldName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(Path.GetFileNameWithoutExtension(r.FileName), oldName, StringComparison.OrdinalIgnoreCase));

        if (rec == null)
            throw new FileNotFoundException($"POU or file '{oldName}' not found in project '{ws.ProjectName}'.");

        string ext = Path.GetExtension(rec.FileName);
        string newStem = Path.GetFileNameWithoutExtension(newName);
        string newFileName = newStem + ext;

        string oldFullPath = Path.Combine(ws.ProjectDir, rec.FileName);
        string newFullPath = Path.Combine(ws.ProjectDir, newFileName);

        if (!HcpProjectXml.RenameFileNode(doc, rec.FileName, newStem, newFileName, out HcpFileRecord? updated) || updated == null)
            throw new InvalidOperationException($"Failed to rename '{oldName}' to '{newStem}'.");

        if (File.Exists(oldFullPath) && !string.Equals(oldFullPath, newFullPath, StringComparison.OrdinalIgnoreCase))
        {
            File.Move(oldFullPath, newFullPath, overwrite: true);
        }

        HcpProjectXml.SaveHcp(doc, ws.HcpPath);
        HcppPackSummary? packed = ws.CommitIfNeeded();

        return new
        {
            ok = true,
            oldName = rec.Caption,
            oldFileName = rec.FileName,
            newName = updated.Caption,
            newFileName = updated.FileName,
            hcpPath = ws.HcpPath,
            hcppPath = packed?.HcppPath
        };
    }

    // =========================================================================
    // V1.0-D: IMPORT .flib LIBRARY INTO PROJECT
    // =========================================================================

    private object HandleImportLibrary(JsonElement args)
    {
        string projectPath = RequireStr(args, "projectPath");
        string flibPath = Path.GetFullPath(RequireStr(args, "flibPath"));
        bool? packOverride = GetNullableBool(args, "packHcpp");

        if (!File.Exists(flibPath))
            throw new FileNotFoundException($"Library file not found: {flibPath}", flibPath);

        ProjectWorkspaceContext ws = HcppContainer.ResolveWorkspace(projectPath, isCreate: false, packHcppOverride: packOverride);
        XDocument doc = HcpProjectXml.LoadHcp(ws.HcpPath);
        if (!HcpProjectXml.IsH530Document(doc))
            throw new InvalidOperationException(".flib user libraries are only supported on H530-architecture PLCs (H5U / Easy500 / Easy300 / ITU7000).");

        string libFileName = Path.GetFileName(flibPath);
        string libStem = Path.GetFileNameWithoutExtension(libFileName);
        string destPath = Path.Combine(ws.ProjectDir, libFileName);
        if (!string.Equals(flibPath, destPath, StringComparison.OrdinalIgnoreCase))
            File.Copy(flibPath, destPath, overwrite: true);

        using var session = OpenProjectSession(ws, doc, isH530: true);

        bool nativeLoaded = false;
        string nativeError = "";
        if (_fnImportLib != null && _fnSyncLibToSys != null)
        {
            IntPtr errCS = MakeByValCStringW("");
            IntPtr pLib = _fnImportLib(MakeByValCStringW(destPath), &errCS, 1, 0, 0);
            nativeError = ReadCStringW((IntPtr)(&errCS));
            CStringDtorW((IntPtr)(&errCS));
            if (pLib != IntPtr.Zero)
            {
                _fnSyncLibToSys(pLib, 1);
                nativeLoaded = true;
            }
        }

        HcpProjectXml.UpsertFileNode(doc, fileType: 48, progType: 3, caption: libStem, fileName: libFileName, explicitPouId: -1);
        HcpProjectXml.SaveHcp(doc, ws.HcpPath);
        HcppPackSummary? packed = ws.CommitIfNeeded();

        return new
        {
            ok = nativeLoaded || string.IsNullOrEmpty(nativeError),
            libraryName = libStem,
            fileName = libFileName,
            nativeLoaded,
            nativeMessage = nativeError,
            hcpPath = ws.HcpPath,
            hcppPath = packed?.HcppPath
        };
    }

    // =========================================================================
    // V1.0-E: CONFIGURE MOTION AXES (PULSE / VIRTUAL / ETHERCAT SERVO AXES)
    // =========================================================================

    private object HandleConfigureMotionAxes(JsonElement args)
    {
        string projectPath = RequireStr(args, "projectPath");
        bool? packOverride = GetNullableBool(args, "packHcpp");
        int? cycleUs = GetNullableInt(args, "etherCatCycleUs");

        if (!args.TryGetProperty("axes", out JsonElement axesElem) || axesElem.ValueKind != JsonValueKind.Array)
            throw new ArgumentException("'axes' array is required.");

        ProjectWorkspaceContext ws = HcppContainer.ResolveWorkspace(projectPath, isCreate: false, packHcppOverride: packOverride);
        XDocument doc = HcpProjectXml.LoadHcp(ws.HcpPath);
        if (!HcpProjectXml.IsH530Document(doc))
            throw new InvalidOperationException("MC_* Motion Control Axis configuration (EtherCat.dat / Pulse / EtherCAT Axes) requires an H530-architecture PLC (H5U / Easy500 / Easy300).");

        var specs = ParseMotionAxisSpecs(axesElem);
        HardwareAndMotionConfig.WriteAxesToProject(ws.ProjectDir, doc, specs, cycleUs);
        ActiveProjectAxes = specs;

        HcpProjectXml.SaveHcp(doc, ws.HcpPath);
        HcppPackSummary? packed = ws.CommitIfNeeded();

        return new
        {
            ok = true,
            axisCount = specs.Count,
            etherCatCycleUs = cycleUs ?? 2000,
            axes = specs,
            hcpPath = ws.HcpPath,
            hcppPath = packed?.HcppPath
        };
    }

    private static List<MotionAxisSpec> ParseMotionAxisSpecs(JsonElement axesElem)
    {
        var list = new List<MotionAxisSpec>();
        int autoId = 0;
        foreach (JsonElement ax in axesElem.EnumerateArray())
        {
            int axisId = GetNullableInt(ax, "axisId") ?? autoId;
            string name = GetStr(ax, "name")?.Trim() ?? $"Axis_{axisId}";
            string axisType = GetStr(ax, "axisType")?.Trim() ?? GetStr(ax, "type")?.Trim() ?? "Pulse";
            if (axisType.Equals("Real", StringComparison.OrdinalIgnoreCase) || axisType.Equals("Servo", StringComparison.OrdinalIgnoreCase))
                axisType = "EtherCAT";

            var spec = new MotionAxisSpec
            {
                AxisId = axisId,
                Name = name,
                AxisType = axisType,
                PulseChannel = GetNullableInt(ax, "pulseChannel") ?? axisId,
                SlaveStationId = GetNullableInt(ax, "slaveStationId") ?? (axisType.Equals("EtherCAT", StringComparison.OrdinalIgnoreCase) ? axisId + 1 : -1),
                SlaveModelName = GetStr(ax, "slaveModelName") ?? (axisType.Equals("EtherCAT", StringComparison.OrdinalIgnoreCase) ? "SV660N" : ""),
                IsLinear = GetBool(ax, "isLinear", defaultValue: true),
                PulsesPerRev = GetNullableInt(ax, "pulsesPerRev") ?? 10000,
                UnitsPerRev = GetNullableDouble(ax, "unitsPerRev") ?? 10.0,
                ModuloPeriod = GetNullableDouble(ax, "moduloPeriod") ?? 360.0,
                GearNumerator = GetNullableInt(ax, "gearNumerator") ?? 1,
                GearDenominator = GetNullableInt(ax, "gearDenominator") ?? 1,
                MaxVelocity = (float)(GetNullableDouble(ax, "maxVelocity") ?? 500.0),
                MaxAcceleration = (float)(GetNullableDouble(ax, "maxAcceleration") ?? 5000.0),
                EmergencyStopDecel = (float)(GetNullableDouble(ax, "emergencyStopDecel") ?? 10000.0),
                HomingMode = GetNullableInt(ax, "homingMode") ?? 35,
                HomeVelocityHigh = (float)(GetNullableDouble(ax, "homeVelocityHigh") ?? 100.0),
                HomeVelocityLow = (float)(GetNullableDouble(ax, "homeVelocityLow") ?? 10.0),
                HomeAcceleration = GetNullableInt(ax, "homeAcceleration") ?? 50000,
                EnableSoftLimit = GetBool(ax, "enableSoftLimit", defaultValue: false),
                SoftLimitPositive = GetNullableDouble(ax, "softLimitPositive") ?? 1000.0,
                SoftLimitNegative = GetNullableDouble(ax, "softLimitNegative") ?? 0.0
            };
            list.Add(spec);
            autoId = Math.Max(autoId + 1, axisId + 1);
        }
        return list;
    }

    // =========================================================================
    // V1.0-F: CONFIGURE HARDWARE (ETHERNET / MODBUS-TCP / COM RTU / GL20 MODULES)
    // =========================================================================

    private object HandleConfigureHardware(JsonElement args)
    {
        string projectPath = RequireStr(args, "projectPath");
        bool? packOverride = GetNullableBool(args, "packHcpp");

        ProjectWorkspaceContext ws = HcppContainer.ResolveWorkspace(projectPath, isCreate: false, packHcppOverride: packOverride);
        XDocument doc = HcpProjectXml.LoadHcp(ws.HcpPath);
        bool isH530 = HcpProjectXml.IsH530Document(doc);

        string? plcIp = GetStr(args, "plcIp") ?? GetStr(args, "ip");
        string? subnetMask = GetStr(args, "subnetMask");
        string? gateway = GetStr(args, "gateway");
        int? modbusTcpPort = GetNullableInt(args, "modbusTcpPort");
        JsonElement? comPorts = args.TryGetProperty("comPorts", out var cp) && cp.ValueKind == JsonValueKind.Array ? cp : null;

        if (!string.IsNullOrWhiteSpace(plcIp) || !string.IsNullOrWhiteSpace(subnetMask) || !string.IsNullOrWhiteSpace(gateway) ||
            modbusTcpPort.HasValue || comPorts.HasValue)
        {
            HardwareAndMotionConfig.UpdateEthernetAndComConfig(ws.ProjectDir, doc, plcIp, subnetMask, gateway, modbusTcpPort, comPorts);
        }

        List<ConfiguredLocalModuleSpec>? configuredModules = null;
        if (args.TryGetProperty("localModules", out JsonElement modArr) && modArr.ValueKind == JsonValueKind.Array)
        {
            if (!isH530)
                throw new InvalidOperationException("GL20 local expansion module configuration applies to H530-architecture PLCs (H5U / Easy500 / Easy300).");

            int baseInWord = GetNullableInt(args, "baseOctalInputWord") ?? 1;
            int baseOutWord = GetNullableInt(args, "baseOctalOutputWord") ?? 1;
            configuredModules = HardwareAndMotionConfig.WriteGl20LocalModules(AutoShopDir, ws.ProjectDir, doc, modArr, baseInWord, baseOutWord);
        }

        List<MotionAxisSpec>? configuredAxes = null;
        if (args.TryGetProperty("axes", out JsonElement axesArr) && axesArr.ValueKind == JsonValueKind.Array)
        {
            if (!isH530)
                throw new InvalidOperationException("Motion control axes require an H530-architecture PLC.");
            int? cycleUs = GetNullableInt(args, "etherCatCycleUs");
            configuredAxes = ParseMotionAxisSpecs(axesArr);
            HardwareAndMotionConfig.WriteAxesToProject(ws.ProjectDir, doc, configuredAxes, cycleUs);
            ActiveProjectAxes = configuredAxes;
        }

        HcpProjectXml.SaveHcp(doc, ws.HcpPath);
        HcppPackSummary? packed = ws.CommitIfNeeded();

        return new
        {
            ok = true,
            architecture = isH530 ? "H530" : "H123U",
            hardware = HardwareAndMotionConfig.ReadHardwareSummary(ws.ProjectDir, doc),
            configuredLocalModules = configuredModules,
            configuredAxes,
            hcpPath = ws.HcpPath,
            hcppPath = packed?.HcppPath
        };
    }

    // =========================================================================
    // V1.0-G: SEARCH LIVE CPU INSTRUCTIONS / SOFT ELEMENTS / INTERRUPTS / MODULES
    // =========================================================================

    private object HandleSearchInstructions(JsonElement args)
    {
        string requestedModel = GetStr(args, "model") ?? "H5U";
        string? query = GetStr(args, "query");
        string? category = GetStr(args, "category");
        int limit = GetNullableInt(args, "limit") ?? 25;

        return InstructionAndHmiCatalog.SearchInstructionsAndSystemCatalog(
            AutoShopDir, requestedModel, query, category, limit);
    }

    // =========================================================================
    // V1.0-H: EXPORT HMI TAGS (WEINTEK EBPro / INOTOUCH / AUTOSHOP CSV / JSON)
    // =========================================================================

    private object HandleExportHmiTags(JsonElement args)
    {
        string projectPath = RequireStr(args, "projectPath");
        string format = GetStr(args, "format") ?? "ebpro_csv";
        string plcDeviceName = GetStr(args, "plcDeviceName") ?? "Inovance_PLC";
        bool onlyMappedOrHmi = GetBool(args, "onlyMappedOrHmi", defaultValue: false);
        string? outputPath = GetStr(args, "outputPath");

        ProjectWorkspaceContext ws = HcppContainer.ResolveWorkspace(projectPath, isCreate: false, packHcppOverride: false);
        XDocument doc = HcpProjectXml.LoadHcp(ws.HcpPath);
        bool isH530 = HcpProjectXml.IsH530Document(doc);

        using var session = OpenProjectSession(ws, doc, isH530);
        var rawTags = new List<ExportedHmiTag>();

        if (isH530)
        {
            // Cache struct member schemas so mapped struct instances can be expanded cleanly for HMI addressing
            var structCache = new Dictionary<string, List<(string Name, string DataType, string Comment)>>(StringComparer.OrdinalIgnoreCase);
            foreach (HcpFileRecord rec in HcpProjectXml.GetFileRecords(doc).Where(r => r.FileType == 31 && r.FileName.EndsWith(".stru", StringComparison.OrdinalIgnoreCase)))
            {
                IntPtr pStru = _fnLoadStru(MakeByValCStringW(rec.Caption));
                if (pStru == IntPtr.Zero) continue;
                IntPtr pInfo = pStru + 0x34;
                int mc = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(pInfo, 1))(pInfo);
                var fields = new List<(string, string, string)>();
                for (int i = 0; i < mc; i++)
                {
                    IntPtr pVi = ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(pInfo, 2))(pInfo, i);
                    if (pVi == IntPtr.Zero) continue;
                    fields.Add((CallVarInfoStrGetter(pVi, 1), CallVarInfoStrGetter(pVi, 19), CallVarInfoStrGetter(pVi, 3)));
                }
                structCache[rec.Caption] = fields;
            }

            foreach (string tblName in GetAllH530VarTableNames(doc))
            {
                IntPtr pGvt = _fnLoadVarTbl(MakeByValCStringW(tblName));
                if (pGvt == IntPtr.Zero) continue;
                IntPtr pInfo = pGvt + 0x34;
                int cnt = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(pInfo, 1))(pInfo);
                for (int i = 0; i < cnt; i++)
                {
                    IntPtr pVi = ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(pInfo, 2))(pInfo, i);
                    if (pVi == IntPtr.Zero) continue;
                    string name = CallVarInfoStrGetter(pVi, 1);
                    string dataType = CallVarInfoStrGetter(pVi, 19);
                    string softElem = CallVarInfoStrGetter(pVi, 13);
                    int attr = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(pVi, 9))(pVi);
                    string initVal = CallVarInfoStrGetter(pVi, 5);
                    string comment = CallVarInfoStrGetter(pVi, 3);

                    if (structCache.TryGetValue(dataType, out var members) && members.Count > 0)
                    {
                        int bitOffset = 0;
                        foreach (var (mName, mType, mComm) in members)
                        {
                            string memberElem = !string.IsNullOrEmpty(softElem)
                                ? InstructionAndHmiCatalog.AdvanceSoftElemAddress(softElem, bitOffset)
                                : "";
                            var (mbType, mbAddr) = InstructionAndHmiCatalog.ComputeInovanceModbusMapping(memberElem, isH530: true);
                            rawTags.Add(new ExportedHmiTag(
                                tblName,
                                $"{name}.{mName}",
                                mType,
                                memberElem,
                                mbType,
                                mbAddr,
                                attr == 2,
                                "",
                                string.IsNullOrEmpty(mComm) ? comment : $"{comment} - {mComm}".Trim(' ', '-')));
                            bitOffset += InstructionAndHmiCatalog.EstimatePrimitiveBitLength(mType);
                        }
                    }
                    else
                    {
                        var (mbType, mbAddr) = InstructionAndHmiCatalog.ComputeInovanceModbusMapping(softElem, isH530: true);
                        rawTags.Add(new ExportedHmiTag(tblName, name, dataType, softElem, mbType, mbAddr, attr == 2, initVal, comment));
                    }
                }
            }
        }
        else
        {
            IntPtr gvtList = ((delegate* unmanaged[Thiscall]<IntPtr, IntPtr>)GetVSlot(session.Dmc, 19))(session.Dmc);
            if (gvtList != IntPtr.Zero)
            {
                int cnt = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(gvtList, 13))(gvtList);
                var fnGetAt = (delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(gvtList, 14);
                for (int i = 0; i < cnt; i++)
                {
                    IntPtr item = fnGetAt(gvtList, i);
                    if (item == IntPtr.Zero) continue;
                    string sym = CallCStringGetter(item, 7);
                    string addr = CallCStringGetter(item, 8);
                    string comm = CallCStringGetter(item, 10);
                    if (string.IsNullOrEmpty(sym) && string.IsNullOrEmpty(addr)) continue;
                    string dt = (addr.StartsWith("D", StringComparison.OrdinalIgnoreCase) || addr.StartsWith("R", StringComparison.OrdinalIgnoreCase)) ? "INT" : "BOOL";
                    var (mbType, mbAddr) = InstructionAndHmiCatalog.ComputeInovanceModbusMapping(addr, isH530: false);
                    rawTags.Add(new ExportedHmiTag("VarList", string.IsNullOrEmpty(sym) ? addr : sym, dt, addr, mbType, mbAddr, false, "", comm));
                }
            }
        }

        var (formatted, exportedTags) = InstructionAndHmiCatalog.FormatHmiExport(rawTags, format, plcDeviceName, onlyMappedOrHmi);
        string? writtenFile = null;
        if (!string.IsNullOrWhiteSpace(outputPath))
        {
            writtenFile = Path.GetFullPath(outputPath!);
            string? parent = Path.GetDirectoryName(writtenFile);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);
            string contentToWrite = string.IsNullOrEmpty(formatted)
                ? JsonSerializer.Serialize(exportedTags, new JsonSerializerOptions { WriteIndented = true })
                : formatted;
            File.WriteAllText(writtenFile, contentToWrite, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        }

        return new
        {
            ok = true,
            format,
            plcDeviceName,
            tagCount = exportedTags.Count,
            outputPath = writtenFile,
            csvContent = string.IsNullOrEmpty(formatted) ? null : formatted,
            tags = exportedTags
        };
    }

    // =========================================================================
    // V1.0-I: MULTI-TABLE COMMIT & LD-LANGUAGE FB/FC + INTERRUPT HELPERS
    // =========================================================================

    private void CommitH530VarTables(string projectDir, XDocument doc, IEnumerable<string> tablesToSave)
    {
        var allTables = GetAllH530VarTableNames(doc);
        if (_fnClearVarTblOrder != null) _fnClearVarTblOrder();
        if (_fnAddVarTblName != null)
        {
            foreach (string t in allTables)
                _fnAddVarTblName(MakeByValCStringW(t));
        }
        if (_fnUpdateVarAliasElem != null) _fnUpdateVarAliasElem();
        long prjInfoZero = 0;
        int allocErr = 0;
        if (_fnAllocUdVarAddr3 != null) _fnAllocUdVarAddr3(0, &prjInfoZero, &allocErr);
        if (_fnSaveVarIdInfo != null) _fnSaveVarIdInfo();

        foreach (string t in tablesToSave.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            IntPtr pGvt = _fnLoadVarTbl(MakeByValCStringW(t));
            if (pGvt == IntPtr.Zero) continue;
            string gvtPath = Path.Combine(projectDir, t + ".gvt");
            if (!BaseDataSave(pGvt, gvtPath))
                throw new InvalidOperationException($"Failed to save variable table '{gvtPath}'.");
        }
    }

    private object UpsertH530FunctionOrFbCore(
        ProjectWorkspaceContext ws,
        XDocument doc,
        string stem,
        string pouKind,   // "FB" or "FC"
        string language,  // "ST" or "LD"
        string? stCode,
        string? ladderIl,
        JsonElement? parametersArr)
    {
        bool isFc = pouKind.Equals("FC", StringComparison.OrdinalIgnoreCase);
        bool isLd = language.Equals("LD", StringComparison.OrdinalIgnoreCase);

        if (isFc && _fnLoadFC == null)
            throw new InvalidOperationException("InterfaceMgr.dll does not export IH530SysResMgr::LoadFC.");

        using var session = OpenProjectSession(ws, doc, isH530: true);
        MfcCListHeader fl = session.FileList;
        _fnUpdateErrFileList((IntPtr)(&fl));

        IntPtr pUd = isFc ? _fnLoadFC(MakeByValCStringW(stem)) : _fnLoadFB(MakeByValCStringW(stem));
        if (pUd == IntPtr.Zero)
            throw new InvalidOperationException($"Failed to initialize CH530UDTypeData for {pouKind} '{stem}'.");

        IntPtr pInner = *(IntPtr*)(pUd + 0x38);
        // EditType: 0 = LD (Ladder), 1 = ST (Structured Text)
        ((delegate* unmanaged[Thiscall]<IntPtr, int, void>)GetVSlot(pInner, 38))(pInner, isLd ? 0 : 1);

        ClearUdMembers(pUd);

        int idx = 0;
        if (parametersArr.HasValue && parametersArr.Value.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement p in parametersArr.Value.EnumerateArray())
            {
                string pName = RequireStr(p, "name");
                string pType = NormalizeInovanceDataType(GetStr(p, "dataType") ?? "BOOL");
                string dirStr = (GetStr(p, "direction") ?? GetStr(p, "kind") ?? "VAR").Trim().ToUpperInvariant();
                int fbVarKind = dirStr switch
                {
                    "VAR_INPUT" or "INPUT" or "IN" => 1,
                    "VAR_OUTPUT" or "OUTPUT" or "OUT" or "RETURN" => 2,
                    "VAR_IN_OUT" or "IN_OUT" or "INOUT" => 3,
                    _ => 0 // local VAR / VAR_TEMP
                };
                string initVal = NormalizeBoolInitValue(pType, GetStr(p, "initValue") ?? "");
                string comment = GetStr(p, "comment") ?? "";
                AddUdMember(pUd, idx++, pName, pType, fbVarKind, initVal, comment);
            }
        }

        string? decompiledIl = null;
        if (isLd)
        {
            // CH530FBType::Serialize uses [pInner + 0x6C] as CLDData* when editType == 0
            IntPtr pLd = *(IntPtr*)(pInner + 0x6C);
            if (pLd == IntPtr.Zero)
            {
                pLd = CreateLDData();
                *(IntPtr*)(pInner + 0x6C) = pLd;
            }
            IntPtr pIl = CreateILData();
            TextDataSetText(pIl, NormalizeIlForArchitecture(ladderIl ?? "", isH530: true));
            _fnSetCheckVar(0); // FB/FC local variables live in CH530UDType scope rather than MainVar
            _fnClearAllErr();

            var fnConvIlToLd = (delegate* unmanaged[Thiscall]<IntPtr, IntPtr, IntPtr, int, int, int>)GetVSlot(session.Converter, 16);
            int i2lOk = fnConvIlToLd(session.Converter, pIl, pLd, 0, 0);
            if (i2lOk == 0)
            {
                var diags = CollectErrorCenterMessages(out _, out _, out _);
                string detail = diags.Count > 0 ? string.Join("; ", diags.Select(d => d.Message)) : "Check Ladder IL syntax and local parameter names.";
                throw new InvalidOperationException($"Ladder IL -> LD conversion failed inside {pouKind} '{stem}': {detail}");
            }

            IntPtr pIlOut = CreateILData();
            var fnConvLdToIl = (delegate* unmanaged[Thiscall]<IntPtr, IntPtr, IntPtr, int>)GetVSlot(session.Converter, 17);
            if (fnConvLdToIl(session.Converter, pLd, pIlOut) != 0)
                decompiledIl = TextDataGetText(pIlOut);
        }
        else
        {
            IntPtr pTxt = *(IntPtr*)(pInner + 0x68);
            if (pTxt == IntPtr.Zero)
            {
                pTxt = CreateSTData();
                *(IntPtr*)(pInner + 0x68) = pTxt;
            }
            TextDataSetText(pTxt, NormalizeCrLf(stCode ?? ""));
        }

        string ext = isFc ? ".FC" : ".FB";
        string fileName = stem + ext;
        string fullPath = Path.Combine(ws.ProjectDir, fileName);
        if (!BaseDataSave(pUd, fullPath))
            throw new InvalidOperationException($"Failed to save {pouKind} file '{fullPath}'.");

        if (isFc)
        {
            if (_fnGenerateFCInst != null && pInner != IntPtr.Zero)
                _fnGenerateFCInst(pInner);
            if (_fnSaveFcInstTbl != null)
                _fnSaveFcInstTbl();
        }

        int fileType = isFc ? (isLd ? 46 : 82) : (isLd ? 45 : 81);
        int progType = isFc ? 8 : 7;
        HcpProjectXml.UpsertFileNode(doc, fileType: fileType, progType: progType, caption: stem, fileName: fileName, explicitPouId: -1);
        HcpProjectXml.SaveHcp(doc, ws.HcpPath);
        HcppPackSummary? packed = ws.CommitIfNeeded();

        return new
        {
            ok = true,
            pouName = stem,
            pouKind = isFc ? "FC" : "FB",
            language = isLd ? "LD" : "ST",
            fileName,
            filePath = fullPath,
            sizeBytes = new FileInfo(fullPath).Length,
            parameterCount = idx,
            decompiledIl,
            hcpPath = ws.HcpPath,
            hcppPath = packed?.HcppPath
        };
    }

    private object ReadH530UdDetails(NativeProjectSession session, string name, bool isFc, bool includeCode)
    {
        IntPtr pUd = FnGetUdDataByName != null ? FnGetUdDataByName(MakeByValCStringW(name), 0) : IntPtr.Zero;
        if (pUd == IntPtr.Zero)
        {
            if (isFc && _fnLoadFC != null) pUd = _fnLoadFC(MakeByValCStringW(name));
            else if (!isFc && _fnLoadFB != null) pUd = _fnLoadFB(MakeByValCStringW(name));
        }
        if (pUd == IntPtr.Zero)
            return new { name, kind = isFc ? "FC" : "FB", parameters = Array.Empty<object>() };

        IntPtr pInner = *(IntPtr*)(pUd + 0x38);
        IntPtr pInfoData = pUd + 0x34;
        int cnt = ((delegate* unmanaged[Thiscall]<IntPtr, int>)GetVSlot(pInfoData, 1))(pInfoData);
        var parameters = new List<object>(Math.Max(cnt, 0));

        for (int i = 0; i < cnt; i++)
        {
            IntPtr pVi = ((delegate* unmanaged[Thiscall]<IntPtr, int, IntPtr>)GetVSlot(pInfoData, 2))(pInfoData, i);
            if (pVi == IntPtr.Zero) continue;
            int vt = pInner != IntPtr.Zero ? ((delegate* unmanaged[Thiscall]<IntPtr, int, int>)GetVSlot(pInner, 43))(pInner, i) : 0;
            string dir = vt switch
            {
                1 => "VAR_INPUT",
                2 => "VAR_OUTPUT",
                3 => "VAR_IN_OUT",
                _ => "VAR"
            };
            parameters.Add(new
            {
                name = CallVarInfoStrGetter(pVi, 1),
                direction = dir,
                dataType = CallVarInfoStrGetter(pVi, 19),
                initValue = CallVarInfoStrGetter(pVi, 5),
                comment = CallVarInfoStrGetter(pVi, 3)
            });
        }

        int editType = pInner != IntPtr.Zero ? *(int*)(pInner + 0x70) : 1;
        string? code = null;
        string? il = null;
        if (includeCode && pInner != IntPtr.Zero)
        {
            if (editType == 0)
            {
                IntPtr pLd = *(IntPtr*)(pInner + 0x6C);
                if (pLd != IntPtr.Zero)
                {
                    IntPtr pIlOut = CreateILData();
                    var fnConvLdToIl = (delegate* unmanaged[Thiscall]<IntPtr, IntPtr, IntPtr, int>)GetVSlot(session.Converter, 17);
                    if (fnConvLdToIl(session.Converter, pLd, pIlOut) != 0)
                        il = TextDataGetText(pIlOut);
                }
            }
            else
            {
                IntPtr pTxt = *(IntPtr*)(pInner + 0x68);
                if (pTxt != IntPtr.Zero && FnTextBaseGetText != null)
                    code = ReadCStringW(FnTextBaseGetText(pTxt));
            }
        }

        return new
        {
            name,
            kind = isFc ? "FC" : "FB",
            language = editType == 0 ? "LD" : "ST",
            parameterCount = parameters.Count,
            parameters,
            code,
            il
        };
    }

    private static int? GetNullableInt(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out JsonElement p))
            return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v))
            return v;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int vs))
            return vs;
        return null;
    }

    private static double? GetNullableDouble(JsonElement obj, string prop)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(prop, out JsonElement p))
            return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double v))
            return v;
        if (p.ValueKind == JsonValueKind.String && double.TryParse(p.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double vs))
            return vs;
        return null;
    }
}
