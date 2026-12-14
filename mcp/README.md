# Inovance AutoShop MCP (`inovance-autoshop-mcp`) v1.0

Zero-GUI headless **Model Context Protocol (MCP)** server, CLI, and Agent Skill for **Inovance (汇川技术) AutoShop** PLC engineering (`.hcp` projects and `.hcpp` single-file archives).

Built on a strict **BYOI (Bring Your Own Installation)** architecture: this repository distributes **zero proprietary vendor binaries**. At runtime, a lightweight `.NET 8` 32-bit (`x86`) headless worker dynamically loads the user's locally installed AutoShop native engine (`InterfaceMgr.dll`, `ElementEntity.dll`, `H530SysResMgr.dll`, `STCompiler.dll`, `H530Converter.dll`, `Converter.dll`, plus LLVM `StLang.exe` & `ld.lld.exe`) with **zero visible windows, zero modal popups, and zero lower-version backup warnings**.

---

## What's New in v1.0

- **22 MCP Tools + 3 MCP Resources + 3 MCP Prompts** so any external AI agent can discover live CPU instructions, author full multi-axis PLC projects, natively compile, and export HMI tags with zero hallucinations.
- **Full Motion Control & Hardware Configuration (H530)**:
  - Pulse / Virtual / EtherCAT servo axes (`EtherCat.dat` + `MaxMCID`) with live `AxisMgrCallBack` so `MC_Power`, `MC_Home`, `MC_MoveAbsolute`, `MC_MoveRelative`, `MC_MoveVelocity`, `MC_Stop`, and `MC_Reset` compile natively with **0 errors**.
  - Ethernet IP / subnet / gateway / Modbus-TCP port (`config.ini`), COM0/COM1 RS485 Modbus-RTU parameters, and `GL20-*` local expansion I/O modules (`GL20ModuleCfg.data`) with automatic octal `X`/`Y` addressing.
- **Full IEC 61131-3 Types & POU Lifecycle**:
  - Custom `ENUM` (`.enum`, `FileType=89`), `STRUCT` (`.stru`), 1D–3D `ARRAY`s (accepts both IEC `ARRAY[0..3] OF REAL` / `ARRAY[0..1, 0..2] OF INT` and native `REAL[4]` / `INT[2,3]`), and multiple named Global Variable Tables (`.gvt`).
  - Both **ST and LD** custom Functions (`.FC` + `FCInstTbl.fci`) and Function Blocks (`.FB` + `功能块实例.fbi`).
  - Timed & Input Interrupt POUs (`INT_*`) with event ID binding and `timerMs` on both H530 and H123U.
  - Complete CRUD: variable deletion, POU rename/delete, `.flib` user library import, and `PPCH v0x0200` + `v0x0300` `.hcpp` archive support.
- **Live Zero-Hallucination Instruction Catalog & HMI Export**:
  - `autoshop_search_instructions` parses the user's local CPU device DLL (`H5U.dll`, `H3U.dll`, etc.), `SysDataTypeDef.xml`, `SysVarDef.xml`, and `localModule.xml` live at runtime.
  - `autoshop_export_hmi_tags` expands STRUCTs, computes standard Inovance Modbus mappings (`0x`/`1x`/`4x`), and exports **Weintek EasyBuilder Pro CSV (`ebpro_csv`)**, **Inovance InoTouch / AutoShop CSV (`autoshop_csv`)**, or JSON.

---

## Dual-Architecture PLC Coverage (50+ Models)

