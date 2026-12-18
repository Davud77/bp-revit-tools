using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace BotPlus.Shared;

internal static class OutputPaths
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");
    private const uint DontVerifyFolder = 0x00004000;

    internal static string Root
    {
        get
        {
            int result = SHGetKnownFolderPath(in DownloadsId, DontVerifyFolder, IntPtr.Zero, out IntPtr path);
            try
            {
                Marshal.ThrowExceptionForHR(result);
                string? downloads = Marshal.PtrToStringUni(path);
                if (string.IsNullOrEmpty(downloads)) throw new IOException("Не удалось найти системную папку «Загрузки».");
                return Path.Combine(downloads, "BotPlus");
            }
            finally { Marshal.FreeCoTaskMem(path); }
        }
    }

    internal static string DirectoryFor(string module) => Directory.CreateDirectory(Path.Combine(Root, module)).FullName;

    internal static string ProjectName(string title)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string name = new string(title.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ', '.');
        if (name.Length > 70) name = name[..70].TrimEnd(' ', '.');
        return name.Length == 0 ? "Проект" : name;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, IntPtr token, out IntPtr path);
}
