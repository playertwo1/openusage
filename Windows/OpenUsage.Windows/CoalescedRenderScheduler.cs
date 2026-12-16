namespace OpenUsage.Windows;

internal sealed class CoalescedRenderScheduler : IDisposable
{
    private readonly Action render;
    private readonly TimeSpan delay;
    private readonly object sync = new();
    private System.Threading.Timer? timer;
    private SynchronizationContext? pendingContext;
    private long generation;
    private bool pending;
    private bool disposed;

    public CoalescedRenderScheduler(Action render, TimeSpan? delay = null)
    {
        this.render = render;
        this.delay = delay ?? TimeSpan.FromMilliseconds(50);
    }

    public void RequestRender()
    {
        lock (sync)
        {
            if (disposed || pending) return;
            pending = true;
            pendingContext = SynchronizationContext.Current;
            timer ??= new System.Threading.Timer(OnTimer, null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            timer.Change(delay, Timeout.InfiniteTimeSpan);
        }
    }

    public void CancelPending()
    {
        lock (sync)
        {
            generation++;
            pending = false;
            pendingContext = null;
            timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
    }

    public void FlushNow()
    {
        CancelPending();
        render();
    }

    private void OnTimer(object? _)
    {
        SynchronizationContext? context;
        long expectedGeneration;
        lock (sync)
        {
            if (disposed || !pending) return;
            pending = false;
            context = pendingContext;
            pendingContext = null;
            expectedGeneration = generation;
        }

        if (context is not null)
        {
            context.Post(_ =>
            {
                bool shouldRun;
                lock (sync) shouldRun = !disposed && generation == expectedGeneration;
                if (shouldRun) render();
            }, null);
        }
        else
        {
            bool shouldRun;
            lock (sync) shouldRun = !disposed && generation == expectedGeneration;
            if (shouldRun) render();
        }
    }

    public void Dispose()
    {
        System.Threading.Timer? toDispose;
        lock (sync)
        {
            if (disposed) return;
            disposed = true;
            generation++;
            pending = false;
            pendingContext = null;
            toDispose = timer;
            timer = null;
        }
        toDispose?.Dispose();
    }
}