| Capability | H530 Architecture (`H5U`, `H5U-A8/A16`, `Easy521/522/523`, `Easy510/511`, `Easy320/321/301/302`, `ITU7000`) | H123U Architecture (`H3U`, `H3U-XA`, `H3S`, `H2U-XP`, `H1U-XP`, `H0U-XP`) |
| --- | --- | --- |
| Languages | Graphical Ladder (`.LD`) + Structured Text (`.ST`) + ST/LD `.FB` & `.FC` | Graphical Ladder (`.LD`) |
| Variables & Types | Multi-GVT `.gvt`, `RETAIN`, 1D–3D `ARRAY`, `ENUM` (`.enum`), `STRUCT` (`.stru`), FB instances (`.fbi`) | Classic Device Symbol & Comment Table (`VarList.gdt`, octal `X`/`Y`, `M`/`S`/`T`/`C`/`D`/`R`) |
| Interrupts | Timed (`TIMED_1..4`) & Input (`X0..X3`) in ST or LD | Timed (`TIMED_0..2`), Input (`X0..X7` rise/fall), `HSC_0..5` in LD |
| Motion & Fieldbus | Pulse / Virtual / EtherCAT axes (`EtherCat.dat`), `MC_*`, GL20 local I/O, Ethernet Modbus-TCP, COM RTU | Classic high-speed pulse instructions (`DDRVI`/`DDRVA`/`ZRN`) |
| Native Compiler | `CSTCompiler` + LLVM `StLang.exe` + `ld.lld.exe` + `CH530Compiler` -> `Output.prg` & `userprog.prg` | `CH123UCompiler` -> downloadable `.prg` |

*(Scope note: offline engineering, project authoring, compilation, and HMI export only; online PLC download/monitoring and offline simulator are intentionally excluded.)*

---

## Architecture

```text
+-----------------------------------+       Base64 JSON IPC        +---------------------------------------+
|  inovance-autoshop-mcp (.NET 8)   | <--------------------------> |  InovanceAutoshop.Worker (.NET 8 x86) |
|  - MCP JSON-RPC 2.0 (stdio)       |   @@AUTOSHOP_REQ@@ / RES@@   |  - Headless MFC90U CWinApp host       |
|  - 22 Tools, 3 Resources,         |                              |  - Live AxisMgrCallBack (ops 0..16)   |
|    3 Prompts + Direct CLI         |                              |  - H530 & H123U Compilers + LLVM ST   |
+-----------------------------------+                              +---------------------------------------+
```

---

## Prerequisites

1. **Windows 10 / 11 (x64 or x86)**
2. **.NET 8.0 SDK** (`dotnet --version`)
3. **Inovance AutoShop V4.10+** installed locally (verified on **AutoShop V4.12.0.3**).
   - Auto-discovered via `AUTOSHOP_DIR` / `AUTOSHOP_EXE`, Windows Uninstall Registry, or standard installation paths (`<Drive>:\Inovance Control\AutoShop`, `<Drive>:\Inovance\AutoShop_*`, etc.).

---

## Build & Test

```bash
# Build all projects (MCP Server, x86 Native Worker, and xUnit Test Suite)
dotnet build -c Release InovanceAutoshopMcp.sln

# Run full unit + live MCP protocol + native compiler E2E tests
dotnet test -c Release InovanceAutoshopMcp.sln
```

---

## Cross-Agent MCP Setup

### Claude Desktop / Cursor / Windsurf / Antigravity (`mcp.json`)

```json
{
  "mcpServers": {
    "inovance-autoshop": {
      "command": "C:/path/to/inovance-autoshop-mcp/src/InovanceAutoshop.McpServer/bin/Release/net8.0/inovance-autoshop-mcp.exe",
      "args": ["serve"],
      "env": {
        "AUTOSHOP_DIR": "C:/Inovance Control/AutoShop"
      }
    }
  }
}
```

### Claude Code / Codex CLI

```bash
claude mcp add inovance-autoshop -- "C:/path/to/inovance-autoshop-mcp/src/InovanceAutoshop.McpServer/bin/Release/net8.0/inovance-autoshop-mcp.exe" serve
```

### Hermes Agent / Agent Skills

Copy or link [`skills/inovance-autoshop/SKILL.md`](./skills/inovance-autoshop/SKILL.md) into your agent's skills directory, and register the MCP server in `config.yaml` with `command: C:/path/to/inovance-autoshop-mcp/.../inovance-autoshop-mcp.exe` and `args: ["serve"]`.

