---
name: inovance-autoshop
description: Zero-GUI headless MCP engineering workflow for Inovance AutoShop PLCs (H5U, Easy500/300, H3U/H2U/H1U, ITU7000) covering hardware, motion axes, MC_*, IEC types, LD/ST/FB/FC/INT, native compilation, and HMI export.
version: 1.0.0
author: Open Source Industrial MCP
license: MIT
platforms: [windows]
metadata:
  hermes:
    tags: [plc, inovance, autoshop, industrial-automation, motion-control, ladder, structured-text, h5u, h3u, easy521, ethercat, hmi]
    related_skills: []
---

# Inovance AutoShop v1.0 Headless PLC Engineering Workflow

## When to Use

Use this skill whenever creating, editing, inspecting, decompiling, configuring, or natively compiling Inovance PLC programs (`.hcp` projects and `.hcpp` single-file archives) for **H5U / H5U-A8/A16 / Easy521-523 / Easy510-511 / Easy320-321 / Easy301-302 / ITU7000** (`H530` architecture) or **H3U / H2U / H1U / H0U** (`H123U` architecture) via `inovance-autoshop-mcp`.

---

## 1. Environment, Model & Live Instruction Discovery

1. **Doctor Check**: Call `autoshop_doctor` to confirm local AutoShop BYOI installation (`V4.10+`, tested on `V4.12.0.3`), x86 native compiler DLLs, and LLVM ST toolchain (`StLang.exe` + `ld.lld.exe`).
2. **Model Selection**: Call `autoshop_list_models` to confirm whether the CPU belongs to:
   - **`H530` Architecture** (`H5U`, `H5U-A8/A16`, `Easy521/522/523`, `Easy510/511`, `Easy320/321`, `ITU7000`):
     - Full IEC 61131-3 types: multi-table `.gvt` globals, `RETAIN`, 1D–3D `ARRAY`, `ENUM` (`.enum`), `STRUCT` (`.stru`).
     - Full POU set: multi-branch Ladder (`.LD`), Structured Text subroutines (`.ST`), ST & LD Function Blocks (`.FB` + `功能块实例.fbi`), ST & LD Functions (`.FC` + `FCInstTbl.fci`), Timed/Input Interrupts (`INT_*`), `.flib` libraries.
     - Full Motion Control & Hardware: Pulse / Virtual / EtherCAT servo axes (`EtherCat.dat` + `MaxMCID`), `MC_*` native compilation, GL20 local expansion modules (`GL20ModuleCfg.data`), Ethernet IP / Modbus-TCP & COM0/COM1 Modbus-RTU.
   - **`H123U` Architecture** (`H3U`, `H3U-XA`, `H3S`, `H2U-XP`, `H1U-XP`, `H0U-XP`):
     - Classic soft-element architecture (`X`/`Y` octal, `M`, `S`, `T`, `C`, `D`, `R`).
     - Multi-branch graphical Ladder (`MAIN.LD`, `SBR_000.LD`, `INT_0.LD`), Device Symbol Table (`VarList.gdt`), native `CH123UCompiler` binary `.prg` output. Does **not** support ST, FB, FC, STRUCT, ENUM, or `MC_*`.
3. **Zero-Hallucination Live Instruction Query**:
   - Before writing any unfamiliar instruction, `MC_*` motion block, interrupt ID, or GL20 expansion module, call `autoshop_search_instructions(model="H5U", query="MC_MoveAbsolute", category="motion")` (or `category="module"` / `"interrupt"` / `"device"`). It reads the exact operand count, direction (`IN`/`OUT`), data types, Ladder IL template, and ST call template live from the local CPU DLL and vendor XML!

---

## 2. Declarative One-Shot Build (`autoshop_build_project`) & Strict Dependency Order

Always prefer `.hcpp` output paths (e.g. `./output/MyStation.hcpp`); the server maintains `<stem>_project/` and packs a verified `PPCH v0x0300` (zlib + IEEE CRC-32) archive aligned to AutoShop V4.12 (0 popups, 0 lower-version backup notice). Legacy `PPCH v0x0200` is also supported in `autoshop_unpack_hcpp` / `autoshop_pack_hcpp`.

`autoshop_build_project` enforces AutoShop's strict resolution order automatically:
1. `.flib` user libraries (`libraries`)
2. Hardware configuration (`hardware`: `plcIp`, `subnetMask`, `gateway`, `modbusTcpPort`, `comPorts`, `localModules`)
3. Motion Control axes (`motionAxes`: `Pulse` / `EtherCAT` / `Virtual` + `etherCatCycleUs`) — must precede `MC_*` POUs
4. IEC `ENUM` types (`enums` -> `*.enum`, `FileType=89`)
5. IEC `STRUCT` types (`structs` -> `*.stru`, supports 1D–3D arrays & enum fields)
6. Custom Functions `FC` & Function Blocks `FB` (both `language: "ST"` and `language: "LD"`)
7. Named Global Variable Tables (`variableTables`) & default `MainVar` (`variables`: primitives, `ARRAY`, `ENUM`, `STRUCT`, `RETAIN`, soft-element bindings, and FB instances)
8. Subroutines (`SBR_*`) and Interrupts (`INT_*` with `interruptEvent` & `timerMs`)
9. `MAIN.LD`
10. Native headless compilation (`autoshop_compile_project`) & optional HMI tag CSV export (`hmiExport`)

