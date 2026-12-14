using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using InovanceAutoshop.Worker;
using Xunit;

namespace InovanceAutoshop.Tests;

public class CodecAndConfigUnitTests
{
    [Fact]
    public void HcpCipher_RoundTrip_PreservesUtf16XmlAndCounters()
    {
        var model = new PlcModelDescriptor("H5U", "H5U", "H5U", "H5U.dll", true, 200000, "H5U Series");
        XDocument doc = HcpProjectXml.CreateCleanProjectDocument(model, "Unit Test Station", "4.12.0.3", projectName: "TestProj");
        HcpProjectXml.UpsertFileNode(doc, fileType: 89, progType: 3, caption: "E_Mode", fileName: "E_Mode.enum", explicitPouId: -1);
        HcpProjectXml.UpsertFileNode(doc, fileType: 82, progType: 8, caption: "FC_Calc", fileName: "FC_Calc.FC", explicitPouId: -1);
        HcpProjectXml.UpsertFileNode(doc, fileType: 1, progType: 2, caption: "INT_10MS", fileName: "INT_10MS.LD", explicitPouId: 0x0201, timerMs: 10);
        HcpProjectXml.SetRootCounter(doc, "MaxMCID", 3);

        string xml = HcpProjectXml.SerializeHcpDocument(doc);
        byte[] encrypted = HcpProjectXml.EncryptHcpXml(xml);
        string decrypted = HcpProjectXml.DecryptHcpBytes(encrypted);

        XDocument parsed = XDocument.Parse(decrypted);
        Assert.Equal("H5U", parsed.Root?.Element("GCMModal")?.Value);
        Assert.Equal("AutoShop V4.12.0.3", parsed.Root?.Element("ProjVersion")?.Value);
        Assert.Equal("1", parsed.Root?.Element("MaxIntID")?.Value);
        Assert.Equal("3", parsed.Root?.Element("MaxMCID")?.Value);

        var files = HcpProjectXml.GetFileRecords(parsed);
        Assert.Contains(files, f => f.FileName == "E_Mode.enum" && f.FileType == 89);
        Assert.Contains(files, f => f.FileName == "FC_Calc.FC" && f.FileType == 82 && f.ProgType == 8);
        Assert.Contains(files, f => f.FileName == "INT_10MS.LD" && f.ProgType == 2 && f.PouId == 0x0201 && f.TimerMs == 10);
    }