*(If AutoShop is installed in a standard directory or registered in Windows Uninstall, `AUTOSHOP_DIR` is optional.)*

---

## CLI Usage & Flagship Examples

Every MCP tool can be invoked directly from the command line (pass JSON arguments via `@file.json` on Windows PowerShell to avoid shell quote stripping):

```bash
# 1. Verify local AutoShop installation & native compiler readiness
inovance-autoshop-mcp cli autoshop_doctor

# 2. Search live CPU instructions & exact MC_* signatures directly from H5U.dll
inovance-autoshop-mcp cli autoshop_search_instructions @query_mc.json

# 3. Build & natively compile any of the 4 included flagship projects
inovance-autoshop-mcp cli autoshop_build_project @examples/specs/h5u_multiaxis_pick_place.json
inovance-autoshop-mcp cli autoshop_build_project @examples/specs/h5u_dual_pump_pid_station.json
inovance-autoshop-mcp cli autoshop_build_project @examples/specs/easy521_packaging_line.json
inovance-autoshop-mcp cli autoshop_build_project @examples/specs/h3u_three_pump_water_supply.json
```

### Included Flagship Projects (All Natively Compiled with 0 Errors)

| Flagship Project | Target CPU | Highlights | Spec |
| --- | --- | --- | --- |
| **1. Multi-Axis Servo Pick-and-Place** | `H5U` (`H530`) | Pulse (`Axis_X`) + EtherCAT (`Axis_Z`, unbound until physical ESI XML is attached) + Virtual (`Axis_Master`) axes, `MC_Power`/`MC_Home`/`MC_MoveAbsolute`/`MC_Stop`/`MC_Reset`, `ENUM`, `STRUCT` + 1D/2D `ARRAY`s, ST `FC`, LD `FB`, ST `FB`, 10ms `INT_10MS`, Multi-GVT (`HMI_Vars`), `GL20-0808ETN`, Ethernet Modbus-TCP, COM0 RTU, Weintek EBPro HMI CSV | [`h5u_multiaxis_pick_place.json`](./examples/specs/h5u_multiaxis_pick_place.json) |
| **2. Dual-Pump Constant-Pressure PID Station** | `H5U-1614MTD` (`H530`) | Custom `STRUCT`s, `RETAIN` parameters, custom ST `FB_PumpDrive`, ST PID subroutine, `TONR` rotation timer, multi-branch `MAIN.LD` | [`h5u_dual_pump_pid_station.json`](./examples/specs/h5u_dual_pump_pid_station.json) |
| **3. Smart Sorting & Packaging Line** | `Easy521-0808TN` (`H530`) | `ST_PackRecipe` `RETAIN` struct, `FB_ConveyorZone`, `SBR_BATCH_COUNT`, `TONR` diverter delay, rising-edge `ANDP` | [`easy521_packaging_line.json`](./examples/specs/easy521_packaging_line.json) |
| **4. Three-Pump Water Supply System** | `H3U-3232MT` (`H123U`) | 28 Chinese `VarList.gdt` device symbols, ring-rotation state machine, `T0`/`T1`/`T2` timers, multi-branch `ORB`/`MPS`/`MRD`/`MPP`, `CALL SBR_000` | [`h3u_three_pump_water_supply.json`](./examples/specs/h3u_three_pump_water_supply.json) |

---

## MCP Reference

### Tools (22)