---

## 3. Dual-Architecture Ladder IL & IEC Syntax Reference

- **Contacts & Coils**: `LD`, `LDI`, `LDP`, `LDF`, `AND`, `ANDI` (H530) / `ANI` (H123U — auto-normalized), `OR`, `ORI`, `ORB` (parallel multi-contact block), `ANB` (series of parallel blocks), `MPS`/`MRD`/`MPP` (multi-output vertical branches, every `MPS` must pair with one `MPP`), `OUT`, `SET`, `RST`, `PLS`, `PLF`.
- **Timers**:
  - **H123U (`H3U/H2U/H1U`)**: `OUT T0 K50` (`T0..T199` = 100ms base -> 5.0s; `T200..T245` = 10ms base).
  - **H530 (`H5U/Easy`)**: `TONR <PT_ms> <Reset_BOOL_or_-> <Q_BOOL_or_-> <ET_DINT_or_->`, e.g. `TONR K1500 - g_bTimerDone g_diElapsedMs`.
- **Arrays (`H530`)**: Both IEC syntax (`ARRAY[0..3] OF REAL`, `ARRAY[0..1, 0..2] OF INT`) and native AutoShop syntax (`REAL[4]`, `INT[2,3]`) are accepted and automatically normalized. Access in ST with 0-based comma-separated indices (`arPos[0]`, `g_arMatrix[0, 1]`).
- **ENUMs (`H530`)**: AutoShop ST uses unscoped global enumerator identifiers: `g_eState := STATE_IDLE;` (do **not** prefix with `E_PickPlaceState.`).
- **Functions (`FC`) vs Function Blocks (`FB`)**:
  - `FC` is stateless (no instance variable needed; auto-generates `FCInstTbl.fci`): call in ST as `FC_ScaleLinear(iRaw := x, rOut => y);`.
  - `FB` retains static `VAR` state and requires an instance variable declared in `variables` with `dataType: "<FBType>"`. Call in Ladder via `CALL_FB FB_Name fbInst <positional args...>` or in ST via `fbInst(In := x, Out => y);`.
  - Both `FB` and `FC` support `language: "ST"` and `language: "LD"`.
- **Interrupts (`INT_*`)**:
  - H530: `TIMED_1`..`TIMED_4` (`0x0201`..`0x0204`) with `timerMs`, or `X0`..`X3` (`0x0100`..`0x0103`).
  - H123U: `TIMED_0`..`TIMED_2` (`26`..`28`) with `timerMs`, `X0`..`X7` falling (`0`..`7`) or rising (`10`..`17`), `HSC_0`..`HSC_5` (`20`..`25`).

---

## 4. Motion Control (`MC_*`) Quick Signatures (H5U / Easy)

Always configure axes via `autoshop_configure_motion_axes` (or `motionAxes` in `autoshop_build_project`) before compiling `MC_*` calls. Note that Inovance `ErrorID` is **`INT`** (16-bit) and `MC_MoveAbsolute` uses **`CurveType`** (`INT`) and **`Direction`** (`INT`) — not `Jerk`/`BufferMode`:

```iecst
MC_Power(Enable := g_bSysEnabled, Axis := Axis_X, Status => bReady, Busy => bBusy, Error => bErr, ErrorID => iErrId);
MC_Home(Execute := bHomeReq, Axis := Axis_X, Position := 0.0, Done => bHomed, Busy => bBusy, CommandAborted => , Error => bErr, ErrorID => iErrId);
MC_MoveAbsolute(Execute := bMoveReq, Axis := Axis_X, Position := rTarget, Velocity := 200.0, Acceleration := 2000.0, Deceleration := 2000.0, CurveType := 0, Direction := 0, Done => bInPos, Busy => bBusy, CommandAborted => , Error => bErr, ErrorID => iErrId);
MC_Stop(Execute := bStopReq, Axis := Axis_X, Deceleration := 5000.0, CurveType := 0, Done => , Busy => , Error => , ErrorID => );
MC_Reset(Execute := bResetReq, Axis := Axis_X, Done => , Busy => , Error => , ErrorID => );
```

---

## 5. HMI Export & Mandatory Verification Checklist

1. **HMI Variable Export**: Call `autoshop_export_hmi_tags` (`format: "ebpro_csv"` for Weintek EasyBuilder Pro, `"autoshop_csv"` for Inovance InoTouch / AutoShop standard CSV, or `"json"`). Struct fields are automatically expanded and standard Inovance Modbus addresses (`0x`/`1x`/`4x`) are calculated.
2. **Mandatory Zero-Error Native Compile**: Never deliver an uncompiled project. Verify `autoshop_compile_project` returns `ok: true`, `errorCount: 0`, and non-empty `.prg` artifacts (`Output.prg`, `userprog.prg`).
3. **Octal Physical I/O**: `X` and `Y` are strictly octal (`X0..X7, X10..X17`; never `X8` or `Y9`).
