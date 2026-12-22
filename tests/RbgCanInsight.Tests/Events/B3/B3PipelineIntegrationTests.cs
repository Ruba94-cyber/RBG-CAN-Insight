using RbgCanInsight.Analysis;
using RbgCanInsight.Analysis.Events;
using RbgCanInsight.Diagnostics;
using Xunit;

namespace RbgCanInsight.Tests.Events.B3;

public sealed class B3PipelineIntegrationTests
{
    [Fact]
    public void FullPipelineRunsAllB3SlotsOnAFlashSequenceWithoutFailures()
    {
        var frames = FlashScenario.Clean(4).ToFrames();
        var conversations = DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));
        var result = VehicleEventPipeline.Default.RunDetailed(
            new VehicleEventContext(frames, conversations, null, VehicleEventContext.DefaultGapThresholdNanoseconds),
            CancellationToken.None);
        Assert.Empty(result.Failures);
        Assert.Empty(VehicleEventValidator.Validate(result.Events, frames.Count));
        var kinds = result.Events.Select(e => e.KindId).ToHashSet();
        Assert.Contains(UdsTransferDetector.CompletedKind, kinds);
        Assert.Contains(SecurityAccessDetector.UnlockedKind, kinds);
        Assert.Contains(EcuStateDetector.SessionKind, kinds);
        Assert.DoesNotContain(result.Events, e => e.KindId.StartsWith(UdsConformanceDetector.KindPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public void ConversationBasedInputGivesTheSameEventsAsFrameBasedInput()
    {
        var frames = FlashScenario.Clean(2).ToFrames();
        var conversations = DiagnosticConversationBuilder.Build(frames, UdsTransactionAnalyzer.Analyze(frames));
        var withConversations = new UdsTransferDetector().Detect(
            new VehicleEventContext(frames, conversations), CancellationToken.None).ToList();
        var withoutConversations = new UdsTransferDetector().Detect(
            new VehicleEventContext(frames, []), CancellationToken.None).ToList();
        Assert.Equal(withoutConversations.Select(e => e.KindId), withConversations.Select(e => e.KindId));
    }
}
