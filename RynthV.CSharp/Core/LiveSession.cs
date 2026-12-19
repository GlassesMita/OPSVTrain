using OpenSV;

namespace RynthV;

/// <summary>Progressive stereo timeline. Update takes ownership of an isolated project snapshot.</summary>
public sealed class LiveSession : IDisposable
{
    public const int SampleRate = 48000;
    internal static int Frame(double seconds) => checked((int)Math.Round(seconds * SampleRate, MidpointRounding.AwayFromZero));

    private sealed class Revision(Project song, int estimated)
    {
        public readonly Project Song = song;
        public readonly CancellationTokenSource Stop = new();
        public volatile LiveLayer[]? Layers;
        public volatile int Frames = estimated;
        public volatile int Percent;
        public volatile string? Error;
        public volatile int Reused;
        public volatile int Phrases;
    }

    private readonly object changes = new(), worker = new();
    private readonly RenderResources resources = new();
    private readonly AudioCache cache = new();
    private volatile Revision? current;
    private volatile int position;
    private volatile bool metronome;
    private bool disposed;

    public bool Metronome { get => metronome; set => metronome = value; }
    public double DurationSeconds
    {
        get
        {
            var revision = current;
            if (revision == null) return 0;
            double seconds = (double)revision.Frames / SampleRate;
            return metronome ? Math.Max(seconds, revision.Song.Time.Seconds(32 * TimeAxis.Quarter)) : seconds;
        }
    }
    public double Progress => (current?.Percent ?? 10000) / 10000d;
    public string? Error => current?.Error;
    public int ReusedPhrases => current?.Reused ?? 0;
    public int PhraseCount => current?.Phrases ?? 0;

    public void Update(Project snapshot, RenderOptions options, double positionSeconds)
    {
        double end = snapshot.Time.Seconds(snapshot.End());
        if (!double.IsFinite(end) || end > 600) throw new InvalidDataException("试听时长上限为 10 分钟");
        var revision = new Revision(snapshot, Frame(Math.Max(0, end)));
        var token = revision.Stop.Token;
        lock (changes)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Retire();
            Seek(positionSeconds);
            current = revision;
            _ = Task.Run(() =>
            {
                // Only one producer touches model caches. Superseded revisions
                // can never publish their buffers into a new timeline.
                lock (worker)
                {
                    if (token.IsCancellationRequested) return;
                    try { Produce(revision, options, token); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (Exception e) { revision.Error = e.Message; }
                }
            });
        }
    }

    public void Seek(double seconds) => position = Frame(Math.Clamp(seconds, 0, 600));

    // Never wait on inference, issue I/O or allocate a playback block on the
    // device thread. Starvation returns silence without advancing the transport.
    public bool TryRead(long startFrame, Span<float> stereo)
    {
        if (startFrame is < 0 or > int.MaxValue || (stereo.Length & 1) != 0)
            throw new ArgumentOutOfRangeException(nameof(startFrame));
        stereo.Clear();
        var revision = current;
        if (revision?.Layers is not { } layers || revision.Error != null) return false;
        position = (int)startFrame;
        foreach (var layer in layers)
            if (!layer.Add((int)startFrame, stereo))
            {
                stereo.Clear();
                return false;
            }
        if (metronome) MetronomeClick.Add(revision.Song.Time, (int)startFrame, stereo);
        if (revision == current) return true;
        stereo.Clear();
        return false;
    }

    private void Produce(Revision revision, RenderOptions options, CancellationToken cancel)
    {
        var plan = resources.Plan(revision.Song, options, cancel);
        if (plan.Rate != SampleRate) throw new InvalidDataException("实时试听需要 48 kHz 声库");
        var layers = new List<LiveLayer>();
        foreach (var track in plan.Tracks)
        {
            if (track.Instrumental?.Clip is not { } clip) continue;
            cancel.ThrowIfCancellationRequested();
            var (rate, channels, data) = resources.Audio(clip.Path);
            layers.Add(new(new LiveBuffer(data, true), rate, channels, track.Mixer, clip.OnsetSeconds,
                0, clip.OnsetSeconds + clip.DurationSeconds));
        }
        var pending = new Dictionary<string, Work>();
        long total = 0;
        revision.Phrases = plan.Parts.Count;
        foreach (var part in plan.Parts)
        {
            cancel.ThrowIfCancellationRequested();
            var job = part.Job;
            string key = AudioCache.Key(part);
            var buffer = cache.Get(key);
            if (buffer != null) revision.Reused++;
            else
            {
                if (!pending.TryGetValue(key, out var task))
                {
                    task = new Work(key, job);
                    pending.Add(key, task);
                    total += job.SampleCount;
                    if (total > 128 * 1024 * 1024) throw new InvalidDataException("本次合成的音轨总时长过长，请分段试听");
                }
                buffer = task.Audio;
            }
            var layer = new LiveLayer(buffer, SampleRate, 1, part.Mixer, job.Start, job.Begin, job.Limit);
            layers.Add(layer);
            if (pending.TryGetValue(key, out var work)) work.Instances.Add(layer);
        }
        revision.Frames = layers.Count == 0 ? 0 : Math.Max(0, layers.Max(l => l.End));
        revision.Layers = layers.ToArray();

        long produced = 0;
        try
        {
            while (pending.Count != 0)
            {
                cancel.ThrowIfCancellationRequested();
                int cursor = position;
                var item = pending.Values.MinBy(w => w.Priority(cursor))!;
                int written = item.Advance(cancel);
                if (written == 0)
                {
                    cache.Commit(item.Key, item.Audio);
                    item.Dispose();
                    pending.Remove(item.Key);
                }
                produced += written;
                revision.Percent = (int)Math.Min(9999, produced * 10000 / total);
            }
            revision.Percent = 10000;
        }
        finally
        {
            foreach (var work in pending.Values) work.Dispose();
        }
    }

    private sealed class Work(string key, PhraseJob job) : IDisposable
    {
        private IEnumerator<float[]>? blocks;
        public string Key => key;
        public readonly LiveBuffer Audio = new(new float[job.SampleCount]);
        public readonly List<LiveLayer> Instances = [];
        public int Advance(CancellationToken token)
        {
            blocks ??= job.Stream(token).GetEnumerator();
            if (!blocks.MoveNext()) return 0;
            Audio.Append(blocks.Current);
            return blocks.Current.Length;
        }

        public long Priority(int cursor)
        {
            int available = Audio.Available;
            if (available == Audio.Data.Length) return long.MinValue;
            long best = long.MaxValue;
            foreach (var layer in Instances)
            {
                int next = Math.Max(layer.Begin, layer.Offset + available);
                long priority = layer.End <= cursor || next >= layer.End
                    ? (long)int.MaxValue + next : (long)next - cursor;
                best = Math.Min(best, priority);
            }
            return best;
        }

        public void Dispose() => blocks?.Dispose();
    }

    private void Retire()
    {
        if (current is not { } revision) return;
        current = null;
        revision.Stop.Cancel();
        revision.Stop.Dispose();
    }

    public void Dispose()
    {
        lock (changes)
        {
            disposed = true;
            Retire();
        }
    }
}
