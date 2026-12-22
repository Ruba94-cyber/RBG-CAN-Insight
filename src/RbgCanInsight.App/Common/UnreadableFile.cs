using System.IO;

namespace RbgCanInsight.App.Common;

internal static class UnreadableFile
{
    /// <summary>Copies a user file that could not be read to "name.unreadable", so that the next save,
    /// which starts from an empty list, does not destroy the only copy.</summary>
    public static void Keep(string path)
    {
        try { File.Copy(path, path + ".unreadable", overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FileLog.Error("KeepUnreadableFile", ex);
        }
    }
}
