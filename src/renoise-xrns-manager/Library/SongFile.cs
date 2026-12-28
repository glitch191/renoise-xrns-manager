using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Xml;
using Microsoft.Win32.SafeHandles;

namespace RenoiseXrnsManager.Library;

/// <summary>What the application needs to know about the content of a .xrns file.</summary>
public sealed record SongContent(string Sha256, double? Bpm, string? Error);

/// <summary>Read-only access to song files. Files are always opened with full sharing so Renoise is never blocked.</summary>
public static class SongFile
{
    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);

    /// <summary>Reads the content. Throws IOException or UnauthorizedAccessException when the file cannot be opened right now.</summary>
    public static SongContent Read(string path)
    {
        using var stream = OpenShared(path);
        var hash = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        try
        {
            var bpm = ReadBpm(stream);
            return new SongContent(hash, bpm, bpm is null ? "Song.xml contains no BPM. The file may be damaged." : null);
        }
        catch (InvalidDataException)
        {
            return new SongContent(hash, null, "This file is not a readable Renoise song. Open it in Renoise to check it.");
        }
        catch (XmlException)
        {
            return new SongContent(hash, null, "Song.xml is damaged. Open the song in Renoise to check it.");
        }
    }

    public static string? TryHash(string path)
    {
        try
        {
            using var stream = OpenShared(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static double? ReadBpm(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = archive.GetEntry("Song.xml") ?? throw new InvalidDataException("Song.xml is missing.");
        using var xml = XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, CloseInput = true });
        // The value is near the top of the document, so only the first block is decompressed.
        while (xml.Read())
            if (xml.NodeType == XmlNodeType.Element && xml.Name == "BeatsPerMin")
                return double.TryParse(xml.ReadElementContentAsString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm) ? bpm : null;
        return null;
    }

    /// <summary>Volume serial number and NTFS file id. Works even while another program holds the file exclusively.</summary>
    public static string GetFileId(string path)
    {
        const uint shareAll = 7, openExisting = 3, backupSemantics = 0x02000000;
        const int fileIdInfo = 18;
        using var handle = CreateFileW(path, 0, shareAll, 0, openExisting, backupSemantics, 0);
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, fileIdInfo, out var info, (uint)Marshal.SizeOf<FileIdInfo>()))
            return "";
        return $"{info.VolumeSerialNumber:X16}:{info.IdHigh:X16}{info.IdLow:X16}";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdInfo
    {
        public ulong VolumeSerialNumber;
        public ulong IdLow;
        public ulong IdHigh;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileIdInfo info, uint size);
}
