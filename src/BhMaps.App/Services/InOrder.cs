using BhMaps.Core.Imaging;

namespace BhMaps.App.Services;

/// <summary>Fills a page of tiles from the top down with a few loads under way at once.</summary>
public static class InOrder
{
    /// <summary>Starts the loads in list order, as many at a time as there are render threads, and ends when the
    /// last one has. Called on the UI thread, which is where every load is started, so nothing here needs a lock.
    /// The first load that throws, or a cancel, stops new ones from starting.</summary>
    public static async Task LoadAsync<T>(IReadOnlyList<T> items, Func<T, Task> load, CancellationToken ct)
    {
        var next = 0;
        async Task Worker()
        {
            while (next < items.Count)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    await load(items[next++]);
                }
                catch
                {
                    next = items.Count;
                    throw;
                }
            }
        }

        await Task.WhenAll(Enumerable.Range(0, RenderQueue.DefaultThreads).Select(_ => Worker()));
    }
}
