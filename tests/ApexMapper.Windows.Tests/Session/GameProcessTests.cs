using System.Diagnostics;
using ApexMapper.Windows.Session;
using Xunit;

namespace ApexMapper.Windows.Tests.Session;

public class GameProcessTests
{
    private static Process StartChild() => Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1")
    {
        CreateNoWindow = true,
        UseShellExecute = false,
        RedirectStandardOutput = true,
    })!;

    [Fact]
    public void A_running_process_is_found_by_its_path_and_a_missing_path_is_not()
    {
        using var game = GameProcess.Find(Environment.ProcessPath!);

        Assert.NotNull(game);
        Assert.Null(GameProcess.Find(@"C:\Nowhere\NotAGame.exe"));
    }

    [Fact]
    public async Task Exit_is_reported_once_the_last_process_ends()
    {
        using var first = StartChild();
        using var second = StartChild();
        using var game = GameProcess.Watch([(uint)first.Id, (uint)second.Id])!;
        var cancel = TestContext.Current.CancellationToken;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        game.OnExit(exited.SetResult);

        first.Kill();
        await first.WaitForExitAsync(cancel);
        await Task.Delay(200, cancel);
        Assert.False(exited.Task.IsCompleted, "one of two processes is still running");

        second.Kill();
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5), cancel);
    }

    [Fact]
    public async Task A_game_that_already_exited_reports_at_once_and_a_disposed_watch_reports_nothing()
    {
        using var child = StartChild();
        using var game = GameProcess.Watch([(uint)child.Id])!;
        var cancel = TestContext.Current.CancellationToken;
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        child.Kill();
        await child.WaitForExitAsync(cancel);

        game.OnExit(exited.SetResult);
        await exited.Task.WaitAsync(TimeSpan.FromSeconds(5), cancel);

        using var other = StartChild();
        using var watch = GameProcess.Watch([(uint)other.Id])!;
        var late = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        watch.OnExit(late.SetResult);
        watch.Dispose();
        other.Kill();
        await other.WaitForExitAsync(cancel);
        await Task.Delay(300, cancel);
        Assert.False(late.Task.IsCompleted);
    }
}
