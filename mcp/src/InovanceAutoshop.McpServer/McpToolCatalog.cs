using System.Text.Json;
using System.Text.Json.Nodes;

namespace InovanceAutoshop.McpServer;

public sealed record McpToolDefinition(string Name, string Action, string Description, JsonObject InputSchema);
public sealed record McpResourceDefinition(string Uri, string Name, string Description, string MimeType, string Content);
public sealed record McpPromptArgument(string Name, string Description, bool Required);
public sealed record McpPromptDefinition(string Name, string Description, IReadOnlyList<McpPromptArgument> Arguments);

public static class McpToolCatalog
{
    public static readonly IReadOnlyList<McpToolDefinition> Tools = BuildTools();
    public static readonly IReadOnlyList<McpResourceDefinition> Resources = BuildResources();
    public static readonly IReadOnlyList<McpPromptDefinition> Prompts = BuildPrompts();

    public static McpToolDefinition? FindTool(string name) =>
        Tools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    public static McpResourceDefinition? FindResource(string uri) =>
        Resources.FirstOrDefault(r => string.Equals(r.Uri, uri, StringComparison.OrdinalIgnoreCase));

    public static McpPromptDefinition? FindPrompt(string name) =>
        Prompts.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

    public static string RenderPrompt(string name, JsonElement? arguments)
    {
        string GetArg(string key, string fallback)
        {
            if (arguments.HasValue && arguments.Value.ValueKind == JsonValueKind.Object &&
                arguments.Value.TryGetProperty(key, out JsonElement v) && v.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(v.GetString()))
            {
                return v.GetString()!.Trim();
            }
            return fallback;
        }

        return name.ToLowerInvariant() switch
        {
            "design_h5u_motion_project" => $"""
                You are designing a complete, zero-GUI Inovance AutoShop H530-architecture PLC project for model '{GetArg("model", "H5U")}' at '{GetArg("projectPath", "output/MotionStation.hcpp")}'.
                Requirements: {GetArg("requirements", "Multi-axis servo/pulse pick-and-place station with homing, absolute positioning, safety interlocks, recipe struct/enum/array, custom FC/FB, timed interrupt, and HMI tag export.")}

                Follow this exact engineering workflow:
                1. Call `autoshop_doctor` and `autoshop_search_instructions` (e.g. query='MC_', category='motion' and query='TONR') to confirm exact operand signatures for the target CPU.
                2. Plan hardware & motion: Ethernet IP / Modbus-TCP port, COM RTU ports, GL20 local expansion modules, and Pulse / Virtual / EtherCAT motion axes (`configure_motion_axes`).
                3. Plan IEC types in dependency order: ENUMs (`upsert_enums`) -> STRUCTs with 1D-3D arrays (`upsert_structs`) -> Functions `FC` & Function Blocks `FB` (ST or LD) -> Multi-GVT global variables & FB instances (`upsert_variables`) -> Subroutines `SBR_*`, Interrupts `INT_*`, and `MAIN.LD`.
                4. Build the project in one shot via `autoshop_build_project` (or step-by-step) and verify `compile.ok == true` and `errorCount == 0`.
                5. Export HMI tags via `autoshop_export_hmi_tags` (Weintek EBPro CSV / InoTouch AutoShop CSV) and return a concise I/O, axis, and diagnostic summary.
                """,
            "design_h3u_ladder_project" => $"""
                You are designing a complete Inovance AutoShop H123U-architecture Ladder project for model '{GetArg("model", "H3U-3232MT")}' at '{GetArg("projectPath", "output/H3U_Control.hcpp")}'.
                Requirements: {GetArg("requirements", "Industrial sequential & pump/motor control with device symbols, multi-branch ladder interlocks, timers/counters, subroutine CALL, and timed interrupt.")}

                Follow these H123U architecture rules strictly:
                1. Call `autoshop_search_instructions` with model='{GetArg("model", "H3U-3232MT")}' whenever unsure of an instruction or soft-element range.
                2. H123U supports Ladder Diagram (.LD) and VarList.gdt device symbols (`X0..X377` octal, `Y0..Y377` octal, `M`, `S`, `T`, `C`, `D`, `R`). Do NOT use ST, FB, FC, STRUCT, or ENUM on H123U.
                3. Use `ANI` (auto-normalized from `ANDI`), `OUT T0 K50` for timers (100ms base for T0..T199), `CALL SBR_000` for subroutines, and `pouKind='INT'` with `interruptEvent='TIMED_0'` (id=26) + `timerMs` for timed interrupts.
                4. Build & verify with `autoshop_build_project` (confirm 0 compile errors) and export HMI tags with `autoshop_export_hmi_tags`.
                """,
            "diagnose_and_fix_compile_errors" => $"""
                Inspect and fix all compilation errors in the Inovance AutoShop project at '{GetArg("projectPath", "project.hcpp")}':
                1. Run `autoshop_compile_project` to collect exact ErrorCenter and ST pretreat diagnostics (file name, line number, error code, message).
                2. Run `autoshop_inspect_project` to examine architecture (H530 vs H123U), configured axes, ENUM/STRUCT definitions, variables, and POU source.
                3. For unknown instruction syntax, operand count, or motion FB pin names, query `autoshop_search_instructions` for the project's exact CPU model.
                4. Apply targeted fixes (`upsert_enums`, `upsert_structs`, `upsert_variables`, `configure_motion_axes`, `upsert_st_pou`, `write_ladder_il`) and re-run `autoshop_compile_project` until `ok == true` and `errorCount == 0`.
                """,
            _ => $"Unknown prompt '{name}'."
        };
    }

