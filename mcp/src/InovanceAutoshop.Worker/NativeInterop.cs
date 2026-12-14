using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace InovanceAutoshop.Worker;

[StructLayout(LayoutKind.Sequential)]
internal struct GcmAddrRange16
{
    public int F0, F1, F2, F3;
}

[StructLayout(LayoutKind.Sequential)]
internal struct MfcCListHeader
{
    public IntPtr pVtable;
    public IntPtr pNodeHead;
    public IntPtr pNodeTail;
    public int nCount;
    public IntPtr pNodeFree;
    public IntPtr pBlocks;
    public int nBlockSize;
}

[StructLayout(LayoutKind.Sequential)]
internal struct H530CompileCfg16
{
    public int Field0;
    public int Field4;
    public int Field8;
    public ushort FieldC;
    public ushort PlcCode;
}

[StructLayout(LayoutKind.Sequential)]
internal struct Win32Msg
{
    public IntPtr hwnd;
    public uint message;
    public IntPtr wParam;
    public IntPtr lParam;
    public uint time;
    public int pt_x;
    public int pt_y;
}

internal static unsafe class NativeInterop
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool SetDllDirectoryW(string lpPathName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr LoadLibraryW(string lpLibFileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll", EntryPoint = "GetProcAddress", SetLastError = true)]
    public static extern IntPtr GetProcAddressOrdinal(IntPtr hModule, IntPtr ordinal);

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool VirtualProtect(IntPtr lpAddress, UIntPtr dwSize, uint flNewProtect, out uint lpflOldProtect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern IntPtr CreateWindowExW(
        uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
        int x, int y, int nWidth, int nHeight,
        IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool PeekMessageW(out Win32Msg lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    public static extern bool TranslateMessage(ref Win32Msg lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr DispatchMessageW(ref Win32Msg lpMsg);

    // IAT hook state for GetModuleFileNameW so AutoShop DLLs locate Bin\STLang\StLang.exe and xml\ relative to AutoShop.exe
    private static IntPtr _hHostExe;
    private static string _fakeAutoShopExePath = "";
    private static delegate* unmanaged[Stdcall]<IntPtr, char*, uint, uint> _realGetModuleFileNameW;

    // MFC90U CStringW lifecycle & MSVCR90 operator new (for std::list<CStringW> nodes)
    public static delegate* unmanaged[Thiscall]<IntPtr, char*, IntPtr> CStringCtorW;
    public static delegate* unmanaged[Thiscall]<IntPtr, void> CStringDtorW;
    public static delegate* unmanaged[Thiscall]<IntPtr, char*, IntPtr> CStringAssignW;
    public static delegate* unmanaged[Cdecl]<uint, IntPtr> CrtOperatorNew;

    // Active CSTCompiler & Motion Axis callback state
    public static MfcCListHeader* ActiveH530FileList;
    public static string ActiveH530Dir = "";
    public static IntPtr ElemMgrStatic;
    public static delegate* unmanaged[Thiscall]<IntPtr, IntPtr> FnTextBaseGetText;
    public static delegate* unmanaged[Cdecl]<IntPtr, int, IntPtr> FnGetUdDataByName;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr> FnLoadFcStatic;
    public static delegate* unmanaged[Cdecl]<IntPtr, IntPtr*, IntPtr*, int> FnGetLibUdNameInfo;
    public static List<MotionAxisSpec> ActiveProjectAxes = new();
    public static readonly List<string> InterceptedMessageBoxes = new();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static uint HookedGetModuleFileNameW(IntPtr hModule, char* lpFilename, uint nSize)
    {
        if ((hModule == IntPtr.Zero || hModule == _hHostExe) && lpFilename != null && nSize > 0 && !string.IsNullOrEmpty(_fakeAutoShopExePath))
        {
            int copyLen = Math.Min(_fakeAutoShopExePath.Length, (int)nSize - 1);
            _fakeAutoShopExePath.AsSpan(0, copyLen).CopyTo(new Span<char>(lpFilename, copyLen));
            lpFilename[copyLen] = '\0';
            return (uint)copyLen;
        }
        return _realGetModuleFileNameW(hModule, lpFilename, nSize);
    }

    public static int InstallGetModuleFileNameHooks(string autoShopDir)
    {
        _fakeAutoShopExePath = Path.Combine(autoShopDir, "AutoShop.exe");
        _hHostExe = GetModuleHandleW(null);
        IntPtr hK32 = GetModuleHandleW("kernel32.dll");
        IntPtr targetFn = GetProcAddress(hK32, "GetModuleFileNameW");
        if (targetFn == IntPtr.Zero) return 0;

        if (_realGetModuleFileNameW == null)
            _realGetModuleFileNameW = (delegate* unmanaged[Stdcall]<IntPtr, char*, uint, uint>)targetFn;

        IntPtr hookFn = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, char*, uint, uint>)&HookedGetModuleFileNameW;
        int patchedCount = 0;

        foreach (ProcessModule pm in Process.GetCurrentProcess().Modules)
        {
            string? fn = pm.FileName;
            if (string.IsNullOrEmpty(fn) || !fn.StartsWith(autoShopDir, StringComparison.OrdinalIgnoreCase))
                continue;

            byte* basePtr = (byte*)pm.BaseAddress;
            if (*(ushort*)basePtr != 0x5A4D) continue;
            int lfanew = *(int*)(basePtr + 0x3C);
            byte* nt = basePtr + lfanew;
            if (*(uint*)nt != 0x00004550) continue;
            uint importRva = *(uint*)(nt + 0x80);
            if (importRva == 0) continue;

            byte* desc = basePtr + importRva;
            while (*(uint*)(desc + 12) != 0)
            {
                uint firstThunkRva = *(uint*)(desc + 16);
                if (firstThunkRva != 0)
                {
                    IntPtr* thunk = (IntPtr*)(basePtr + firstThunkRva);
                    for (; *thunk != IntPtr.Zero; thunk++)
                    {
                        if (*thunk == targetFn)
                        {
                            if (VirtualProtect((IntPtr)thunk, (UIntPtr)4, 0x04, out uint oldProt))
                            {
                                *thunk = hookFn;
                                VirtualProtect((IntPtr)thunk, (UIntPtr)4, oldProt, out _);
                                patchedCount++;
                            }
                        }
                    }
                }
                desc += 20;
            }
        }
        return patchedCount;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvThiscall)])]
    public static int HeadlessDoMessageBox(IntPtr pThis, IntPtr lpszPrompt, uint nType, uint nIDPrompt)
    {
        string msg = lpszPrompt != IntPtr.Zero ? (Marshal.PtrToStringUni(lpszPrompt) ?? "") : "";
        if (!string.IsNullOrWhiteSpace(msg))
            InterceptedMessageBoxes.Add(msg.Trim());
        return 1; // IDOK — zero GUI modal dialogs ever shown
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvThiscall)])]
    public static void HeadlessDoWaitCursor(IntPtr pThis, int nCode)
    {
        // Zero-GUI no-op
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int HeadlessGetEncrypted(IntPtr byValCString)
    {
        if (CStringDtorW != null) CStringDtorW((IntPtr)(&byValCString));
        return 0;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int HeadlessAxisMgrCallBack(int op, IntPtr byValCString, IntPtr pStdListOut, IntPtr userData)
    {
        string arg = ReadCStringW((IntPtr)(&byValCString)).Trim();
        if (CStringDtorW != null) CStringDtorW((IntPtr)(&byValCString));

        var axes = ActiveProjectAxes;
        switch (op)
        {
            case 0: // IsConflicWithAxisName / IsMotionAxisExist
                return axes.Any(a => string.Equals(a.Name, arg, StringComparison.OrdinalIgnoreCase)) ? 1 : 0;

            case 1: // GetAxisIndexByAxisName
            {
                var hit = axes.FirstOrDefault(a => string.Equals(a.Name, arg, StringComparison.OrdinalIgnoreCase));
                return hit != null ? hit.AxisId : -1;
            }

            case 2: // GetAxisNames -> populate VC++90 std::list<CStringW> (sentinel @ +0x14, size @ +0x18, 12-byte nodes via msvcr90!operator new)
            {
                if (pStdListOut != IntPtr.Zero && CrtOperatorNew != null)
                {
                    IntPtr sentinel = *(IntPtr*)(pStdListOut + 0x14);
                    if (sentinel != IntPtr.Zero)
                    {
                        foreach (var ax in axes)
                        {
                            IntPtr node = CrtOperatorNew(12u);
                            if (node == IntPtr.Zero) break;
                            IntPtr prevTail = *(IntPtr*)(sentinel + 4);
                            *(IntPtr*)(node + 0) = sentinel;
                            *(IntPtr*)(node + 4) = prevTail;
                            *(IntPtr*)(node + 8) = MakeByValCStringW(ax.Name);
                            *(IntPtr*)(prevTail + 0) = node;
                            *(IntPtr*)(sentinel + 4) = node;
                            (*(int*)(pStdListOut + 0x18))++;
                        }
                    }
                }
                return 0;
            }

            case 3: // GetAxisType: 0 = Real Motion Axis (Pulse/EtherCAT -> _sMCAXIS_INFO), 2 = Virtual Motion Axis (_sMCAXIS_INFO), 1 = Ext Encoder (_sENC_EXT_AXIS), 3 = Local Encoder (_sENC_AXIS)
            {
                var hit = axes.FirstOrDefault(a => string.Equals(a.Name, arg, StringComparison.OrdinalIgnoreCase));
                if (hit == null) return -1;
                return hit.AxisType.Equals("Virtual", StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            }

            default:
                // Index lookups (op=4,6,9,11,14) return -1 when not found;
                // Existence checks (op=5,8,13,16) and list getters (op=7,10,12,15) return 0 (false / empty list success).
                return op is 5 or 7 or 8 or 10 or 12 or 13 or 15 or 16 ? 0 : -1;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static IntPtr* HeadlessMbTCPCallBack(IntPtr* pRetCString, IntPtr byValCString)
    {
        if (CStringDtorW != null) CStringDtorW((IntPtr)(&byValCString));
        *pRetCString = MakeByValCStringW("");
        return pRetCString;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    public static int HeadlessStEditorQuery(IntPtr pFileNameCStr, IntPtr pOutSrcCStr, IntPtr pOutExtraCStr, IntPtr pOutProgType)
    {
        if (ActiveH530FileList == null || pFileNameCStr == IntPtr.Zero) return 0;
        string reqFile = ReadCStringW(pFileNameCStr);
        if (string.IsNullOrEmpty(reqFile)) return 0;

        for (IntPtr node = ActiveH530FileList->pNodeHead; node != IntPtr.Zero; node = *(IntPtr*)node)
        {
            IntPtr pTag = node + 8;
            string fileName = ReadCStringW(pTag + 0x0C);
            if (!string.Equals(fileName, reqFile, StringComparison.OrdinalIgnoreCase)) continue;

            int fileType = *(int*)(pTag + 0x04);
            int progType = *(int*)(pTag + 0x08);
            string caption = ReadCStringW(pTag + 0x10);

            if (fileType == 0x50) // .ST POU
            {
                string fullPath = Path.Combine(ActiveH530Dir, fileName);
                if (!File.Exists(fullPath) || ElemMgrStatic == IntPtr.Zero) return 0;
                var fnNewSt = (delegate* unmanaged[Thiscall]<IntPtr, IntPtr>)GetVSlot(ElemMgrStatic, 21);
                IntPtr pSt = fnNewSt(ElemMgrStatic);
                var fnOpen = (delegate* unmanaged[Thiscall]<IntPtr, char*, int, int>)GetVSlot(pSt, 5);
                int openOk;
                fixed (char* pPath = fullPath) openOk = fnOpen(pSt, pPath, 0);
                if (openOk == 0) return 0;

                string src = FnTextBaseGetText != null ? ReadCStringW(FnTextBaseGetText(pSt)) : ReadCStringW(pSt + 0x34);
                AssignCStringW(pOutSrcCStr, src);
                AssignCStringW(pOutExtraCStr, "");
                if (pOutProgType != IntPtr.Zero) *(int*)pOutProgType = progType;
                return 1;
            }
            else if (fileType is 0x51 or 0x52) // User ST .FB (0x51) or .FC (0x52)
            {
                if (FnGetUdDataByName == null) return 0;
                IntPtr pUd = FnGetUdDataByName(MakeByValCStringW(caption), 0);
                if (pUd == IntPtr.Zero && fileType == 0x52 && FnLoadFcStatic != null)
                    pUd = FnLoadFcStatic(MakeByValCStringW(caption));
                if (pUd == IntPtr.Zero) return 0;
                IntPtr pInner = *(IntPtr*)(pUd + 0x38);
                if (pInner == IntPtr.Zero) return 0;
                IntPtr pTxt = *(IntPtr*)(pInner + 0x68);
                if (pTxt == IntPtr.Zero) return 0;

                string src = ReadCStringW(FnTextBaseGetText(pTxt));
                AssignCStringW(pOutSrcCStr, src);
                AssignCStringW(pOutExtraCStr, caption.ToUpperInvariant());
                if (pOutProgType != IntPtr.Zero) *(int*)pOutProgType = progType;
                return 1;
            }
            else if (fileType is 0x31 or 0x32) // Library .FB (0x31) or .FC (0x32)
            {
                if (FnGetLibUdNameInfo == null || FnGetUdDataByName == null) return 0;
                IntPtr libCStr = MakeByValCStringW("");
                IntPtr udCStr = MakeByValCStringW("");
                int infoOk = FnGetLibUdNameInfo(MakeByValCStringW(caption), &libCStr, &udCStr);
                string libName = ReadCStringW((IntPtr)(&libCStr));
                string udName = ReadCStringW((IntPtr)(&udCStr));
                CStringDtorW((IntPtr)(&libCStr));
                CStringDtorW((IntPtr)(&udCStr));
                if (infoOk == 0) return 0;

                string fullUdName = $"{libName}.{udName}";
                IntPtr pUd = FnGetUdDataByName(MakeByValCStringW(fullUdName), 1);
                if (pUd == IntPtr.Zero) return 0;
                IntPtr pInner = *(IntPtr*)(pUd + 0x38);
                if (pInner == IntPtr.Zero) return 0;
                IntPtr pTxt = *(IntPtr*)(pInner + 0x68);
                if (pTxt == IntPtr.Zero) return 0;

                string src = ReadCStringW(FnTextBaseGetText(pTxt));
                AssignCStringW(pOutSrcCStr, src);
                AssignCStringW(pOutExtraCStr, fullUdName.ToUpperInvariant());
                if (pOutProgType != IntPtr.Zero) *(int*)pOutProgType = (fileType == 0x31 ? 7 : 8);
                return 1;
            }
            return 0;
        }
        return 0;
    }

    public static void AssignCStringW(IntPtr pExistingCStr, string s)
    {
        if (pExistingCStr == IntPtr.Zero || CStringAssignW == null) return;
        fixed (char* p = s)
        {
            CStringAssignW(pExistingCStr, p);
        }
    }

    public static IntPtr MakeByValCStringW(string s)
    {
        IntPtr cstr = IntPtr.Zero;
        fixed (char* p = s)
        {
            CStringCtorW((IntPtr)(&cstr), p);
        }
        return cstr;
    }

    public static string ReadCStringW(IntPtr cstrFieldPtr)
    {
        if (cstrFieldPtr == IntPtr.Zero) return "";
        IntPtr pBuf = *(IntPtr*)cstrFieldPtr;
        return pBuf == IntPtr.Zero ? "" : (Marshal.PtrToStringUni(pBuf) ?? "");
    }

    public static IntPtr GetVSlot(IntPtr obj, int slot)
    {
        IntPtr vtbl = *(IntPtr*)obj;
        return *((IntPtr*)vtbl + slot);
    }

    public static void DrainMessages()
    {
        while (PeekMessageW(out Win32Msg msg, IntPtr.Zero, 0, 0, 1))
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    public static (bool Completed, IntPtr WParam, IntPtr LParam) WaitCompileFinished(int timeoutMs = 120_000)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            while (PeekMessageW(out Win32Msg msg, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
                // 0x0464 (WM_USER + 100) is the definitive compile-finished message for both CH123UCompiler and CH530Compiler
                if (msg.message == 0x0464)
                {
                    // Drain any trailing 0x0610 cross-reference post so background file handles close cleanly
                    Thread.Sleep(25);
                    DrainMessages();
                    return (true, msg.wParam, msg.lParam);
                }
            }
            Thread.Sleep(10);
        }
        return (false, IntPtr.Zero, IntPtr.Zero);
    }
}
