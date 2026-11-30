using Xunit;

namespace VoiceDictation.Tests;

// This decides whether to abandon a recording mid-flight, so the cases that matter
// are the ones where it must NOT fire — a transient blip, or a service that answered
// once and then stalled.
public class PreviewHealthTests
{
    [Fact]
    public void A_fresh_tracker_is_not_unreachable()
    {
        var h = new PreviewHealth();
        Assert.False(h.LooksUnreachable());
        Assert.False(h.AnySuccess);
        Assert.Equal(0, h.ConsecutiveFailures);
    }

    [Fact]
    public void Repeated_failures_with_nothing_ever_succeeding_means_unreachable()
    {
        var h = new PreviewHealth();
        h.Failure();
        Assert.False(h.LooksUnreachable());
        h.Failure();
        Assert.False(h.LooksUnreachable());
        h.Failure();
        Assert.True(h.LooksUnreachable());
    }

    [Fact]
    public void Regression_a_service_that_answered_once_is_never_declared_unreachable()
    {
        // A stalled-after-working service is a different problem: the final
        // transcription may still succeed, so the recording is worth keeping.
        // Abandoning it here would throw away speech the user already gave.
        var h = new PreviewHealth();
        h.Success();

        for (int i = 0; i < 20; i++) h.Failure();

        Assert.False(h.LooksUnreachable());
        Assert.True(h.AnySuccess);
        Assert.Equal(20, h.ConsecutiveFailures);
    }

    [Fact]
    public void A_success_clears_the_failure_run()
    {
        var h = new PreviewHealth();
        h.Failure();
        h.Failure();
        h.Success();

        Assert.Equal(0, h.ConsecutiveFailures);
        Assert.False(h.LooksUnreachable());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void The_threshold_is_configurable(int threshold)
    {
        var h = new PreviewHealth();
        for (int i = 0; i < threshold - 1; i++) h.Failure();
        Assert.False(h.LooksUnreachable(threshold));

        h.Failure();
        Assert.True(h.LooksUnreachable(threshold));
    }
}
