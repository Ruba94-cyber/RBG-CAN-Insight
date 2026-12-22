using System.IO;

namespace RbgCanInsight.App.Common;

internal static class UnreadableFile
{
    /// <summary>Copies a user file that could not be read to "name.unreadable" (or a UTC-timestamped sibling
    /// when a previous backup already exists), so neither the next save nor a repeated failure destroys an
    /// earlier copy.</summary>
    public static string? Keep(string path)
    {
        try
        {
            var backup = path + ".unreadable";
            if (File.Exists(backup))
            {
                var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmssfff", System.Globalization.CultureInfo.InvariantCulture);
                backup = $"{path}.{stamp}.unreadable";
                var suffix = 1;
                while (File.Exists(backup))
                {
                    backup = $"{path}.{stamp}-{suffix++}.unreadable";
                }
            }

            File.Copy(path, backup, overwrite: false);
            return backup;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLog.Error("KeepUnreadableFile", ex);
            return null;
        }
    }
}
