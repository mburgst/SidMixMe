namespace SidMixMe.Audio;

public enum RenderProfile { Eco, Balanced, Performance, Live }

/// <summary>One budget for all jobs of a document. The audio thread never waits for a renderer.</summary>
internal sealed class RenderBudget
{
    private volatile RenderProfile _profile = RenderProfile.Balanced;
    private volatile bool _playing, _pressure;
    internal volatile int Active, Analysing; // one writer at a time under RenderPool's lock
    private volatile Player? _main, _cue;
    private int _exports, _waiting;
    internal long Revision;
    internal int Exports => Volatile.Read(ref _exports);
    internal int Waiting => Volatile.Read(ref _waiting);
    internal int Pressure => Math.Max(_main?.Pressure ?? 0, _cue?.Pressure ?? 0);

    // Called only between blocks of background DSP or encoding. The two
    // playback producers refill their rings independently of these tasks.
    // On recovery observe the producer's hold period at reduced throughput.
    internal void YieldForPlayback(CancellationToken token, ref long nextYield)
    {
        int pressure = Pressure;
        if (pressure == 0) return;
        if (pressure >= 2)
        {
            Interlocked.Increment(ref _waiting);
            try
            {
                do
                {
                    token.ThrowIfCancellationRequested();
                    Thread.Sleep(10);
                } while ((pressure = Pressure) >= 2);
            }
            finally { Interlocked.Decrement(ref _waiting); }
        }
        if (pressure == 1 && Environment.TickCount64 >= nextYield)
        {
            nextYield = Environment.TickCount64 + 12;
            Thread.Sleep(2);
        }
    }

    // Poll the producers directly from the pool. A busy GUI must not delay
    // the response to a draining ring on either device.
    internal void Follow(Player main, Player? cue)
    {
        main.Budget = this;
        if (cue != null) cue.Budget = this;
        _main = main;
        _cue = cue;
    }

    private sealed class ExportWork(RenderBudget budget) : IDisposable
    {
        public void Dispose() => Interlocked.Decrement(ref budget._exports);
    }
    internal IDisposable Exporting()
    {
        Interlocked.Increment(ref _exports);
        return new ExportWork(this);
    }

    public RenderProfile Profile
    {
        get => _profile;
        set => _profile = Enum.IsDefined(value) ? value : RenderProfile.Balanced;
    }

    public void Observe(bool playing, bool pressure) => (_playing, _pressure) = (playing, pressure);
    private static bool ActiveOutput(Player? output) => output != null && (output.IsPlaying || output.IsAuditioning);
    internal bool Playing => _playing || ActiveOutput(_main) || ActiveOutput(_cue);
    public int Limit
    {
        get
        {
            int pressure = Pressure;
            return pressure >= 2 ? 1 : Workers(Profile, Environment.ProcessorCount, Playing, _pressure || pressure != 0);
        }
    }

    internal static int Workers(RenderProfile profile, int cores, bool playing, bool pressure)
    {
        int target = profile switch
        {
            RenderProfile.Eco => Math.Min(2, cores / 4),
            RenderProfile.Performance => cores - (playing ? 1 : 0),
            RenderProfile.Live => playing ? 1 : cores / 2,
            _ => cores - (playing ? 2 : 1)
        };
        target = Math.Clamp(target, 1, RenderPool.Maximum);
        return playing && pressure ? Math.Max(1, target / 2) : target;
    }
}

/// <summary>Reusable, low-priority workers outside the application thread pool.
/// A track takes one block at a time, so even one core can produce a live
/// preview of all voices. A profile change applies at the next block.</summary>
internal static class RenderPool
{
    internal const int Maximum = 16;
    private static readonly object Gate = new();
    private static readonly Queue<(Batch Batch, int Track)> Queue = [];
    private static int _threads, _busy, _preferred;
    internal static readonly RenderBudget Default = new();

    private sealed class Batch(RenderBudget budget, Func<int, bool> step, int count, bool analysis, CancellationToken cancel)
    {
        public readonly RenderBudget Budget = budget;
        public readonly bool Analysis = analysis;
        public readonly CancellationToken Cancel = cancel;
        public readonly Func<int, bool> Step = step;
        public int Remaining = count;
        public Exception? Error;
    }

    public static void Run(int count, RenderBudget budget, CancellationToken cancel, Func<int, bool> step, bool analysis = false)
    {
        cancel.ThrowIfCancellationRequested();
        var batch = new Batch(budget, step, count, analysis, cancel);
        lock (Gate)
        {
            int demand = Math.Min(Maximum, Math.Min(Environment.ProcessorCount, count + Queue.Count + _busy));
            while (_threads < demand)
            {
                var thread = new Thread(Worker)
                {
                    Name = "SID render", IsBackground = true, Priority = ThreadPriority.BelowNormal
                };
                thread.Start();
                _threads++;
            }
            for (int i = 0; i < count; i++) Queue.Enqueue((batch, i));
            Monitor.PulseAll(Gate);
            while (batch.Remaining > 0) Monitor.Wait(Gate);
        }
        cancel.ThrowIfCancellationRequested();
        if (batch.Error is { } e) throw new InvalidOperationException(e.Message, e);
    }

    private static bool Take(out (Batch Batch, int Track) work)
    {
        // During playback let stem tracks overtake analysis for at most
        // three blocks in a row. Even a single worker keeps both moving.
        if (_preferred < 3 && Queue.Count > 1 && Queue.Peek().Batch is { Analysis: true, Budget.Playing: true }
            && TryTake(true, out work))
        {
            _preferred++;
            return true;
        }
        if (!TryTake(false, out work)) return false;
        _preferred = 0;
        return true;
    }

    private static bool TryTake(bool playbackOnly, out (Batch Batch, int Track) work)
    {
        for (int i = Queue.Count; i > 0; i--)
        {
            work = Queue.Dequeue();
            var budget = work.Batch.Budget;
            // Never park a worker holding the last free slot. Keep stem
            // renders (including live previews) eligible during critical load.
            if (budget.Active < budget.Limit && (!playbackOnly || !work.Batch.Analysis && budget.Playing) &&
                (!work.Batch.Analysis || budget.Pressure < 2 || work.Batch.Cancel.IsCancellationRequested))
            {
                budget.Active++;
                if (work.Batch.Analysis) budget.Analysing++;
                _busy++;
                return true;
            }
            Queue.Enqueue(work);
        }
        work = default;
        return false;
    }

    private static void Worker()
    {
        while (true)
        {
            (Batch Batch, int Track) work;
            lock (Gate)
                // Pressure can clear without a new job or a signal from
                // another worker. Do not involve the real-time audio thread.
                while (!Take(out work)) Monitor.Wait(Gate, Queue.Count == 0 ? Timeout.Infinite : 25);
            Batch batch = work.Batch;
            bool more = false;
            Exception? error = null;
            try { more = !batch.Cancel.IsCancellationRequested && batch.Step(work.Track); }
            catch (Exception e) { error = e; }
            lock (Gate)
            {
                _busy--;
                batch.Budget.Active--;
                if (batch.Analysis) batch.Budget.Analysing--;
                batch.Error ??= error;
                if (more && batch.Error is null) Queue.Enqueue(work);
                else batch.Remaining--;
                Monitor.PulseAll(Gate);
            }
        }
    }
}
