using System.Runtime.InteropServices;
using RenoiseXrnsManager.Audio;

namespace RenoiseXrnsManager.Rendering;

/// <summary>Checks a rendered WAV and puts it next to its song. The only code that writes in the music folders.</summary>
public static class WavDelivery
{
    private const float SilenceLevel = 0.00003f; // about -90 dB
    private const string PartialExtension = ".renoise-xrns-manager.part";

    /// <summary>Reads the whole file. Throws when it is unreadable, empty or incomplete.</summary>
    public static (TimeSpan Duration, bool IsSilent) Inspect(string file)
    {
        using var source = new WavSampleSource(file);
        var expected = (long)Math.Round(source.Duration.TotalSeconds * source.WaveFormat.SampleRate) * source.WaveFormat.Channels;
        if (expected <= 0) throw new InvalidDataException("The rendered WAV is empty.");
        var buffer = new float[1 << 16];
        long total = 0;
        var silent = true;
        for (int read; (read = source.Read(buffer)) > 0; total += read)
            for (var i = 0; silent && i < read; i++)
                if (Math.Abs(buffer[i]) > SilenceLevel) silent = false;
        if (total < expected) throw new InvalidDataException("The rendered WAV is incomplete.");
        return (source.Duration, silent);
    }

    /// <summary>
    /// Moves the checked file to its place in one step. An existing WAV is never overwritten: with
    /// <paramref name="recycle"/> it goes to the Recycle Bin first, otherwise the call fails.
    /// </summary>
    public static void Place(string rendered, string target, Action<string>? recycle)
    {
        if (recycle is null && File.Exists(target)) throw new IOException("A WAV appeared next to the song during the render. It was left untouched.");
        var ready = rendered;
        if (!string.Equals(Path.GetPathRoot(Path.GetFullPath(rendered)), Path.GetPathRoot(Path.GetFullPath(target)), StringComparison.OrdinalIgnoreCase))
        {
            ready = target + PartialExtension; // on the same drive as the target, so the last step is a rename
            File.Copy(rendered, ready, true);
        }
        try
        {
            if (recycle is not null && File.Exists(target)) recycle(target);
            File.Move(ready, target, false);
        }
        catch
        {
            if (ready != rendered) File.Delete(ready);
            throw;
        }
        if (ready != rendered) File.Delete(rendered);
    }

    public static void MoveToRecycleBin(string file)
    {
        const uint delete = 3;
        // Undo means Recycle Bin. Windows asks the user if the file could only be deleted for good.
        const ushort allowUndo = 0x40, noConfirmation = 0x10, silent = 0x4, noErrorDialog = 0x400, warnIfPermanent = 0x4000;
        var operation = new FileOperation { Function = delete, From = Path.GetFullPath(file) + "\0", Flags = allowUndo | noConfirmation | silent | noErrorDialog | warnIfPermanent };
        var result = SHFileOperation(ref operation);
        if (result != 0 || operation.Aborted || File.Exists(file))
            throw new IOException($"The old WAV could not be moved to the Recycle Bin (code {result}). It was left in place.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileOperation
    {
        public nint Window;
        public uint Function;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public nint NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref FileOperation operation);
}