    [Theory]
    [InlineData((ushort)0x0300)]
    [InlineData((ushort)0x0200)]
    public void HcppContainer_PackAndUnpack_RoundTrip_WithChineseFileNames(ushort containerVer)
    {
        string tmpRoot = Path.Combine(Path.GetTempPath(), "inovance_test_hcpp_" + Guid.NewGuid().ToString("N"));
        string srcDir = Path.Combine(tmpRoot, "src");
        string dstDir = Path.Combine(tmpRoot, "dst");
        string hcppPath = Path.Combine(tmpRoot, "sample.hcpp");
        try
        {
            Directory.CreateDirectory(srcDir);
            File.WriteAllText(Path.Combine(srcDir, "Demo.hcp"), "dummy-hcp", Encoding.UTF8);
            File.WriteAllBytes(Path.Combine(srcDir, "功能块实例.fbi"), [1, 2, 3, 4, 5, 6]);
            File.WriteAllBytes(Path.Combine(srcDir, "MAIN.LD"), [0x41, 0x75, 0x74, 0x6F]);

            HcppPackSummary summary = HcppContainer.Pack(srcDir, hcppPath, containerVer);
            Assert.Equal(containerVer, summary.Version);
            Assert.Equal(3, summary.EntryCount);
            Assert.True(File.Exists(hcppPath));

            var entries = HcppContainer.Unpack(hcppPath, dstDir, out string? mainHcp, out ushort readVer, out uint readCrc);
            Assert.Equal(containerVer, readVer);
            Assert.Equal(summary.Crc32, readCrc);
            Assert.Equal(3, entries.Count);
            Assert.NotNull(mainHcp);
            Assert.True(File.Exists(Path.Combine(dstDir, "功能块实例.fbi")));
            Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 6 }, File.ReadAllBytes(Path.Combine(dstDir, "功能块实例.fbi")));
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
                Directory.Delete(tmpRoot, recursive: true);
        }
    }

    [Fact]
    public void HardwareAndMotionConfig_WriteAndReadAxes_RoundTrip()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "inovance_test_axes_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tmpDir);
            var model = new PlcModelDescriptor("H5U", "H5U", "H5U", "H5U.dll", true, 200000, "");
            XDocument doc = HcpProjectXml.CreateCleanProjectDocument(model, "Axis Test", "4.12.0.3");

            var inputAxes = new List<MotionAxisSpec>
            {
                new() { AxisId = 0, Name = "Axis_X", AxisType = "Pulse", PulseChannel = 0, PulsesPerRev = 10000, UnitsPerRev = 10.0, MaxVelocity = 500f, EnableSoftLimit = true, SoftLimitPositive = 800.0, SoftLimitNegative = -5.0 },
                new() { AxisId = 1, Name = "Axis_Z", AxisType = "EtherCAT", SlaveStationId = 1, SlaveModelName = "SV660N", PulsesPerRev = 131072, UnitsPerRev = 5.0, MaxVelocity = 300f },
                new() { AxisId = 2, Name = "Axis_Virt", AxisType = "Virtual", IsLinear = false, ModuloPeriod = 360.0 }
            };

            HardwareAndMotionConfig.WriteAxesToProject(tmpDir, doc, inputAxes, etherCatCycleUs: 2000);
            Assert.True(File.Exists(Path.Combine(tmpDir, "EtherCat.dat")));
            Assert.Equal("3", doc.Root?.Element("MaxMCID")?.Value);

            var readBack = HardwareAndMotionConfig.ReadAxesFromProject(tmpDir);
            Assert.Equal(3, readBack.Count);
            Assert.Equal("Axis_X", readBack[0].Name);
            Assert.Equal("Pulse", readBack[0].AxisType);
            Assert.True(readBack[0].EnableSoftLimit);
            Assert.Equal(800.0, readBack[0].SoftLimitPositive, 3);

            Assert.Equal("Axis_Z", readBack[1].Name);
            Assert.Equal("EtherCAT", readBack[1].AxisType);
            Assert.Equal(-1, readBack[1].SlaveStationId); // Unbound until physical ESI slaves are present in 0x20000000
            Assert.Equal(131072, readBack[1].PulsesPerRev);

            Assert.Equal("Axis_Virt", readBack[2].Name);
            Assert.Equal("Virtual", readBack[2].AxisType);
            Assert.False(readBack[2].IsLinear);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void InstructionAndHmiCatalog_ModbusAndEbProExport_WorksCorrectly()
    {
        var (xType, xAddr) = InstructionAndHmiCatalog.ComputeInovanceModbusMapping("X10", isH530: true);
        Assert.Equal("1x", xType);
        Assert.Equal("9", xAddr); // Octal 10 == decimal 8, 1-based => 9

        var (mType, mAddr) = InstructionAndHmiCatalog.ComputeInovanceModbusMapping("M100", isH530: true);
        Assert.Equal("0x", mType);
        Assert.Equal("101", mAddr);

        var (dType, dAddr) = InstructionAndHmiCatalog.ComputeInovanceModbusMapping("D200", isH530: true);
        Assert.Equal("4x", dType);
        Assert.Equal("201", dAddr);

        var tags = new List<ExportedHmiTag>
        {
            new("HMI_Vars", "hmi_Start", "BOOL", "M100", "0x", "101", false, "0", "启动"),
            new("HMI_Vars", "hmi_Speed", "REAL", "D200", "4x", "201", true, "15.5", "速度")
        };

        var (ebCsv, ebTags) = InstructionAndHmiCatalog.FormatHmiExport(tags, "ebpro_csv", "H5U_PLC", onlyMappedOrHmi: true);
        Assert.Equal(2, ebTags.Count);
        Assert.Contains("hmi_Start,H5U_PLC,M,100,启动,Bit", ebCsv);
        Assert.Contains("hmi_Speed,H5U_PLC,D,200,速度,32-bit Float", ebCsv);

        var (asCsv, _) = InstructionAndHmiCatalog.FormatHmiExport(tags, "autoshop_csv", "H5U_PLC", onlyMappedOrHmi: false);
        Assert.Contains("TableName,TagName,DataType,SoftElem,ModbusType,ModbusAddress,Retain,InitValue,Comment", asCsv);
        Assert.Contains("HMI_Vars,hmi_Speed,REAL,D200,4x,201,TRUE,15.5,速度", asCsv);
    }

    [Theory]
    [InlineData("ARRAY[0..3] OF REAL", "REAL[4]")]
    [InlineData("ARRAY[0..1, 0..2] OF INT", "INT[2,3]")]
    [InlineData("ARRAY[1..4, 0..1, 0..2] OF DINT", "DINT[4,2,3]")]
    [InlineData("INT[2][3]", "INT[2,3]")]
    [InlineData("REAL[4, 5]", "REAL[4,5]")]
    [InlineData("BOOL", "BOOL")]
    public void NormalizeInovanceDataType_ConvertsIecAndNativeArrays(string input, string expected)
    {
        Assert.Equal(expected, InstructionAndHmiCatalog.NormalizeInovanceDataType(input));
    }
}

