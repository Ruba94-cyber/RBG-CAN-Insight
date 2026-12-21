namespace RbgCanInsight.DiagData;

/// <summary>Shared size caps for whole-file text/JSON loaders, checked on the file length before anything is read.</summary>
public static class InputLimits
{
    /// <summary>Largest JSON / project / script / sidecar file read into memory in one piece (64 MiB).</summary>
    public const long MaxJsonFileBytes = 64L * 1024 * 1024;

    /// <summary>True when the file exists and is no larger than <paramref name="limitBytes"/>.</summary>
    public static bool IsWithin(string path, long limitBytes = MaxJsonFileBytes) =>
        new FileInfo(path).Length <= limitBytes;

    /// <summary>Throws <see cref="InvalidDataException"/> naming the file and the limit when the file is too large.</summary>
    public static void EnsureWithin(string path, string what, long limitBytes = MaxJsonFileBytes)
    {
        var length = new FileInfo(path).Length;
        if (length > limitBytes)
            throw new InvalidDataException(
                $"{what} '{Path.GetFileName(path)}' is {length / (1024 * 1024)} MiB, which exceeds the {limitBytes / (1024 * 1024)} MiB safety limit.");
    }
}
