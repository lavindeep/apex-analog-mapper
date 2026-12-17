using System.Diagnostics;
using ApexMapper.Windows.Timing;
using Xunit;

namespace ApexMapper.Windows.Tests.Timing;

public class HighResolutionTimerTests
{
    [Fact]
    public async Task Wait_returns_true_per_period_and_false_once_stopped()
    {
        using var fast = new HighResolutionTimer(1);
        Assert.True(fast.WaitNext());
        Assert.True(fast.WaitNext());

        // The next period is well beyond the test timeout. Only Stop can release the waiter in time.
        using var timer = new HighResolutionTimer(10_000);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The test needs a pool worker to call Stop even while the native wait is blocked.
        var waiter = Task.Factory.StartNew(() =>
        {
            started.SetResult();
            return timer.WaitNext();
        }, TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken);
        timer.Stop();

        Assert.False(await waiter.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken));
        Assert.False(timer.WaitNext());
        fast.Stop();
        Assert.False(fast.WaitNext());
    }

    [Fact]
    public void A_period_under_one_millisecond_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HighResolutionTimer(0));
    }

    [HardwareFact]
    public void Period_p99_is_under_the_threshold()
    {
        using var timer = new HighResolutionTimer(1);
        var periods = new List<double>(4000);
        var last = Stopwatch.GetTimestamp();
        timer.WaitNext();
        last = Stopwatch.GetTimestamp();
        for (var i = 0; i < 3000; i++)
        {
            timer.WaitNext();
            var now = Stopwatch.GetTimestamp();
            periods.Add((now - last) * 1000d / Stopwatch.Frequency);
            last = now;
        }
        periods.Sort();

        var p99 = periods[(int)(0.99 * (periods.Count - 1))];
        Assert.True(p99 < HardwareThresholds.TimerPeriodP99Ms, $"p99 {p99:F2} ms, max {periods[^1]:F2} ms.");
    }
}