    private static IReadOnlyList<McpToolDefinition> BuildTools()
    {
        return new List<McpToolDefinition>
        {
            new(
                "autoshop_doctor",
                "doctor",
                "Check local Inovance AutoShop installation (BYOI auto-discovery), loaded x86 native compiler DLLs, LLVM ST toolchain (StLang.exe + ld.lld.exe), and supported PLC series.",
                Schema(new JsonObject(), Array.Empty<string>())
            ),
            new(
                "autoshop_list_models",
                "list_models",
                "List supported Inovance PLC CPU models from AutoShop's live device catalog (H5U, H5U-A8/A16, Easy521/522/523, Easy510/511, Easy320/321/301/302, H3U, H2U-XP, H1U-XP, ITU7000) including architecture (H530 vs H123U) and step capacity.",
                Schema(new JsonObject
                {
                    ["series"] = Prop("string", "Optional series filter (e.g. 'H5U', 'Easy500', 'Easy300', 'H3U', 'H2U', 'H1U')."),
                    ["architecture"] = Prop("string", "Optional architecture filter: 'H530' (supports IEC variables, ENUM, STRUCT, ARRAY, ST, FB, FC, Motion MC_*) or 'H123U' (classic soft-element Ladder)."),
                    ["query"] = Prop("string", "Optional substring filter on model alias or description (e.g. '521', '321', 'H3U').")
                }, Array.Empty<string>())
            ),
            new(
                "autoshop_search_instructions",
                "search_instructions",
                "Query live CPU instruction signatures, operand directions/data types, Ladder IL & ST call templates, soft-element address ranges, interrupt event IDs, system data types/variables, and GL20 local expansion module catalog directly from the local AutoShop installation. Use this before writing unfamiliar instructions or MC_* motion blocks to eliminate hallucinations.",
                Schema(new JsonObject
                {
                    ["model"] = Prop("string", "Target PLC model (e.g. 'H5U', 'Easy521', 'H3U'). Defaults to 'H5U'."),
                    ["query"] = Prop("string", "Search keyword (e.g. 'MC_MoveAbsolute', 'MC_Power', 'TONR', 'PID', 'MODBUS', 'GL20', '定时'). Omit to list top entries."),
                    ["category"] = Prop("string", "Filter scope: 'all' (default), 'instruction', 'motion'/'mc', 'device'/'soft_elem', 'interrupt', 'sys_type', 'sys_var', or 'module'/'gl20'."),
                    ["limit"] = Prop("integer", "Maximum matched items to return (default: 25, max: 200).")
                }, Array.Empty<string>())
            ),
            new(
                "autoshop_unpack_hcpp",
                "unpack_hcpp",
                "Unpack an Inovance single-file .hcpp archive (supports both PPCH v0x0200 GBK legacy and PPCH v0x0300 UTF-8 + CRC32) into a directory containing .hcp and native POU/variable/config files.",
                Schema(new JsonObject
                {
                    ["hcppPath"] = Prop("string", "Absolute path to the source .hcpp file."),
                    ["outputDir"] = Prop("string", "Optional destination directory. Defaults to <stem>_unpacked beside the .hcpp file.")
                }, ["hcppPath"])
            ),
            new(
                "autoshop_pack_hcpp",
                "pack_hcpp",
                "Pack an Inovance .hcp project directory into a verified single-file .hcpp archive (PPCH v0x0300 zlib + CRC32 by default, or legacy v0x0200) ready to open directly in AutoShop.exe.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcp file or project directory."),
                    ["outputPath"] = Prop("string", "Optional destination .hcpp file path."),
                    ["containerVersion"] = Prop("string", "Optional PPCH format version: '0x0300' (default, AutoShop 4.10-4.12) or '0x0200' (legacy compatibility).")
                }, ["projectPath"])
            ),
            new(
                "autoshop_create_project",
                "create_project",
                "Create a clean, zero-template-dependency Inovance PLC project (.hcp or .hcpp) aligned to the local AutoShop V4.12 version stamp (zero lower-version backup warning) for any supported model.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Target .hcpp or .hcp file path (e.g. 'D:/Projects/PumpCtrl.hcpp'). Passing .hcpp automatically creates the working project folder and packs the .hcpp archive."),
                    ["model"] = Prop("string", "Target PLC model or ordering part number (e.g. 'H5U', 'Easy521', 'Easy320', 'H3U-3232MT', 'H2U-XP'). Defaults to 'H5U'."),
                    ["description"] = Prop("string", "Optional engineering project description stored in .hcp."),
                    ["mainLadderIl"] = Prop("string", "Optional initial Ladder IL instructions for MAIN.LD."),
                    ["packHcpp"] = Prop("boolean", "Optional override to force or skip .hcpp single-file archive generation.")
                }, ["projectPath"])
            ),
            new(
                "autoshop_inspect_project",
                "inspect_project",
                "Inspect an Inovance .hcp or .hcpp project: CPU model, architecture (H530 vs H123U), all POUs (MAIN/SBR/INT Ladder IL, ST subroutines/interrupts, ST & LD Function Blocks .FB and Functions .FC), ENUMs, STRUCTs, multi-GVT Global Variables / FB Instances / H3U Symbols, imported .flib libraries, hardware/Ethernet/GL20/Motion Axis config, and compiled .prg artifacts.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp archive, .hcp file, or project folder."),
                    ["includePouSource"] = Prop("boolean", "Include decompiled Ladder IL and ST/FB/FC source code for all POUs (default: true).")
                }, ["projectPath"])
            ),
            new(
                "autoshop_configure_hardware",
                "configure_hardware",
                "Configure PLC Ethernet IP / subnet / gateway / Modbus-TCP port (config.ini + EtherCat.dat port TLVs), COM0/COM1 RS485 Modbus-RTU parameters (stationId, baudRate, timeoutMs), H5U/Easy GL20 local expansion modules (GL20ModuleCfg.data with automatic octal X/Y I/O addressing), and optionally motion axes.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["plcIp"] = Prop("string", "Optional PLC Ethernet IPv4 address (e.g. '192.168.1.88')."),
                    ["subnetMask"] = Prop("string", "Optional IPv4 subnet mask (e.g. '255.255.255.0')."),
                    ["gateway"] = Prop("string", "Optional IPv4 default gateway (e.g. '192.168.1.1')."),
                    ["modbusTcpPort"] = Prop("integer", "Optional Modbus-TCP server port (default 502)."),
                    ["comPorts"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Optional RS485/COM serial port configurations (port 0 or 1).",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["port"] = Prop("integer", "Serial port index: 0 (COM0) or 1 (COM1)."),
                                ["stationId"] = Prop("integer", "Modbus-RTU station address (1..247)."),
                                ["baudRate"] = Prop("integer", "Baud rate: 4800, 9600, 19200, 38400, 57600, or 115200."),
                                ["timeoutMs"] = Prop("integer", "Response timeout in milliseconds (50..30000).")
                            }
                        }
                    },
                    ["localModules"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Optional ordered list of GL20 local expansion modules on H5U/Easy (query exact models via autoshop_search_instructions category='module').",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["model"] = Prop("string", "Module model name or ID (e.g. 'GL20-0808ETN', 'GL20-1600END', 'GL20-0016ETN', 'GL20-4AD', 'GL20-4DA').")
                            },
                            ["required"] = new JsonArray("model")
                        }
                    },
                    ["baseOctalInputWord"] = Prop("integer", "Optional starting octal word for local expansion X inputs (default 1 => X10)."),
                    ["baseOctalOutputWord"] = Prop("integer", "Optional starting octal word for local expansion Y outputs (default 1 => Y10)."),
                    ["axes"] = new JsonObject { ["type"] = "array", ["description"] = "Optional motion axes array (same schema as autoshop_configure_motion_axes)." },
                    ["etherCatCycleUs"] = Prop("integer", "Optional EtherCAT/motion task cycle time in microseconds (e.g. 1000, 2000, 4000)."),
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath"])
            ),
            new(
                "autoshop_configure_motion_axes",
                "configure_motion_axes",
                "Configure Motion Control axes (Local Pulse axes, Virtual axes, or EtherCAT Servo axes) in EtherCat.dat + .hcp MaxMCID on H5U / Easy500 / Easy300 projects so MC_Power, MC_Home, MC_MoveAbsolute, MC_MoveRelative, MC_MoveVelocity, MC_Stop, and MC_Reset compile cleanly with zero errors.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["etherCatCycleUs"] = Prop("integer", "Optional EtherCAT/motion cycle period in microseconds (default: 2000)."),
                    ["axes"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Ordered list of motion axes to configure.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["axisId"] = Prop("integer", "Zero-based axis index (0, 1, 2...). Auto-assigned if omitted."),
                                ["name"] = Prop("string", "Axis symbolic identifier used in MC_* instructions (e.g. 'Axis_X', 'Axis_Z', 'Axis_Conveyor')."),
                                ["axisType"] = Prop("string", "'Pulse' (local high-speed pulse output), 'EtherCAT' (EtherCAT servo drive), or 'Virtual'."),
                                ["pulseChannel"] = Prop("integer", "Local pulse channel index (0..4 for Y0..Y4) when axisType='Pulse'."),
                                ["slaveStationId"] = Prop("integer", "EtherCAT slave station address (1..N) when axisType='EtherCAT'."),
                                ["slaveModelName"] = Prop("string", "EtherCAT drive model name (e.g. 'SV660N', 'IS620N')."),
                                ["isLinear"] = Prop("boolean", "True for linear axis (mm), false for rotary/modulo axis (deg). Default: true."),
                                ["pulsesPerRev"] = Prop("integer", "Encoder/pulse counts per motor revolution (default: 10000)."),
                                ["unitsPerRev"] = Prop("number", "User engineering units (mm or deg) per revolution (default: 10.0)."),
                                ["moduloPeriod"] = Prop("number", "Modulo period for rotary axes (default: 360.0)."),
                                ["gearNumerator"] = Prop("integer", "Electronic gear numerator (default: 1)."),
                                ["gearDenominator"] = Prop("integer", "Electronic gear denominator (default: 1)."),
                                ["maxVelocity"] = Prop("number", "Maximum velocity in user units/s (default: 500.0)."),
                                ["maxAcceleration"] = Prop("number", "Maximum acceleration in user units/s^2 (default: 5000.0)."),
                                ["emergencyStopDecel"] = Prop("number", "Emergency stop deceleration (default: 10000.0)."),
                                ["homingMode"] = Prop("integer", "CiA402 homing method code (default: 35 = set current position as home)."),
                                ["homeVelocityHigh"] = Prop("number", "Homing search velocity (default: 100.0)."),
                                ["homeVelocityLow"] = Prop("number", "Homing creep velocity (default: 10.0)."),
                                ["enableSoftLimit"] = Prop("boolean", "Enable software travel limits (default: false)."),
                                ["softLimitPositive"] = Prop("number", "Positive soft limit position (default: 1000.0)."),
                                ["softLimitNegative"] = Prop("number", "Negative soft limit position (default: 0.0).")
                            },
                            ["required"] = new JsonArray("name")
                        }
                    },
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "axes"])
            ),
            new(
                "autoshop_upsert_enums",
                "upsert_enums",
                "Create or update custom IEC ENUM data types (.enum, FileType=89) in an H5U / Easy500 / Easy300 / ITU7000 project.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["enums"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "List of ENUM definitions to create or update.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = Prop("string", "Enum type name (e.g. 'E_MachineState')."),
                                ["members"] = new JsonObject
                                {
                                    ["type"] = "array",
                                    ["description"] = "Enum enumerators (each either string name or object { name, value?, comment? }).",
                                    ["items"] = new JsonObject
                                    {
                                        ["type"] = "object",
                                        ["properties"] = new JsonObject
                                        {
                                            ["name"] = Prop("string", "Enumerator identifier (e.g. 'IDLE', 'HOMING', 'AUTO_RUN', 'FAULT')."),
                                            ["value"] = Prop("integer", "Optional explicit integer value (auto-increments if omitted)."),
                                            ["comment"] = Prop("string", "Optional engineering comment.")
                                        },
                                        ["required"] = new JsonArray("name")
                                    }
                                }
                            },
                            ["required"] = new JsonArray("name", "members")
                        }
                    },
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "enums"])
            ),
            new(
                "autoshop_upsert_structs",
                "upsert_structs",
                "Create or update custom IEC STRUCT data types (.stru) in an H5U / Easy500 / Easy300 / ITU7000 project. Supports primitives, nested STRUCTs, ENUMs, and 1D-3D arrays (accepts both 'ARRAY[0..9] OF REAL' and native 'REAL[10]').",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["structs"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "List of STRUCT definitions to create or update.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = Prop("string", "Struct type name (e.g. 'ST_PumpDiag')."),
                                ["members"] = new JsonObject
                                {
                                    ["type"] = "array",
                                    ["items"] = new JsonObject
                                    {
                                        ["type"] = "object",
                                        ["properties"] = new JsonObject
                                        {
                                            ["name"] = Prop("string", "Member field name."),
                                            ["dataType"] = Prop("string", "IEC type (BOOL, INT, DINT, WORD, DWORD, REAL, LREAL, STRING, ENUM, nested STRUCT, or 1D-3D array like 'ARRAY[0..7] OF REAL' / 'REAL[8]')."),
                                            ["initValue"] = Prop("string", "Optional initial value (e.g. '0', '0.0')."),
                                            ["comment"] = Prop("string", "Optional member engineering comment.")
                                        },
                                        ["required"] = new JsonArray("name", "dataType")
                                    }
                                }
                            },
                            ["required"] = new JsonArray("name", "members")
                        }
                    },
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "structs"])
            ),
            new(
                "autoshop_upsert_variables",
                "upsert_variables",
                "Create or update Global Variables & Function Block instances in H5U/Easy .gvt tables (supports multiple named GVT tables via 'tableName', RETAIN, 1D-3D ARRAYs, ENUMs, STRUCTs, FB instances, and soft-element mappings like X0/Y0/M0/D100), OR device symbols & comments in H3U/H2U/H1U VarList.gdt.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["tableName"] = Prop("string", "Optional H530 Global Variable Table name (default: 'MainVar'; e.g. 'HMI_Vars', 'Motion_Vars' creates/updates <tableName>.gvt)."),
                    ["variables"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Variables (H5U/Easy) or device symbols (H3U/H2U/H1U) to upsert.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = Prop("string", "Variable or symbol identifier (e.g. 'g_bSysRun', 'fbAxisX', 'g_arWaypoints')."),
                                ["tableName"] = Prop("string", "Optional per-variable GVT table override on H530."),
                                ["dataType"] = Prop("string", "H5U/Easy IEC data type (BOOL, INT, DINT, WORD, DWORD, REAL, LREAL, STRING, ENUM, STRUCT, FB name, or 1D-3D ARRAY e.g. 'ARRAY[0..9] OF REAL' / 'REAL[10]'). Optional on H3U."),
                                ["softElem"] = Prop("string", "Optional mapped hardware soft-element address (e.g. 'X0', 'Y0', 'M0', 'D100'). Required on H3U/H2U/H1U; optional on H5U/Easy."),
                                ["retain"] = Prop("boolean", "Power-fail retentive variable on H5U/Easy (default: false)."),
                                ["initValue"] = Prop("string", "Optional initial value on H5U/Easy (e.g. '0', '4.5')."),
                                ["comment"] = Prop("string", "Engineering description / rung comment.")
                            },
                            ["required"] = new JsonArray("name")
                        }
                    },
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "variables"])
            ),
            new(
                "autoshop_delete_variables",
                "delete_variables",
                "Delete global variables or FB instances (H5U/Easy .gvt/.fbi) or device symbols (H3U/H2U/H1U VarList.gdt) by name or address.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["tableName"] = Prop("string", "Optional preferred H530 GVT table name (default: 'MainVar'; searches all user tables and FBI table)."),
                    ["names"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Variable names (or H123U soft-element addresses) to delete.",
                        ["items"] = new JsonObject { ["type"] = "string" }
                    },
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "names"])
            ),
            new(
                "autoshop_write_ladder_il",
                "write_ladder_il",
                "Author or update a graphical Ladder Diagram block: MAIN, SBR_* subroutine, INT_* interrupt (with event binding & timerMs), OR H530 Ladder-language Function Block (pouKind='FB') / Function (pouKind='FC') from multi-branch AutoShop IL instructions. Auto-normalizes ANDI/ANI across architectures and verifies round-trip LD->IL decompilation.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["pouName"] = Prop("string", "Target Ladder POU name ('MAIN', 'SBR_*', 'INT_*', 'FB_*', or 'FC_*'). Defaults to 'MAIN'."),
                    ["pouKind"] = Prop("string", "Optional explicit kind: 'MAIN', 'SBR', 'INT' (interrupt POU), 'FB' (H530 LD Function Block), or 'FC' (H530 LD Function). Auto-inferred from name prefix if omitted."),
                    ["interruptEvent"] = Prop("string", "When pouKind='INT': event name (e.g. 'TIMED_1'..'TIMED_4' / 'X0'..'X3' on H530; 'TIMED_0'..'TIMED_2' / 'X0_RISE' / 'HSC_0' on H3U)."),
                    ["eventId"] = Prop("integer", "Optional explicit numeric interrupt event ID (overrides interruptEvent)."),
                    ["timerMs"] = Prop("integer", "Timed interrupt period in milliseconds when bound to a timed interrupt (e.g. 10, 50, 100)."),
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Formal parameters & local vars when pouKind='FB' or 'FC' on H530.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = Prop("string", "Parameter name."),
                                ["direction"] = Prop("string", "'VAR_INPUT', 'VAR_OUTPUT', 'VAR_IN_OUT', or 'VAR'."),
                                ["dataType"] = Prop("string", "IEC data type, array, ENUM, or STRUCT."),
                                ["initValue"] = Prop("string", "Optional initial value."),
                                ["comment"] = Prop("string", "Optional comment.")
                            },
                            ["required"] = new JsonArray("name", "dataType")
                        }
                    },
                    ["networks"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Structured list of Ladder networks (preferred). Alternatively pass raw multi-network 'il' string.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["comment"] = Prop("string", "Graphical network banner comment."),
                                ["il"] = Prop("string", "Multi-line AutoShop IL instructions for this network.")
                            },
                            ["required"] = new JsonArray("il")
                        }
                    },
                    ["il"] = Prop("string", "Alternative raw multi-network IL text (with '// comment' lines separating networks)."),
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath"])
            ),
            new(
                "autoshop_read_pou",
                "read_pou",
                "Read a single POU or data type (.LD Ladder decompiled to IL, .ST subroutine/interrupt, ST or LD .FB Function Block, ST or LD .FC Function, .enum, or .stru) from an .hcp or .hcpp project.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["pouName"] = Prop("string", "POU or type name / file name (e.g. 'MAIN', 'SBR_CALC', 'INT_10MS', 'FB_AxisCtrl', 'FC_ScaleLinear', 'E_Mode').")
                }, ["projectPath", "pouName"])
            ),
            new(
                "autoshop_upsert_st_pou",
                "upsert_st_pou",
                "Create or update a Structured Text Subroutine (.ST, pouKind='SBR'), ST Interrupt POU (.ST, pouKind='INT'), custom Function Block (.FB, pouKind='FB'), or custom Function (.FC, pouKind='FC') with formal parameters on H5U / Easy500 / Easy300 / ITU7000 projects.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["pouName"] = Prop("string", "POU name (e.g. 'SBR_MOTION', 'INT_10MS', 'FB_AxisCtrl', 'FC_ScaleLinear')."),
                    ["pouKind"] = Prop("string", "'SBR' (.ST subroutine), 'INT' (.ST interrupt), 'FB' (.FB function block), or 'FC' (.FC custom function). Auto-inferred from prefix if omitted."),
                    ["code"] = Prop("string", "IEC 61131-3 Structured Text implementation body."),
                    ["interruptEvent"] = Prop("string", "When pouKind='INT': interrupt event name (e.g. 'TIMED_1'..'TIMED_4', 'X0'..'X3')."),
                    ["eventId"] = Prop("integer", "Optional explicit numeric interrupt event ID."),
                    ["timerMs"] = Prop("integer", "Timed interrupt period in milliseconds when pouKind='INT'."),
                    ["parameters"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Formal parameters and local variables when pouKind='FB' or 'FC'.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = Prop("string", "Parameter or local variable name."),
                                ["direction"] = Prop("string", "'VAR_INPUT', 'VAR_OUTPUT', 'VAR_IN_OUT', or 'VAR' (local static/temp)."),
                                ["dataType"] = Prop("string", "IEC data type, array ('ARRAY[0..7] OF REAL' / 'REAL[8]'), ENUM, or STRUCT."),
                                ["initValue"] = Prop("string", "Optional initial value."),
                                ["comment"] = Prop("string", "Optional parameter description.")
                            },
                            ["required"] = new JsonArray("name", "dataType")
                        }
                    },
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "pouName", "code"])
            ),
            new(
                "autoshop_rename_pou",
                "rename_pou",
                "Rename a non-MAIN POU, STRUCT, ENUM, or variable table file and synchronize its .hcp project entry.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["oldName"] = Prop("string", "Existing POU/file caption or filename."),
                    ["newName"] = Prop("string", "New caption/stem name (extension is preserved automatically)."),
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "oldName", "newName"])
            ),
            new(
                "autoshop_delete_pou",
                "delete_pou",
                "Delete a non-MAIN POU (.LD, .ST, .FB, .FC) or type (.stru, .enum) from an Inovance .hcp / .hcpp project.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["pouName"] = Prop("string", "Name of the POU or file to remove (MAIN.LD cannot be deleted)."),
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "pouName"])
            ),
            new(
                "autoshop_import_library",
                "import_library",
                "Import an Inovance AutoShop user library (.flib) into an H5U / Easy500 / Easy300 project, sync it with IH530SysResMgr, and register it in .hcp.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["flibPath"] = Prop("string", "Absolute path to the source .flib library file."),
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking.")
                }, ["projectPath", "flibPath"])
            ),
            new(
                "autoshop_export_hmi_tags",
                "export_hmi_tags",
                "Export all PLC global variables (expanding STRUCT fields) or H3U symbols with automatic Inovance Modbus address mapping into Weintek EasyBuilder Pro CSV ('ebpro_csv'), Inovance InoTouch / AutoShop standard CSV ('autoshop_csv'), or JSON.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["format"] = Prop("string", "'ebpro_csv' (Weintek EasyBuilder Pro, default), 'autoshop_csv' (InoTouch / AutoShop standard CSV), or 'json'."),
                    ["plcDeviceName"] = Prop("string", "PLC device name column for EBPro CSV (default: 'Inovance_PLC')."),
                    ["onlyMappedOrHmi"] = Prop("boolean", "If true, export only soft-element-mapped or HMI/g_-prefixed tags (default: false)."),
                    ["outputPath"] = Prop("string", "Optional file path to save the exported CSV/JSON file (UTF-8 with BOM for Excel/EBPro compatibility).")
                }, ["projectPath"])
            ),
            new(
                "autoshop_compile_project",
                "compile_project",
                "Run AutoShop's 100% native headless compiler pipeline (CSTCompiler + CH530Compiler + LLVM StLang.exe + ld.lld.exe with live Motion Axis callback for H5U/Easy; CH123UCompiler for H3U/H2U/H1U) with zero GUI windows. Returns error/warning diagnostics, exact ST/LD line numbers, step/memory statistics, and generated .prg artifacts.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Absolute path to the .hcpp or .hcp project."),
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp repacking after compile.")
                }, ["projectPath"])
            ),
            new(
                "autoshop_build_project",
                "build_project",
                "High-level declarative one-shot PLC project builder: creates a clean .hcp/.hcpp project for any Inovance model, imports .flib libraries, configures Ethernet/Modbus-TCP/COM-RTU/GL20 modules and Pulse/Virtual/EtherCAT motion axes, authors ENUMs, STRUCTs, ST & LD Functions (.FC) and Function Blocks (.FB), multi-GVT Global Variables (including 1D-3D ARRAYs, FB instances, RETAIN, soft elements), Interrupts (INT_*), Subroutines (SBR_*), and MAIN.LD in strict dependency order, runs native headless compilation, optionally exports HMI tags, and packs the verified .hcpp deliverable.",
                Schema(new JsonObject
                {
                    ["projectPath"] = Prop("string", "Target .hcpp or .hcp output path."),
                    ["model"] = Prop("string", "Target PLC model (e.g. 'H5U', 'Easy521', 'Easy320', 'H3U-3232MT', 'H2U-XP')."),
                    ["description"] = Prop("string", "Optional engineering project description."),
                    ["libraries"] = new JsonObject { ["type"] = "array", ["description"] = "Optional array of .flib file paths to import." },
                    ["hardware"] = new JsonObject { ["type"] = "object", ["description"] = "Optional hardware config object (plcIp, subnetMask, gateway, modbusTcpPort, comPorts, localModules)." },
                    ["motionAxes"] = new JsonObject { ["type"] = "array", ["description"] = "Optional array of Motion Control axes (same schema as autoshop_configure_motion_axes)." },
                    ["etherCatCycleUs"] = Prop("integer", "Optional EtherCAT/motion task cycle in microseconds (default 2000)."),
                    ["enums"] = new JsonObject { ["type"] = "array", ["description"] = "Optional array of ENUM definitions (same schema as autoshop_upsert_enums)." },
                    ["structs"] = new JsonObject { ["type"] = "array", ["description"] = "Optional array of STRUCT definitions (same schema as autoshop_upsert_structs)." },
                    ["variableTables"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Optional array of named H530 GVT tables: [{ tableName: 'HMI_Vars', variables: [...] }]."
                    },
                    ["variables"] = new JsonObject { ["type"] = "array", ["description"] = "Optional array of default MainVar Global Variables / FB Instances / H3U Symbols." },
                    ["pous"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Array of POUs to build (ST/LD FC & FB, ST/LD SBR & INT, and MAIN Ladder). Ordered automatically by dependency.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["name"] = Prop("string", "POU name ('MAIN', 'SBR_*', 'INT_*', 'FB_*', or 'FC_*')."),
                                ["language"] = Prop("string", "'LD' or 'ST'."),
                                ["kind"] = Prop("string", "'MAIN', 'SBR', 'INT', 'FB', or 'FC'."),
                                ["interruptEvent"] = Prop("string", "Interrupt event binding when kind='INT'."),
                                ["eventId"] = Prop("integer", "Optional numeric interrupt event ID."),
                                ["timerMs"] = Prop("integer", "Timed interrupt interval in ms."),
                                ["networks"] = new JsonObject { ["type"] = "array", ["description"] = "Structured Ladder networks when language='LD'." },
                                ["il"] = Prop("string", "Raw Ladder IL text when language='LD'."),
                                ["code"] = Prop("string", "ST source code when language='ST'."),
                                ["parameters"] = new JsonObject { ["type"] = "array", ["description"] = "Formal parameters when kind='FB' or 'FC'." }
                            },
                            ["required"] = new JsonArray("name")
                        }
                    },
                    ["hmiExport"] = new JsonObject { ["type"] = "object", ["description"] = "Optional HMI tag export config ({ format, plcDeviceName, onlyMappedOrHmi, outputPath })." },
                    ["compile"] = Prop("boolean", "Run native headless compilation after building (default: true)."),
                    ["packHcpp"] = Prop("boolean", "Optional override for .hcpp packing.")
                }, ["projectPath", "model", "pous"])
            )
        };
    }

    private static IReadOnlyList<McpResourceDefinition> BuildResources()
    {
        return new List<McpResourceDefinition>
        {
            new(
                "inovance://guide/architecture-and-il",
                "Inovance AutoShop Dual-Architecture Programming Guide (H530 vs H123U)",
                "Authoritative reference covering H530 (H5U/Easy/ITU7000) vs H123U (H3U/H2U/H1U) Ladder IL dialect, timers, arrays, ENUMs, FC/FB, and Interrupts.",
                "text/markdown",
                """
                # Inovance AutoShop Dual-Architecture Guide (H530 vs H123U)

                ## 1. Architecture Comparison
                | Capability | H530 (H5U, H5U-A8/A16, Easy521/522/523, Easy320/321, ITU7000) | H123U (H3U, H2U-XP, H1U-XP) |
                |---|---|---|
                | Languages | Graphical LD + Structured Text (ST) + Mixed LD/ST FB & FC | Graphical LD only |
                | Variables | Multi-table IEC `.gvt`, `ENUM` (`.enum`), `STRUCT` (`.stru`), 1D-3D `ARRAY`, `RETAIN` | Soft-element Symbol Table `VarList.gdt` |
                | NC Contact (Ladder IL) | `ANDI` (MCP auto-normalizes `ANI` -> `ANDI`) | `ANI` (MCP auto-normalizes `ANDI` -> `ANI`) |
                | Timers (Ladder IL) | `TONR <PT_ms> <Reset_or_-> <Q_or_-> <ET_DINT_or_->` (ms) | `OUT T0 K50` (T0..T199 = 100ms base => 5.0s) |
                | Motion Control | Pulse / Virtual / EtherCAT Axes + `MC_*` blocks | High-speed pulse instructions (`DDRVI`/`DDRVA`/`ZRN`) |

                ## 2. Arrays in H530
                - Both IEC syntax (`ARRAY[0..9] OF REAL`, `ARRAY[0..2, 0..3] OF INT`) and native AutoShop syntax (`REAL[10]`, `INT[3,4]`) are accepted; MCP normalizes automatically.
                - In ST code, arrays are 0-based with comma-separated indices for 2D/3D: `g_arPos[0] := 125.5;`, `g_arMatrix[0, 1] := 1;`.
                - In ST code, ENUM members are unscoped global enumerators: `g_eState := STATE_IDLE;` (do **not** prefix with `E_State.`).

                ## 3. Custom Functions (FC) & Function Blocks (FB)
                - `FB` keeps static state (`VAR`) across scans and requires an instance variable (stored in `功能块实例.fbi`). Call in Ladder via `CALL_FB FB_Name instName <in/out args>` or in ST via `instName(In1 := x, Out1 => y);`.
                - `FC` is stateless and invoked directly by name without declaring an instance variable: in ST `FC_Scale(Raw := g_iAdc, Scaled => g_rVal);`.
                - Both `FB` and `FC` support `language: "ST"` and `language: "LD"`.

                ## 4. Interrupt POUs (`INT_*`)
                - H530 Timed Interrupts: `TIMED_1`..`TIMED_4` (`0x0201`..`0x0204`) with `timerMs` (e.g. `10` ms). Input interrupts: `X0`..`X3` (`0x0100`..`0x0103`).
                - H123U Timed Interrupts: `TIMED_0`..`TIMED_2` (`26`..`28`) with `timerMs`. Input interrupts: `X0`..`X7` falling (`0`..`7`) or rising (`10`..`17`).
                """
            ),
            new(
                "inovance://guide/motion-control-mc",
                "Inovance H5U/Easy Motion Control & MC_* Reference",
                "How to configure Pulse, Virtual, and EtherCAT servo axes and call MC_Power, MC_Home, MC_MoveAbsolute, MC_Stop, and MC_Reset cleanly in ST and LD.",
                "text/markdown",
                """
                # Inovance Motion Control (MC_*) Headless Workflow

                1. Always configure axes BEFORE authoring POUs (or put `motionAxes` in `autoshop_build_project`):
                   ```json
                   "motionAxes": [
                     { "axisId": 0, "name": "Axis_X", "axisType": "Pulse", "pulseChannel": 0, "pulsesPerRev": 10000, "unitsPerRev": 10.0, "maxVelocity": 500.0 },
                     { "axisId": 1, "name": "Axis_Z", "axisType": "EtherCAT", "slaveStationId": 1, "slaveModelName": "SV660N", "pulsesPerRev": 131072, "unitsPerRev": 5.0, "maxVelocity": 300.0 }
                   ]
                   ```
                2. Query exact CPU pin signatures anytime via `autoshop_search_instructions(model="H5U", query="MC_", category="motion")`.
                3. Standard ST calling pattern inside `SBR_*.ST` or `FB_*.FB` (use configured axis name directly for `Axis :=`):
                   ```iecst
                   MC_Power(
                       Enable := g_bServoEnable,
                       Axis := Axis_X,
                       Status => g_bAxisXReady,
                       Busy => g_bAxisXPwrBusy,
                       Error => g_bAxisXErr,
                       ErrorID => g_iAxisXErrId
                   );

                   MC_Home(
                       Execute := g_bHomeReq,
                       Axis := Axis_X,
                       Position := 0.0,
                       Done => g_bAxisXHomed,
                       Busy => g_bAxisXHomeBusy,
                       CommandAborted => g_bAxisXHomeAbort,
                       Error => g_bAxisXHomeErr,
                       ErrorID => g_iAxisXHomeErrId
                   );

                   MC_MoveAbsolute(
                       Execute := g_bMoveReq,
                       Axis := Axis_X,
                       Position := g_rTargetX,
                       Velocity := 150.0,
                       Acceleration := 1500.0,
                       Deceleration := 1500.0,
                       CurveType := 0,
                       Direction := 0,
                       Done => g_bAxisXInPos,
                       Busy => g_bAxisXMoveBusy,
                       CommandAborted => g_bAxisXMoveAbort,
                       Error => g_bAxisXMoveErr,
                       ErrorID => g_iAxisXMoveErrId
                   );
                   ```
                """
            ),
            new(
                "inovance://guide/declarative-build-schema",
                "Declarative One-Shot autoshop_build_project Template",
                "Ready-to-use JSON blueprint for building a full-featured H5U/Easy project in a single autoshop_build_project call.",
                "application/json",
                """
                {
                  "projectPath": "./output/MyStation.hcpp",
                  "model": "H5U",
                  "description": "Industrial Motion & Control Station",
                  "hardware": {
                    "plcIp": "192.168.1.88",
                    "subnetMask": "255.255.255.0",
                    "gateway": "192.168.1.1",
                    "modbusTcpPort": 502,
                    "comPorts": [{ "port": 0, "stationId": 1, "baudRate": 115200, "timeoutMs": 500 }],
                    "localModules": [{ "model": "GL20-0808ETN" }]
                  },
                  "motionAxes": [
                    { "axisId": 0, "name": "Axis_X", "axisType": "Pulse", "pulseChannel": 0, "pulsesPerRev": 10000, "unitsPerRev": 10.0 }
                  ],
                  "enums": [
                    { "name": "E_Step", "members": [{ "name": "IDLE", "value": 0 }, { "name": "RUN", "value": 10 }] }
                  ],
                  "structs": [
                    { "name": "ST_Recipe", "members": [{ "name": "TargetPos", "dataType": "ARRAY[0..3] OF REAL" }] }
                  ],
                  "variableTables": [
                    { "tableName": "HMI_Vars", "variables": [{ "name": "hmi_Start", "dataType": "BOOL", "softElem": "M100", "comment": "HMI启动" }] }
                  ],
                  "variables": [
                    { "name": "g_eStep", "dataType": "E_Step", "initValue": "0" },
                    { "name": "g_stRecipe", "dataType": "ST_Recipe", "retain": true }
                  ],
                  "pous": [
                    { "name": "MAIN", "language": "LD", "kind": "MAIN", "networks": [{ "comment": "主网络", "il": "LD M8000\nOUT M0" }] }
                  ],
                  "hmiExport": { "format": "ebpro_csv", "plcDeviceName": "H5U_PLC", "outputPath": "./output/MyStation_HMI_EBPro.csv" },
                  "compile": true,
                  "packHcpp": true
                }
                """
            )
        };
    }

    private static IReadOnlyList<McpPromptDefinition> BuildPrompts()
    {
        return new List<McpPromptDefinition>
        {
            new(
                "design_h5u_motion_project",
                "Step-by-step engineering workflow to design, build, compile, and export HMI tags for a full H5U/Easy motion & logic project.",
                [
                    new("model", "Target H530 PLC model (e.g. 'H5U', 'Easy521', 'Easy320').", false),
                    new("projectPath", "Output .hcpp or .hcp path.", false),
                    new("requirements", "Control, motion, I/O, and communication requirements.", true)
                ]
            ),
            new(
                "design_h3u_ladder_project",
                "Step-by-step engineering workflow to design, build, and compile an H3U/H2U/H1U classic Ladder project with symbols and interrupts.",
                [
                    new("model", "Target H123U PLC model (e.g. 'H3U-3232MT', 'H2U-XP').", false),
                    new("projectPath", "Output .hcpp or .hcp path.", false),
                    new("requirements", "Sequential control and I/O requirements.", true)
                ]
            ),
            new(
                "diagnose_and_fix_compile_errors",
                "Iterative workflow to inspect an AutoShop project, diagnose compiler errors, query CPU instruction signatures, and repair until 0 errors.",
                [
                    new("projectPath", "Path to the .hcpp or .hcp project to repair.", true)
                ]
            )
        };
    }

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description
    };

    private static JsonObject Schema(JsonObject properties, IEnumerable<string> required)
    {
        var reqArr = new JsonArray();
        foreach (string r in required)
            reqArr.Add(r);

        var obj = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties
        };
        if (reqArr.Count > 0)
            obj["required"] = reqArr;
        return obj;
    }
}
