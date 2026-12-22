namespace RbgCanInsight.Analysis;

/// <summary>Lets a long-running operation switch the view when it finishes, but only if the user (or any other
/// caller) has not navigated since it started, so a late automatic switch never overrides a deliberate choice.</summary>
public sealed class AutoNavigationGuard
{
    private long _version;

    /// <summary>Call on every change of the selected view.</summary>
    public void NoteNavigation() => Interlocked.Increment(ref _version);

    /// <summary>Captures the current navigation state when the operation starts.</summary>
    public long Begin() => Interlocked.Read(ref _version);

    /// <summary>True when no navigation happened since <paramref name="token"/> was taken.</summary>
    public bool CanSwitch(long token) => Interlocked.Read(ref _version) == token;
}
