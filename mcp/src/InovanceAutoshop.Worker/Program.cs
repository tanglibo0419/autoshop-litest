using System.Diagnostics;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Win32;

namespace InovanceAutoshop.Worker;

public static class Program
{
    internal static readonly JsonSerializerOptions WireJson = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    [STAThread]
    public static int Main(string[] args)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

        // Capture raw stdin/stdout immediately for Base64-framed JSON IPC
        Stream rawIn = Console.OpenStandardInput();
        Stream rawOut = Console.OpenStandardOutput();
        var ipcIn = new StreamReader(rawIn, new UTF8Encoding(false));
        var ipcOut = new StreamWriter(rawOut, new UTF8Encoding(false)) { AutoFlush = true };

        // Silence default Console.Out/Error so native printf/CRT output can never corrupt IPC framing
        Console.SetOut(TextWriter.Null);
        Console.SetError(TextWriter.Null);

        string? explicitDir = null;
        int parentPid = -1;
        for (int i = 0; i < args.Length; i++)
        {
            if ((args[i] == "--autoshop-dir" || args[i] == "-d") && i + 1 < args.Length)
                explicitDir = args[++i];
            else if (args[i] == "--parent-pid" && i + 1 < args.Length)
                int.TryParse(args[++i], out parentPid);
        }

        if (parentPid > 0)
        {
            var watchdog = new Thread(() =>
            {
                try
                {
                    var parent = Process.GetProcessById(parentPid);
                    parent.WaitForExit();
                }
                catch { }
                Environment.Exit(0);
            })
            { IsBackground = true };
            watchdog.Start();
        }

        string? autoShopDir = ResolveAutoShopDirectory(explicitDir);
        if (string.IsNullOrEmpty(autoShopDir) || !File.Exists(Path.Combine(autoShopDir, "AutoShop.exe")))
        {
            WriteEnvelope(ipcOut, "@@AUTOSHOP_READY@@", new
            {
                ok = false,
                error = "Inovance AutoShop installation not found. Install AutoShop (4.10+) or set AUTOSHOP_DIR / AUTOSHOP_EXE pointing to your local AutoShop folder."
            });
            return 2;
        }

        try
        {
            var engine = new AutoshopEngine(autoShopDir);
            object readyPayload = engine.Initialize();
            WriteEnvelope(ipcOut, "@@AUTOSHOP_READY@@", readyPayload);

            string? line;
            while ((line = ipcIn.ReadLine()) != null)
            {
                line = line.Trim();
                if (line.Length == 0) continue;
                if (string.Equals(line, "EXIT", StringComparison.OrdinalIgnoreCase))
                    break;

                if (!line.StartsWith("@@AUTOSHOP_REQ@@", StringComparison.Ordinal))
                    continue;

                string b64 = line["@@AUTOSHOP_REQ@@".Length..].Trim();
                string reqJson;
                try
                {
                    reqJson = Encoding.UTF8.GetString(Convert.FromBase64String(b64));
                }
                catch (Exception ex)
                {
                    WriteEnvelope(ipcOut, "@@AUTOSHOP_RES@@", new
                    {
                        ok = false,
                        error = "Invalid Base64 IPC request: " + ex.Message
                    });
                    continue;
                }

                object resObj = engine.ExecuteJson(reqJson);
                WriteEnvelope(ipcOut, "@@AUTOSHOP_RES@@", resObj);
            }
            return 0;
        }
        catch (Exception ex)
        {
            WriteEnvelope(ipcOut, "@@AUTOSHOP_READY@@", new
            {
                ok = false,
                error = "Fatal worker startup error: " + ex.Message
            });
            return 1;
        }
    }

    private static void WriteEnvelope(StreamWriter writer, string prefix, object payload)
    {
        string json = JsonSerializer.Serialize(payload, WireJson);
        writer.WriteLine(prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
    }

    public static string? ResolveAutoShopDirectory(string? explicitDir)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(explicitDir))
            candidates.Add(explicitDir!);

        string? envDir = Environment.GetEnvironmentVariable("AUTOSHOP_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            candidates.Add(envDir!);

        string? envExe = Environment.GetEnvironmentVariable("AUTOSHOP_EXE");
        if (!string.IsNullOrWhiteSpace(envExe))
        {
            if (File.Exists(envExe))
                candidates.Add(Path.GetDirectoryName(envExe)!);
            else if (Directory.Exists(envExe))
                candidates.Add(envExe!);
        }

        // Registry Uninstall lookup (BYOI dynamic discovery — zero hardcoded personal paths)
        foreach (string regPath in new[]
        {
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
        })
        {
            try
            {
                using RegistryKey? baseKey = Registry.LocalMachine.OpenSubKey(regPath);
                if (baseKey != null)
                {
                    foreach (string subName in baseKey.GetSubKeyNames())
                    {
                        using RegistryKey? sub = baseKey.OpenSubKey(subName);
                        string disp = sub?.GetValue("DisplayName")?.ToString() ?? "";
                        if (disp.Contains("AutoShop", StringComparison.OrdinalIgnoreCase) ||
                            disp.Contains("Inovance", StringComparison.OrdinalIgnoreCase) ||
                            disp.Contains("汇川", StringComparison.OrdinalIgnoreCase))
                        {
                            string? loc = sub?.GetValue("InstallLocation")?.ToString();
                            if (!string.IsNullOrWhiteSpace(loc))
                                candidates.Add(loc!);

                            string? icon = sub?.GetValue("DisplayIcon")?.ToString()?.Trim('"');
                            if (!string.IsNullOrWhiteSpace(icon))
                            {
                                int comma = icon!.IndexOf(',');
                                if (comma > 0) icon = icon[..comma].Trim('"');
                                if (File.Exists(icon))
                                    candidates.Add(Path.GetDirectoryName(icon)!);
                            }

                            string? uninst = sub?.GetValue("UninstallString")?.ToString()?.Trim('"');
                            if (!string.IsNullOrWhiteSpace(uninst) && File.Exists(uninst))
                                candidates.Add(Path.GetDirectoryName(uninst)!);
                        }
                    }
                }
            }
            catch { }
        }

        // Standard vendor folder patterns across fixed drives
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                string root = drive.RootDirectory.FullName;
                candidates.Add(Path.Combine(root, "Inovance"));
                candidates.Add(Path.Combine(root, "Inovance Control"));
                candidates.Add(Path.Combine(root, "Inovance Control", "AutoShop"));
                candidates.Add(Path.Combine(root, "AutoShop"));
                candidates.Add(Path.Combine(root, "Program Files (x86)", "Inovance Control", "AutoShop"));
                candidates.Add(Path.Combine(root, "Program Files (x86)", "Inovance"));
                candidates.Add(Path.Combine(root, "Program Files", "Inovance Control", "AutoShop"));
                candidates.Add(Path.Combine(root, "Program Files", "Inovance"));
            }
        }
        catch { }

        foreach (string raw in candidates)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string dir = raw.Trim().Trim('"');
            if (File.Exists(Path.Combine(dir, "AutoShop.exe")))
                return Path.GetFullPath(dir);

            if (Directory.Exists(dir))
            {
                try
                {
                    string? subMatch = Directory.GetDirectories(dir)
                        .Where(d => File.Exists(Path.Combine(d, "AutoShop.exe")))
                        .OrderByDescending(d => Path.GetFileName(d), StringComparer.OrdinalIgnoreCase)
                        .FirstOrDefault();
                    if (subMatch != null)
                        return Path.GetFullPath(subMatch);
                }
                catch { }
            }
        }

        return null;
    }
}