| Category | Tool | Description |
| --- | --- | --- |
| **Environment & Discovery** | `autoshop_doctor` | Verify BYOI AutoShop installation, x86 native DLLs, and LLVM ST toolchain |
| | `autoshop_list_models` | Query supported PLC models, `GCMModal`, architecture (`H530` vs `H123U`), and step capacity |
| | `autoshop_search_instructions` | Query live CPU instruction signatures (`MC_*`, `TONR`, etc.), soft-element ranges, interrupts, system XMLs, and GL20 modules |
| **Project & Archive** | `autoshop_create_project` | Create a clean from-scratch `.hcp` / `.hcpp` project aligned to V4.12 version stamps |
| | `autoshop_inspect_project` | Inspect CPU, POUs (IL/ST/FB/FC/INT), ENUMs, STRUCTs, multi-GVT variables / H3U symbols, hardware, motion axes, and `.prg` artifacts |
| | `autoshop_unpack_hcpp` | Unpack `.hcpp` (`PPCH v0x0200` & `v0x0300`) with IEEE CRC-32 verification |
| | `autoshop_pack_hcpp` | Pack `.hcp` folder into `.hcpp` (`v0x0300` default, or `v0x0200`) |
| | `autoshop_import_library` | Import a `.flib` user library into an H530 project and register it in `.hcp` |
| **Hardware & Motion** | `autoshop_configure_hardware` | Configure Ethernet IP / Modbus-TCP, COM0/COM1 RTU, `GL20-*` expansion modules, and optional axes |
| | `autoshop_configure_motion_axes` | Configure Pulse / EtherCAT / Virtual motion axes in `EtherCat.dat` + `.hcp` `MaxMCID` |
| **IEC Data Types & Variables** | `autoshop_upsert_enums` | Create or update IEC `ENUM` types (`.enum`, `FileType=89`) |
| | `autoshop_upsert_structs` | Create or update IEC `STRUCT` types (`.stru`, including 1D–3D arrays & ENUMs) |
| | `autoshop_upsert_variables` | Upsert multi-GVT global variables (`RETAIN`, arrays, FB instances, soft-element aliases) or H123U `VarList.gdt` symbols |
| | `autoshop_delete_variables` | Delete variables / FB instances (H530) or device symbols (H123U) |
| **POU Authoring** | `autoshop_write_ladder_il` | Author multi-branch Ladder `MAIN`, `SBR_*`, `INT_*`, LD `FB`, or LD `FC` with round-trip IL verification |
| | `autoshop_upsert_st_pou` | Author ST `SBR_*`, ST `INT_*`, ST `FB`, or ST `FC` with formal parameters |
| | `autoshop_read_pou` | Read decompiled Ladder IL, ST source, parameters, or ENUM/STRUCT members for any POU/type |
| | `autoshop_rename_pou` | Rename a non-MAIN POU, STRUCT, ENUM, or variable table and sync `.hcp` |
| | `autoshop_delete_pou` | Delete a non-MAIN POU or data type from `.hcp` / `.hcpp` |
| **Build & HMI Export** | `autoshop_compile_project` | Run AutoShop's native headless compiler (`CSTCompiler` + `CH530Compiler` / `CH123UCompiler`) |
| | `autoshop_build_project` | One-shot declarative builder handling full dependency ordering, native compile, HMI export, and `.hcpp` packing |
| | `autoshop_export_hmi_tags` | Export expanded HMI tag tables with Modbus mappings to Weintek EBPro CSV, InoTouch/AutoShop CSV, or JSON |

### MCP Resources (3)

- `inovance://guide/architecture-and-il` — H530 vs H123U dialect, timers, 1D–3D arrays, unscoped ENUMs, `FC` vs `FB`, and interrupts
- `inovance://guide/motion-control-mc` — Pulse/EtherCAT/Virtual axis setup and verified `MC_*` ST calling patterns
- `inovance://guide/declarative-build-schema` — Ready-to-use `autoshop_build_project` JSON template

### MCP Prompts (3)

- `design_h5u_motion_project` — End-to-end workflow for H5U/Easy motion, hardware, IEC logic, compilation, and HMI export
- `design_h3u_ladder_project` — End-to-end workflow for H3U/H2U/H1U classic Ladder projects
- `diagnose_and_fix_compile_errors` — Iterative workflow to inspect, look up live signatures, and fix compiler diagnostics

---

## License & Notice

Released under the [MIT License](./LICENSE).
`Inovance` and `AutoShop` are trademarks of Shenzhen Inovance Technology Co., Ltd. (深圳市汇川技术股份有限公司). This project is an independent open-source interoperability bridge and distributes zero proprietary vendor files.