public class EndToEndMcpAndCompilerTests
{
    private static string RepoRoot
    {
        get
        {
            string dir = AppContext.BaseDirectory;
            while (!string.IsNullOrEmpty(dir))
            {
                if (File.Exists(Path.Combine(dir, "InovanceAutoshopMcp.sln")))
                    return dir;
                dir = Path.GetDirectoryName(dir) ?? "";
            }
            throw new DirectoryNotFoundException("Could not locate InovanceAutoshopMcp.sln ancestor.");
        }
    }

    private static string McpExePath
    {
        get
        {
            string rel = Path.Combine(RepoRoot, "src", "InovanceAutoshop.McpServer", "bin", "Release", "net8.0", "inovance-autoshop-mcp.exe");
            if (File.Exists(rel)) return rel;
            string dbg = Path.Combine(RepoRoot, "src", "InovanceAutoshop.McpServer", "bin", "Debug", "net8.0", "inovance-autoshop-mcp.exe");
            return File.Exists(dbg) ? dbg : rel;
        }
    }

    private static (int ExitCode, string Stdout, string Stderr) RunCli(string toolName, object? argsObj = null, string? workingDir = null)
    {
        string? tmpArgFile = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = McpExePath,
                WorkingDirectory = workingDir ?? RepoRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("cli");
            psi.ArgumentList.Add(toolName);
            if (argsObj != null)
            {
                tmpArgFile = Path.Combine(Path.GetTempPath(), "mcp_cli_arg_" + Guid.NewGuid().ToString("N") + ".json");
                File.WriteAllText(tmpArgFile, JsonSerializer.Serialize(argsObj), new UTF8Encoding(false));
                psi.ArgumentList.Add("@" + tmpArgFile);
            }

            using Process p = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start inovance-autoshop-mcp.exe");
            string stdout = p.StandardOutput.ReadToEnd();
            string stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(120_000);
            return (p.ExitCode, stdout, stderr);
        }
        finally
        {
            if (!string.IsNullOrEmpty(tmpArgFile) && File.Exists(tmpArgFile))
                File.Delete(tmpArgFile);
        }
    }

    [Fact]
    public void McpStdioProtocol_ListsToolsResourcesAndPrompts()
    {
        Assert.True(File.Exists(McpExePath), $"Build solution first so '{McpExePath}' exists.");

        var psi = new ProcessStartInfo
        {
            FileName = McpExePath,
            WorkingDirectory = RepoRoot,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8
        };
        psi.ArgumentList.Add("serve");

        using Process p = Process.Start(psi)!;
        string[] requests =
        [
            """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"xunit","version":"1.0"}}}""",
            """{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""",
            """{"jsonrpc":"2.0","id":3,"method":"resources/list","params":{}}""",
            """{"jsonrpc":"2.0","id":4,"method":"resources/read","params":{"uri":"inovance://guide/motion-control-mc"}}""",
            """{"jsonrpc":"2.0","id":5,"method":"prompts/list","params":{}}""",
            """{"jsonrpc":"2.0","id":6,"method":"prompts/get","params":{"name":"design_h5u_motion_project","arguments":{"model":"H5U","requirements":"2-axis pick and place"}}}"""
        ];

        var responses = new List<JsonDocument>();
        foreach (string req in requests)
        {
            p.StandardInput.WriteLine(req);
            p.StandardInput.Flush();
            string? line = p.StandardOutput.ReadLine();
            Assert.False(string.IsNullOrWhiteSpace(line));
            responses.Add(JsonDocument.Parse(line!));
        }

        p.StandardInput.Close();
        p.WaitForExit(10_000);

        Assert.Equal("1.0.0", responses[0].RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("version").GetString());
        Assert.True(responses[1].RootElement.GetProperty("result").GetProperty("tools").GetArrayLength() >= 22);
        Assert.True(responses[2].RootElement.GetProperty("result").GetProperty("resources").GetArrayLength() >= 3);
        Assert.Contains("MC_MoveAbsolute", responses[3].RootElement.GetProperty("result").GetProperty("contents")[0].GetProperty("text").GetString());
        Assert.True(responses[4].RootElement.GetProperty("result").GetProperty("prompts").GetArrayLength() >= 3);
        Assert.Contains("2-axis pick and place", responses[5].RootElement.GetProperty("result").GetProperty("messages")[0].GetProperty("content").GetProperty("text").GetString());
    }

    [Fact]
    public void LiveAutoShop_DoctorAndInstructionSearch_ReturnsMcSignatures()
    {
        var (codeDoc, outDoc, _) = RunCli("autoshop_doctor");
        if (codeDoc != 0)
            return; // Skip live compiler assertions if AutoShop is not installed on CI host

        using var docJson = JsonDocument.Parse(outDoc);
        Assert.True(docJson.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(docJson.RootElement.GetProperty("zeroGuiHeadlessReady").GetBoolean());

        var (codeIns, outIns, _) = RunCli("autoshop_search_instructions", new { model = "H5U", query = "MC_MoveAbsolute", category = "all", limit = 5 });
        Assert.Equal(0, codeIns);
        using var insJson = JsonDocument.Parse(outIns);
        Assert.True(insJson.RootElement.GetProperty("ok").GetBoolean());
        Assert.True(insJson.RootElement.GetProperty("totalInstructionsInCpu").GetInt32() > 100);
        Assert.Contains("MC_MoveAbsolute", outIns);
        Assert.Contains("CurveType", outIns);
    }

    [Fact]
    public void LiveAutoShop_H3U_EndToEnd_BuildCompileInspectAndCrud()
    {
        var (codeDoc, _, _) = RunCli("autoshop_doctor");
        if (codeDoc != 0) return;

        string tmpRoot = Path.Combine(Path.GetTempPath(), "inovance_e2e_h3u_" + Guid.NewGuid().ToString("N"));
        string hcppPath = Path.Combine(tmpRoot, "H3U_TestUnit.hcpp");
        try
        {
            Directory.CreateDirectory(tmpRoot);
            var spec = new
            {
                projectPath = hcppPath,
                model = "H3U-3232MT",
                description = "xUnit H3U E2E",
                variables = new object[]
                {
                    new { name = "StartBtn", softElem = "X0", comment = "启动" },
                    new { name = "StopBtn", softElem = "X1", comment = "停止" },
                    new { name = "TempSym", softElem = "M99", comment = "待删除测试符号" },
                    new { name = "MotorOut", softElem = "Y0", comment = "主电机" }
                },
                pous = new object[]
                {
                    new
                    {
                        name = "SBR_000",
                        language = "LD",
                        kind = "SBR",
                        networks = new object[] { new { comment = "子程序测试", il = "LD M8000\nMOV K10 D0" } }
                    },
                    new
                    {
                        name = "INT_0",
                        language = "LD",
                        kind = "INT",
                        interruptEvent = "TIMED_0",
                        timerMs = 20,
                        networks = new object[] { new { comment = "20ms定时中断", il = "LD M8000\nINC D10" } }
                    },
                    new
                    {
                        name = "MAIN",
                        language = "LD",
                        kind = "MAIN",
                        networks = new object[]
                        {
                            new { comment = "启保停", il = "LD X0\nOR Y0\nANDI X1\nOUT Y0" },
                            new { comment = "调用子程序", il = "LD M8000\nCALL SBR_000" }
                        }
                    }
                },
                compile = true,
                packHcpp = true
            };

            var (cBuild, outBuild, errBuild) = RunCli("autoshop_build_project", spec);
            Assert.True(cBuild == 0, $"H3U build failed: {outBuild}\n{errBuild}");
            using var buildJson = JsonDocument.Parse(outBuild);
            Assert.True(buildJson.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(0, buildJson.RootElement.GetProperty("errorCount").GetInt32());
            Assert.True(File.Exists(hcppPath));

            // Test variable deletion + HMI export + inspect
            var (cDel, outDel, _) = RunCli("autoshop_delete_variables", new { projectPath = hcppPath, names = new[] { "TempSym" } });
            Assert.Equal(0, cDel);
            Assert.Contains("TempSym", outDel);

            var (cHmi, outHmi, _) = RunCli("autoshop_export_hmi_tags", new { projectPath = hcppPath, format = "ebpro_csv", plcDeviceName = "H3U_PLC" });
            Assert.Equal(0, cHmi);
            Assert.Contains("StartBtn,H3U_PLC,X,0", outHmi);
            Assert.DoesNotContain("TempSym", outHmi);

            // Recompile after mutation
            var (cComp, outComp, _) = RunCli("autoshop_compile_project", new { projectPath = hcppPath });
            Assert.Equal(0, cComp);
            using var compJson = JsonDocument.Parse(outComp);
            Assert.True(compJson.RootElement.GetProperty("ok").GetBoolean());
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
                Directory.Delete(tmpRoot, recursive: true);
        }
    }

    [Fact]
    public void LiveAutoShop_H5U_MultiAxisFlagship_CompilesWithZeroErrors()
    {
        var (codeDoc, _, _) = RunCli("autoshop_doctor");
        if (codeDoc != 0) return;

        string specPath = Path.Combine(RepoRoot, "examples", "specs", "h5u_multiaxis_pick_place.json");
        Assert.True(File.Exists(specPath));

        string tmpRoot = Path.Combine(Path.GetTempPath(), "inovance_e2e_h5u_" + Guid.NewGuid().ToString("N"));
        string outHcpp = Path.Combine(tmpRoot, "Flagship4_Test.hcpp");
        string outCsv = Path.Combine(tmpRoot, "Flagship4_HMI.csv");
        try
        {
            Directory.CreateDirectory(tmpRoot);
            var specNode = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(specPath, Encoding.UTF8))!.AsObject();
            specNode["projectPath"] = outHcpp;
            specNode["hmiExport"]!.AsObject()["outputPath"] = outCsv;

            using var specDoc = JsonDocument.Parse(specNode.ToJsonString());
            var (code, stdout, stderr) = RunCli("autoshop_build_project", specDoc.RootElement);
            Assert.True(code == 0, $"H5U Flagship #4 build failed:\n{stdout}\n{stderr}");
            Assert.True(File.Exists(outHcpp));
            Assert.True(File.Exists(outCsv));

            using var res = JsonDocument.Parse(stdout);
            Assert.True(res.RootElement.GetProperty("ok").GetBoolean());
            JsonElement comp = res.RootElement.TryGetProperty("compile", out var c) ? c : res.RootElement;
            Assert.True(comp.GetProperty("ok").GetBoolean(), stdout);
            Assert.Equal(0, comp.GetProperty("errorCount").GetInt32());

            // Verify inspect_project reads back ENUM, FC, LD FB, Multi-GVT, Axes, and GL20 modules
            var (cInsp, outInsp, _) = RunCli("autoshop_inspect_project", new { projectPath = outHcpp, includePouSource = true });
            Assert.Equal(0, cInsp);
            Assert.Contains("E_PickPlaceState", outInsp);
            Assert.Contains("FC_ScaleLinear", outInsp);
            Assert.Contains("FB_SafetyInterlockLD", outInsp);
            Assert.Contains("INT_10MS", outInsp);
            Assert.Contains("HMI_Vars", outInsp);
            Assert.Contains("Axis_X", outInsp);
            Assert.Contains("Axis_Z", outInsp);
            Assert.Contains("192.168.1.88", outInsp);

            string csvText = File.ReadAllText(outCsv, Encoding.UTF8);
            Assert.Contains("hmi_bAutoStart", csvText);
            Assert.Contains("hmi_rScaledLoad", csvText);
        }
        finally
        {
            if (Directory.Exists(tmpRoot))
                Directory.Delete(tmpRoot, recursive: true);
        }
    }
}
