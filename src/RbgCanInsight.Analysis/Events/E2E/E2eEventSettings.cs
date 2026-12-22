using RbgCanInsight.Analysis.E2E;

namespace RbgCanInsight.Analysis.Events;

/// <summary>
/// Configuration of the E2E event detector. <see cref="Configs"/> are the user-configured streams; with
/// <see cref="AutoDetectFromDbc"/> messages of the loaded DBC that declare their E2E profile and data ID through the
/// <c>E2EProfile</c> / <c>E2EDataID</c> attributes are checked too (a stream without a declared data ID cannot be
/// verified and is skipped, never guessed).
/// </summary>
public sealed record E2eEventSettings
{
    public bool Enabled { get; init; } = true;
    public bool AutoDetectFromDbc { get; init; } = true;
    public IReadOnlyList<E2eConfig> Configs { get; init; } = [];
    /// <summary>Event budget per stream; a run of identical failures is one event anyway.</summary>
    public int MaxEventsPerStream { get; init; } = 100;

    public bool IsValid => MaxEventsPerStream >= 1 && Configs.All(c => E2eChecker.Validate(c) is null);
}
