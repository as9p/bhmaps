using System.Windows.Threading;

namespace BhMaps.Core.Imaging;

/// <summary>A few dedicated STA threads, each with a Dispatcher, that share the composites between them.
/// Composition never runs on the UI thread or the thread pool.</summary>
public sealed class RenderQueue : IDisposable
{
    /// <summary>Half the processors, and never more than four: past that the pictures come no faster, and each
    /// thread holds the full-size art of one map while it draws.</summary>
    public static readonly int DefaultThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    private readonly Lane[] _lanes;
    private readonly object _gate = new();
    private bool _disposed;

    public RenderQueue(int? threads = null)
    {
        _lanes = [.. Enumerable.Range(0, threads ?? DefaultThreads).Select(i => new Lane(i))];
    }

    /// <summary>Runs the work on the thread with the least waiting. Work started one after another may finish in
    /// any order.</summary>
    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Lane lane;
        lock (_gate)
        {
            lane = _lanes.MinBy(l => l.Pending)!;
            lane.Pending++;
        }

        try
        {
            return await lane.Dispatcher.InvokeAsync(work, DispatcherPriority.Normal, ct).Task.ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                lane.Pending--;
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var lane in _lanes)
        {
            lane.Dispatcher.InvokeShutdown();
        }

        foreach (var lane in _lanes)
        {
            lane.Thread.Join(TimeSpan.FromSeconds(2));
        }
    }

    private sealed class Lane
    {
        public Lane(int index)
        {
            var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
            Thread = new Thread(() =>
            {
                ready.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            })
            {
                IsBackground = true,
                Name = $"BhMaps render {index + 1}",
            };
            Thread.SetApartmentState(ApartmentState.STA);
            Thread.Start();
            Dispatcher = ready.Task.GetAwaiter().GetResult();
        }

        public Thread Thread { get; }

        public Dispatcher Dispatcher { get; }

        /// <summary>Work given to this thread that has not finished. Guarded by the queue's gate.</summary>
        public int Pending { get; set; }
    }
}
