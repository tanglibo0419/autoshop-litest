using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace InovanceAutoshop.McpServer;

public static class Program
{
    private static readonly JsonSerializerOptions WireJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    public static async Task<int> Main(string[] args)
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);

        string? explicitAutoShopDir = null;
        string? explicitWorker = null;
        var positional = new List<string>();

        for (int i = 0; i < args.Length; i++)
        {
            if ((args[i] == "--autoshop-dir" || args[i] == "-d") && i + 1 < args.Length)
                explicitAutoShopDir = args[++i];
            else if (args[i] == "--worker" && i + 1 < args.Length)
                explicitWorker = args[++i];
            else
                positional.Add(args[i]);
        }

        if (positional.Count > 0 && string.Equals(positional[0], "cli", StringComparison.OrdinalIgnoreCase))
        {
            return await RunCliAsync(positional.Skip(1).ToArray(), explicitAutoShopDir, explicitWorker);
        }

        if (positional.Count > 0 && (positional[0] == "--help" || positional[0] == "-h"))
        {
            PrintHelp();
            return 0;
        }

        using var worker = new WorkerClient(explicitAutoShopDir, explicitWorker);
        await RunMcpStdioLoopAsync(worker);
        return 0;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("inovance-autoshop-mcp - Zero-GUI Headless MCP Server for Inovance AutoShop PLCs");
        Console.WriteLine("Usage:");
        Console.WriteLine("  inovance-autoshop-mcp [serve] [--autoshop-dir <AutoShopFolder>]");
        Console.WriteLine("  inovance-autoshop-mcp cli <tool_name> [json_args | @args_file.json] [--autoshop-dir <AutoShopFolder>]");
        Console.WriteLine("  inovance-autoshop-mcp cli list-tools");
    }

    private static async Task<int> RunCliAsync(string[] cliArgs, string? explicitAutoShopDir, string? explicitWorker)
    {
        if (cliArgs.Length == 0 || string.Equals(cliArgs[0], "list-tools", StringComparison.OrdinalIgnoreCase))
        {
            var list = McpToolCatalog.Tools.Select(t => new { t.Name, t.Description });
            Console.WriteLine(JsonSerializer.Serialize(list, PrettyJsonOptions));
            return 0;
        }

        string toolName = cliArgs[0];
        var tool = McpToolCatalog.FindTool(toolName);
        if (tool == null)
        {
            Console.Error.WriteLine($"Unknown tool '{toolName}'. Run `inovance-autoshop-mcp cli list-tools` to see available tools.");
            return 2;
        }

        string rawJson = "{}";
        if (cliArgs.Length >= 2)
        {
            string arg = cliArgs[1];
            if (arg.StartsWith('@'))
            {
                string filePath = arg[1..];
                rawJson = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
            }
            else
            {
                rawJson = arg;
            }
        }

        using var argDoc = JsonDocument.Parse(rawJson);
        JsonElement resolvedArgs = ResolveRelativePathsInArgs(argDoc.RootElement);
        using var worker = new WorkerClient(explicitAutoShopDir, explicitWorker);
        JsonElement result = await worker.CallAsync(tool.Action, resolvedArgs);
        Console.WriteLine(JsonSerializer.Serialize(result, PrettyJsonOptions));

        bool ok = !result.TryGetProperty("ok", out var okProp) || okProp.ValueKind != JsonValueKind.False;
        return ok ? 0 : 1;
    }

    private enum FramingMode
    {
        NewlineJson,
        ContentLength
    }

    private static async Task RunMcpStdioLoopAsync(WorkerClient worker)
    {
        Stream inStream = Console.OpenStandardInput();
        Stream outStream = Console.OpenStandardOutput();
        var writeLock = new SemaphoreSlim(1, 1);

        while (true)
        {
            var (json, mode) = await ReadNextRpcMessageAsync(inStream);
            if (json == null)
                break;

            if (string.IsNullOrWhiteSpace(json))
                continue;

            JsonObject? response = await HandleJsonRpcAsync(json, worker);
            if (response != null)
            {
                await writeLock.WaitAsync();
                try
                {
                    await WriteRpcMessageAsync(outStream, response, mode);
                }
                finally
                {
                    writeLock.Release();
                }
            }
        }
    }

    private static async Task<(string? Json, FramingMode Mode)> ReadNextRpcMessageAsync(Stream stream)
    {
        var lineBytes = new List<byte>(256);
        var oneByte = new byte[1];

        while (true)
        {
            lineBytes.Clear();
            while (true)
            {
                int n = await stream.ReadAsync(oneByte.AsMemory(0, 1));
                if (n == 0)
                {
                    if (lineBytes.Count == 0)
                        return (null, FramingMode.NewlineJson);
                    break;
                }
                if (oneByte[0] == (byte)'\n')
                    break;
                lineBytes.Add(oneByte[0]);
            }

            string line = Encoding.UTF8.GetString(lineBytes.ToArray()).Trim('\r', ' ', '\t', '\uFEFF');
            if (line.Length == 0)
                continue;

            if (line.StartsWith('{'))
                return (line, FramingMode.NewlineJson);

            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                string lenPart = line["Content-Length:".Length..].Trim();
                if (!int.TryParse(lenPart, out int contentLength) || contentLength < 0)
                    continue;

                while (true)
                {
                    lineBytes.Clear();
                    while (true)
                    {
                        int n = await stream.ReadAsync(oneByte.AsMemory(0, 1));
                        if (n == 0 || oneByte[0] == (byte)'\n')
                            break;
                        lineBytes.Add(oneByte[0]);
                    }
                    string hdr = Encoding.UTF8.GetString(lineBytes.ToArray()).Trim('\r');
                    if (hdr.Length == 0)
                        break;
                }

                byte[] body = new byte[contentLength];
                int offset = 0;
                while (offset < contentLength)
                {
                    int read = await stream.ReadAsync(body.AsMemory(offset, contentLength - offset));
                    if (read == 0) break;
                    offset += read;
                }
                return (Encoding.UTF8.GetString(body, 0, offset), FramingMode.ContentLength);
            }
        }
    }

    private static async Task WriteRpcMessageAsync(Stream outStream, JsonObject payload, FramingMode mode)
    {
        string json = payload.ToJsonString(WireJsonOptions);
        byte[] bodyBytes = Encoding.UTF8.GetBytes(json);

        if (mode == FramingMode.ContentLength)
        {
            byte[] headerBytes = Encoding.ASCII.GetBytes($"Content-Length: {bodyBytes.Length}\r\n\r\n");
            await outStream.WriteAsync(headerBytes);
            await outStream.WriteAsync(bodyBytes);
        }
        else
        {
            await outStream.WriteAsync(bodyBytes);
            await outStream.WriteAsync(new byte[] { (byte)'\n' });
        }
        await outStream.FlushAsync();
    }

    private static async Task<JsonObject?> HandleJsonRpcAsync(string rawJson, WorkerClient worker)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(rawJson);
        }
        catch (Exception ex)
        {
            return BuildError(null, -32700, "Parse error: " + ex.Message);
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            bool hasId = root.TryGetProperty("id", out JsonElement idElem);
            JsonNode? idNode = hasId ? JsonNode.Parse(idElem.GetRawText()) : null;
            string method = root.TryGetProperty("method", out var mProp) ? mProp.GetString() ?? "" : "";

            if (!hasId)
                return null;

            try
            {
                switch (method)
                {
                    case "initialize":
                    {
                        string clientProto = "2024-11-05";
                        if (root.TryGetProperty("params", out var initParams) &&
                            initParams.ValueKind == JsonValueKind.Object &&
                            initParams.TryGetProperty("protocolVersion", out var pv) &&
                            pv.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(pv.GetString()))
                        {
                            clientProto = pv.GetString()!;
                        }

                        var res = new JsonObject
                        {
                            ["protocolVersion"] = clientProto,
                            ["capabilities"] = new JsonObject
                            {
                                ["tools"] = new JsonObject { ["listChanged"] = false },
                                ["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false },
                                ["prompts"] = new JsonObject { ["listChanged"] = false }
                            },
                            ["serverInfo"] = new JsonObject
                            {
                                ["name"] = "inovance-autoshop-mcp",
                                ["version"] = "1.0.0"
                            },
                            ["instructions"] = "Zero-GUI headless MCP server for Inovance AutoShop PLCs (H5U, H5U-A8/A16, Easy500, Easy300, H3U, H2U, H1U, ITU7000). Supports full project lifecycle: hardware & Ethernet/Modbus-TCP/COM-RTU/GL20 module config, Pulse/Virtual/EtherCAT Motion Control axes & MC_* compilation, ENUMs, STRUCTs, 1D-3D ARRAYs, multi-GVT RETAIN variables, ST & LD Functions (.FC) and Function Blocks (.FB), Interrupt POUs (INT_*), multi-branch Ladder (.LD), .flib library import, live CPU instruction catalog search, HMI tag CSV export (Weintek EBPro / InoTouch / AutoShop), native headless compilation, and PPCH v0x0200/v0x0300 .hcpp packaging."
                        };
                        return BuildResult(idNode, res);
                    }

                    case "ping":
                        return BuildResult(idNode, new JsonObject());

                    case "resources/list":
                    {
                        var resArr = new JsonArray();
                        foreach (var r in McpToolCatalog.Resources)
                        {
                            resArr.Add(new JsonObject
                            {
                                ["uri"] = r.Uri,
                                ["name"] = r.Name,
                                ["description"] = r.Description,
                                ["mimeType"] = r.MimeType
                            });
                        }
                        return BuildResult(idNode, new JsonObject { ["resources"] = resArr });
                    }

                    case "resources/read":
                    {
                        if (!root.TryGetProperty("params", out var rParams) || rParams.ValueKind != JsonValueKind.Object)
                            return BuildError(idNode, -32602, "Missing params object for resources/read.");
                        string uri = rParams.TryGetProperty("uri", out var up) ? up.GetString() ?? "" : "";
                        var resDef = McpToolCatalog.FindResource(uri);
                        if (resDef == null)
                            return BuildError(idNode, -32602, $"Unknown resource URI '{uri}'.");
                        return BuildResult(idNode, new JsonObject
                        {
                            ["contents"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["uri"] = resDef.Uri,
                                    ["mimeType"] = resDef.MimeType,
                                    ["text"] = resDef.Content
                                }
                            }
                        });
                    }

                    case "prompts/list":
                    {
                        var prArr = new JsonArray();
                        foreach (var p in McpToolCatalog.Prompts)
                        {
                            var argsArr = new JsonArray();
                            foreach (var a in p.Arguments)
                            {
                                argsArr.Add(new JsonObject
                                {
                                    ["name"] = a.Name,
                                    ["description"] = a.Description,
                                    ["required"] = a.Required
                                });
                            }
                            prArr.Add(new JsonObject
                            {
                                ["name"] = p.Name,
                                ["description"] = p.Description,
                                ["arguments"] = argsArr
                            });
                        }
                        return BuildResult(idNode, new JsonObject { ["prompts"] = prArr });
                    }

                    case "prompts/get":
                    {
                        if (!root.TryGetProperty("params", out var pParams) || pParams.ValueKind != JsonValueKind.Object)
                            return BuildError(idNode, -32602, "Missing params object for prompts/get.");
                        string pName = pParams.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                        var prDef = McpToolCatalog.FindPrompt(pName);
                        if (prDef == null)
                            return BuildError(idNode, -32602, $"Unknown prompt '{pName}'.");
                        JsonElement? pArgs = pParams.TryGetProperty("arguments", out var ap) && ap.ValueKind == JsonValueKind.Object ? ap : null;
                        string rendered = McpToolCatalog.RenderPrompt(prDef.Name, pArgs);
                        return BuildResult(idNode, new JsonObject
                        {
                            ["description"] = prDef.Description,
                            ["messages"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["role"] = "user",
                                    ["content"] = new JsonObject
                                    {
                                        ["type"] = "text",
                                        ["text"] = rendered
                                    }
                                }
                            }
                        });
                    }

                    case "tools/list":
                    {
                        var toolsArray = new JsonArray();
                        foreach (var t in McpToolCatalog.Tools)
                        {
                            toolsArray.Add(new JsonObject
                            {
                                ["name"] = t.Name,
                                ["description"] = t.Description,
                                ["inputSchema"] = t.InputSchema.DeepClone()
                            });
                        }
                        return BuildResult(idNode, new JsonObject { ["tools"] = toolsArray });
                    }

                    case "tools/call":
                    {
                        if (!root.TryGetProperty("params", out var callParams) || callParams.ValueKind != JsonValueKind.Object)
                            return BuildError(idNode, -32602, "Missing params object for tools/call.");

                        string toolName = callParams.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                        var tool = McpToolCatalog.FindTool(toolName);
                        if (tool == null)
                            return BuildError(idNode, -32602, $"Unknown tool '{toolName}'.");

                        JsonElement toolArgs;
                        if (callParams.TryGetProperty("arguments", out var ap) && ap.ValueKind == JsonValueKind.Object)
                        {
                            toolArgs = ap;
                        }
                        else
                        {
                            using var emptyDoc = JsonDocument.Parse("{}");
                            toolArgs = emptyDoc.RootElement.Clone();
                        }

                        JsonElement resolvedArgs = ResolveRelativePathsInArgs(toolArgs);
                        JsonElement workerRes = await worker.CallAsync(tool.Action, resolvedArgs);
                        bool isErr = workerRes.TryGetProperty("ok", out var okProp) && okProp.ValueKind == JsonValueKind.False;
                        string formattedText = JsonSerializer.Serialize(workerRes, PrettyJsonOptions);

                        var callResult = new JsonObject
                        {
                            ["content"] = new JsonArray
                            {
                                new JsonObject
                                {
                                    ["type"] = "text",
                                    ["text"] = formattedText
                                }
                            },
                            ["isError"] = isErr
                        };
                        return BuildResult(idNode, callResult);
                    }

                    default:
                        return BuildError(idNode, -32601, $"Method not found: {method}");
                }
            }
            catch (Exception ex)
            {
                var errContent = new JsonObject
                {
                    ["content"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["type"] = "text",
                            ["text"] = JsonSerializer.Serialize(new { ok = false, error = ex.Message }, PrettyJsonOptions)
                        }
                    },
                    ["isError"] = true
                };
                return BuildResult(idNode, errContent);
            }
        }
    }

    private static JsonElement ResolveRelativePathsInArgs(JsonElement rawArgs)
    {
        if (rawArgs.ValueKind != JsonValueKind.Object)
            return rawArgs;

        JsonNode? node = JsonNode.Parse(rawArgs.GetRawText());
        if (node is not JsonObject obj)
            return rawArgs;

        static void NormalizePathProp(JsonObject target, string key)
        {
            if (target[key] is JsonValue jv && jv.TryGetValue<string>(out string? s) && !string.IsNullOrWhiteSpace(s))
            {
                string trimmed = s.Trim();
                if (!Path.IsPathRooted(trimmed))
                    target[key] = Path.GetFullPath(trimmed);
            }
        }

        NormalizePathProp(obj, "projectPath");
        NormalizePathProp(obj, "hcppPath");
        NormalizePathProp(obj, "outputPath");
        NormalizePathProp(obj, "outputDir");
        NormalizePathProp(obj, "flibPath");

        if (obj["hmiExport"] is JsonObject hmiObj)
            NormalizePathProp(hmiObj, "outputPath");

        if (obj["libraries"] is JsonArray libsArr)
        {
            for (int i = 0; i < libsArr.Count; i++)
            {
                if (libsArr[i] is JsonValue lv && lv.TryGetValue<string>(out string? ls) && !string.IsNullOrWhiteSpace(ls) && !Path.IsPathRooted(ls.Trim()))
                    libsArr[i] = Path.GetFullPath(ls.Trim());
                else if (libsArr[i] is JsonObject lo)
                    NormalizePathProp(lo, "flibPath");
            }
        }

        using var doc = JsonDocument.Parse(obj.ToJsonString(WireJsonOptions));
        return doc.RootElement.Clone();
    }

    private static JsonObject BuildResult(JsonNode? id, JsonObject result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["result"] = result
    };

    private static JsonObject BuildError(JsonNode? id, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["error"] = new JsonObject
        {
            ["code"] = code,
            ["message"] = message
        }
    };
}
