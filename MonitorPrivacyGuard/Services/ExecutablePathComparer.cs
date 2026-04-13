using System;
using System.IO;

namespace MonitorPrivacyGuard.Services;

internal static class ExecutablePathComparer
{
    public static bool Equals(string firstPath, string secondPath)
    {
        return string.Equals(
            NormalizeForComparison(firstPath),
            NormalizeForComparison(secondPath),
            StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeForComparison(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath))
        {
            return string.Empty;
        }

        string trimmedPath = executablePath.Trim();
        try
        {
            return TrimTrailingDirectorySeparators(Path.GetFullPath(trimmedPath));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return trimmedPath;
        }
    }

    private static string TrimTrailingDirectorySeparators(string path)
    {
        while (path.Length > 1 &&
            (path[^1] == Path.DirectorySeparatorChar || path[^1] == Path.AltDirectorySeparatorChar))
        {
            path = path[..^1];
        }

        return path;
    }
}
