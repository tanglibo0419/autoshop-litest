using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace InovanceAutoshop.Worker;

public sealed record HcppEntryInfo(string RelativePath, int UncompressedSize);
public sealed record HcppPackSummary(string HcppPath, long FileSize, int EntryCount, uint Crc32, ushort Version = 0x0300);

public sealed class ProjectWorkspaceContext
{
    public required string HcpPath { get; init; }
    public required string ProjectDir { get; init; }
    public required string ProjectName { get; init; }
    public string? SourceHcppPath { get; init; }
    public bool AutoPackHcpp { get; init; }

    public HcppPackSummary? CommitIfNeeded()
    {
        if (!AutoPackHcpp || string.IsNullOrWhiteSpace(SourceHcppPath))
            return null;
        return HcppContainer.Pack(ProjectDir, SourceHcppPath!);
    }
}

public static class HcppContainer
{
    static HcppContainer()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding GbkEncoding => Encoding.GetEncoding(936);

    // IEEE 802.3 CRC-32 matching InterfaceMgr.dll!?g_GenCrc32Code@@YAKPAEK@Z
    public static uint ComputeCrc32(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
        }
        return ~crc;
    }

    public static List<HcppEntryInfo> Unpack(string hcppPath, string outputDir, out string? mainHcpPath, out ushort version, out uint crc32)
    {
        string fullHcpp = Path.GetFullPath(hcppPath);
        if (!File.Exists(fullHcpp))
            throw new FileNotFoundException($"HCPP archive not found: {fullHcpp}", fullHcpp);

        byte[] raw = File.ReadAllBytes(fullHcpp);
        if (raw.Length < 0x24 || Encoding.ASCII.GetString(raw, 0, 4) != "PPCH")
            throw new InvalidDataException($"Invalid .hcpp header in '{fullHcpp}' (expected 'PPCH' magic).");

        version = BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(4, 2));
        uint uncompSz = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(6, 4));
        uint compSz = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(10, 4));
        uint fileCount = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x20, 4));

        if (0x24 + (long)compSz > raw.Length)
            throw new InvalidDataException($"Truncated .hcpp archive '{fullHcpp}'.");

        crc32 = ComputeCrc32(raw.AsSpan(0x24, (int)compSz));
        if (0x24 + (long)compSz + 4 <= raw.Length)
        {
            uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0x24 + (int)compSz, 4));
            if (version >= 0x0300 && expectedCrc != crc32)
            {
                throw new InvalidDataException(
                    $"CRC32 mismatch in '{fullHcpp}': expected 0x{expectedCrc:X8}, computed 0x{crc32:X8}.");
            }
        }

        string fullOutDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(fullOutDir);
        RequireEmptyDestination(fullOutDir);
        string normalizedRoot = fullOutDir.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        using var msIn = new MemoryStream(raw, 0x24, (int)compSz, writable: false);
        using var z = new ZLibStream(msIn, CompressionMode.Decompress);
        using var msOut = new MemoryStream((int)Math.Max(uncompSz, 64));
        z.CopyTo(msOut);
        byte[] dec = msOut.ToArray();

        Encoding nameEnc = version >= 0x0300 ? Encoding.UTF8 : GbkEncoding;
        var entries = new List<HcppEntryInfo>((int)fileCount);
        mainHcpPath = null;
        int pos = 0;

        for (int i = 0; i < fileCount && pos + 8 <= dec.Length; i++)
        {
            uint recLen = BinaryPrimitives.ReadUInt32LittleEndian(dec.AsSpan(pos, 4));
            uint nameLen = BinaryPrimitives.ReadUInt32LittleEndian(dec.AsSpan(pos + 4, 4));
            if (pos + 12 + (long)nameLen > dec.Length)
                throw new InvalidDataException($"Truncated entry #{i} name in '{fullHcpp}'.");

            string relName = nameEnc.GetString(dec, pos + 8, (int)nameLen).Replace('/', '\\').TrimStart('\\');
            uint dataLen = BinaryPrimitives.ReadUInt32LittleEndian(dec.AsSpan(pos + 8 + (int)nameLen, 4));
            if (pos + 12 + (long)nameLen + dataLen > dec.Length)
                throw new InvalidDataException($"Truncated entry '{relName}' payload in '{fullHcpp}'.");

            string outPath = Path.GetFullPath(Path.Combine(fullOutDir, relName));
            if (!outPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Unsafe relative path in .hcpp archive: '{relName}'.");

            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            File.WriteAllBytes(outPath, dec.AsSpan(pos + 12 + (int)nameLen, (int)dataLen).ToArray());

            if (mainHcpPath == null && relName.EndsWith(".hcp", StringComparison.OrdinalIgnoreCase))
                mainHcpPath = outPath;

            entries.Add(new HcppEntryInfo(relName, (int)dataLen));
            int naturalStep = 12 + (int)nameLen + (int)dataLen;
            pos += (recLen >= naturalStep && pos + (long)recLen <= dec.Length) ? (int)recLen : naturalStep;
        }

        return entries;
    }

    public static HcppPackSummary Pack(string projectDir, string outHcppPath, ushort containerVersion = 0x0300)
    {
        string fullDir = Path.GetFullPath(projectDir);
        if (!Directory.Exists(fullDir))
            throw new DirectoryNotFoundException($"Project directory not found: {fullDir}");

        string fullOut = Path.GetFullPath(outHcppPath);
        string? outParent = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outParent))
            Directory.CreateDirectory(outParent);

        var allFiles = Directory.GetFiles(fullDir, "*", SearchOption.TopDirectoryOnly)
            .Where(f =>
            {
                string name = Path.GetFileName(f);
                if (name.EndsWith(".hcpp", StringComparison.OrdinalIgnoreCase)) return false;
                if (name.EndsWith(".hcp.xml", StringComparison.OrdinalIgnoreCase)) return false;
                if (name.EndsWith(".boot.xml", StringComparison.OrdinalIgnoreCase)) return false;
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            })
            .OrderBy(f => f.EndsWith(".hcp", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Encoding nameEnc = containerVersion >= 0x0300 ? Encoding.UTF8 : GbkEncoding;
        using var payloadMs = new MemoryStream();
        using (var bw = new BinaryWriter(payloadMs, Encoding.UTF8, leaveOpen: true))
        {
            foreach (string f in allFiles)
            {
                string rel = Path.GetRelativePath(fullDir, f).Replace('/', '\\');
                byte[] nameBytes = nameEnc.GetBytes(rel);
                byte[] dataBytes = File.ReadAllBytes(f);
                uint recLen = (uint)(12 + nameBytes.Length + dataBytes.Length);
                bw.Write(recLen);
                bw.Write((uint)nameBytes.Length);
                bw.Write(nameBytes);
                bw.Write((uint)dataBytes.Length);
                bw.Write(dataBytes);
            }
            if (containerVersion >= 0x0300)
                bw.Write(0u); // 4-byte trailing zero pad matching AutoShop 4.12 PPCH v0x0300 format
        }

        byte[] uncomp = payloadMs.ToArray();
        using var compMs = new MemoryStream();
        using (var zs = new ZLibStream(compMs, CompressionLevel.Optimal, leaveOpen: true))
        {
            zs.Write(uncomp, 0, uncomp.Length);
        }
        byte[] comp = compMs.ToArray();
        uint crc = ComputeCrc32(comp);

        bool writeTrailingCrc = containerVersion >= 0x0300;
        byte[] outBytes = new byte[0x24 + comp.Length + (writeTrailingCrc ? 4 : 0)];
        Encoding.ASCII.GetBytes("PPCH").CopyTo(outBytes, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(outBytes.AsSpan(4, 2), containerVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(outBytes.AsSpan(6, 4), (uint)uncomp.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(outBytes.AsSpan(10, 4), (uint)comp.Length);
        if (containerVersion == 0x0200)
        {
            outBytes[0x1D] = 0x01;
            outBytes[0x1E] = 0x01;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(outBytes.AsSpan(0x20, 4), (uint)allFiles.Count);
        Buffer.BlockCopy(comp, 0, outBytes, 0x24, comp.Length);
        if (writeTrailingCrc)
            BinaryPrimitives.WriteUInt32LittleEndian(outBytes.AsSpan(0x24 + comp.Length, 4), crc);

        string tmpOut = fullOut + ".tmp";
        File.WriteAllBytes(tmpOut, outBytes);
        File.Move(tmpOut, fullOut, overwrite: true);

        return new HcppPackSummary(fullOut, outBytes.Length, allFiles.Count, crc, containerVersion);
    }

    private static void RequireEmptyDestination(string folder)
    {
        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
            throw new IOException($"Refusing to replace non-empty project directory: {folder}. Use a new path.");
    }

    public static ProjectWorkspaceContext ResolveWorkspace(string projectPath, bool isCreate = false, bool? packHcppOverride = null)
    {
        if (string.IsNullOrWhiteSpace(projectPath))
            throw new ArgumentException("projectPath is required.");

        string full = Path.GetFullPath(projectPath.Trim());
        string ext = Path.GetExtension(full);
        if (isCreate && packHcppOverride == true && !ext.Equals(".hcpp", StringComparison.OrdinalIgnoreCase))
        {
            string dir = ext.Equals(".hcp", StringComparison.OrdinalIgnoreCase) ? Path.GetDirectoryName(full)! : full;
            string archive = Path.Combine(Path.GetDirectoryName(dir) ?? dir, Path.GetFileNameWithoutExtension(full) + ".hcpp");
            if (File.Exists(archive))
                throw new IOException($"Archive already exists: {archive}. Use a new path.");
        }
        if (isCreate && File.Exists(full))
            throw new IOException($"Project already exists: {full}. Use a new path.");

        if (string.Equals(ext, ".hcpp", StringComparison.OrdinalIgnoreCase))
        {
            string parentDir = Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
            string stem = Path.GetFileNameWithoutExtension(full);
            string workDir = Path.Combine(parentDir, stem + "_project");

            if (isCreate)
            {
                RequireEmptyDestination(workDir);
                Directory.CreateDirectory(workDir);
                return new ProjectWorkspaceContext
                {
                    HcpPath = Path.Combine(workDir, stem + ".hcp"),
                    ProjectDir = workDir,
                    ProjectName = stem,
                    SourceHcppPath = full,
                    AutoPackHcpp = packHcppOverride ?? true
                };
            }

            // The archive is the input. Never delete an existing sibling or trust its timestamps.
            if (!File.Exists(full))
                throw new FileNotFoundException($"Project file not found: {full}", full);
            if (Directory.Exists(workDir) && Directory.EnumerateFileSystemEntries(workDir).Any())
                workDir += "_" + Guid.NewGuid().ToString("N")[..12];
            Unpack(full, workDir, out string? unpackedHcp, out _, out _);
            string expectedHcp = unpackedHcp ?? throw new InvalidDataException("Missing .hcp in archive.");

            return new ProjectWorkspaceContext
            {
                HcpPath = expectedHcp,
                ProjectDir = Path.GetDirectoryName(expectedHcp)!,
                ProjectName = Path.GetFileNameWithoutExtension(expectedHcp),
                SourceHcppPath = full,
                AutoPackHcpp = packHcppOverride ?? true
            };
        }

        if (string.Equals(ext, ".hcp", StringComparison.OrdinalIgnoreCase))
        {
            string projDir = Path.GetDirectoryName(full) ?? Directory.GetCurrentDirectory();
            string stem = Path.GetFileNameWithoutExtension(full);
            if (isCreate)
            {
                RequireEmptyDestination(projDir);
                Directory.CreateDirectory(projDir);
            }
            else if (!File.Exists(full))
                throw new FileNotFoundException($"HCP project file not found: {full}", full);

            bool shouldPack = packHcppOverride ?? false;
            return new ProjectWorkspaceContext
            {
                HcpPath = full,
                ProjectDir = projDir,
                ProjectName = stem,
                SourceHcppPath = shouldPack ? Path.Combine(Path.GetDirectoryName(projDir) ?? projDir, stem + ".hcpp") : null,
                AutoPackHcpp = shouldPack
            };
        }

        // Directory path passed
        if (Directory.Exists(full) && !isCreate)
        {
            string? foundHcp = Directory.GetFiles(full, "*.hcp", SearchOption.TopDirectoryOnly).FirstOrDefault();
            if (foundHcp != null)
            {
                string stem = Path.GetFileNameWithoutExtension(foundHcp);
                bool shouldPack = packHcppOverride ?? false;
                return new ProjectWorkspaceContext
                {
                    HcpPath = foundHcp,
                    ProjectDir = full,
                    ProjectName = stem,
                    SourceHcppPath = shouldPack ? Path.Combine(Path.GetDirectoryName(full) ?? full, stem + ".hcpp") : null,
                    AutoPackHcpp = shouldPack
                };
            }
        }

        // Default: treat path without extension as directory containing <name>.hcp
        string dirName = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (isCreate) RequireEmptyDestination(full);
        Directory.CreateDirectory(full);
        string defaultHcp = Path.Combine(full, dirName + ".hcp");
        bool pack = packHcppOverride ?? false;
        return new ProjectWorkspaceContext
        {
            HcpPath = defaultHcp,
            ProjectDir = full,
            ProjectName = dirName,
            SourceHcppPath = pack ? Path.Combine(Path.GetDirectoryName(full) ?? full, dirName + ".hcpp") : null,
            AutoPackHcpp = pack
        };
    }
}
