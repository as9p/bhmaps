using BhMaps.App.Services;
using BhMaps.Core.Imaging;

namespace BhMaps.Core.Tests;

public class InOrderTests
{
    [Fact]
    public async Task LoadAsync_StartsInListOrderAndLoadsEveryItemOnce()
    {
        var started = new List<int>();

        await InOrder.LoadAsync(
            [.. Enumerable.Range(0, 20)],
            i =>
            {
                started.Add(i);
                return Task.CompletedTask;
            },
            default);

        Assert.Equal(Enumerable.Range(0, 20), started);
    }

    [Fact]
    public async Task LoadAsync_StartsNothingMoreAfterACancel()
    {
        using var cts = new CancellationTokenSource();
        var started = 0;
        var hold = new TaskCompletionSource();

        var load = InOrder.LoadAsync(
            [.. Enumerable.Range(0, 20)],
            _ =>
            {
                started++;
                return hold.Task;
            },
            cts.Token);
        cts.Cancel();
        hold.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => load);
        Assert.Equal(RenderQueue.DefaultThreads, started);
    }
}
