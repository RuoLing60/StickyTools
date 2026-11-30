using System;
using System.IO;

namespace StickyTools.App.Helpers;

/// <summary>
/// Resolves where the one portable data file lives. Preference: right next to the exe.
/// If the exe folder is read-only (e.g. a locked USB stick), fall back to LOCALAPPDATA.
/// </summary>
public static class PortableStorage
{
    public const string FileName = "上班用小工具.db";

    public static string DatabasePath { get; } = ResolveDatabasePath();

    public static bool IsPortable { get; private set; } = true;

    private static string ResolveDatabasePath()
    {
        var exeDirectory = AppContext.BaseDirectory;
        var candidate = Path.Combine(exeDirectory, FileName);
        try
        {
            var probe = Path.Combine(exeDirectory, $".write-test-{Guid.NewGuid():N}.tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1,
                       FileOptions.DeleteOnClose))
            {
                // The folder is writable; keep the database beside the exe.
            }
            IsPortable = true;
            return candidate;
        }
        catch
        {
            IsPortable = false;
            var fallbackDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "StickyTools");
            Directory.CreateDirectory(fallbackDirectory);
            return Path.Combine(fallbackDirectory, FileName);
        }
    }
}
