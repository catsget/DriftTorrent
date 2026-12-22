using System.Runtime.InteropServices;

namespace DriftTorrent;

internal sealed record DiskSpace(string Name, long Free, long Total)
{
    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    static extern bool GetDiskFreeSpaceEx(string path, out long available, out long total, out long free);

    public static DiskSpace? Read(string folder)
    {
        if (!Path.IsPathFullyQualified(folder)) return null;
        var directory = new DirectoryInfo(folder);
        var root = directory.Root.Name.TrimEnd('\\');
        // The default download directory might not exist before the first download.
        // Query the actual path to account for volume mount points and per-user quotas.
        while (directory != null) {
            var path = Path.TrimEndingDirectorySeparator(directory.FullName);
            if (!Path.EndsInDirectorySeparator(path)) path += Path.DirectorySeparatorChar;
            if (GetDiskFreeSpaceEx(path, out long available, out long total, out _))
                return total > 0 ? new(root, Math.Clamp(available, 0, total), total) : null;
            if (Marshal.GetLastWin32Error() is not (2 or 3)) break;
            directory = directory.Parent;
        }
        return null;
    }
}
