namespace RynthV.Desktop;

internal readonly record struct PlaybackState(double Position, bool Playing, bool Buffering, string? Error = null);

/// <summary>
/// A single audio thread owns the device. The dispatcher publishes seeks,
/// source revisions and transport controls without touching native buffers.
/// </summary>
internal sealed class PreviewPlayer : IDisposable
{
    internal readonly record struct Loop(long Start, long End);
    private readonly record struct Request(int Version, long Frame, bool Play, Loop? Range);
    private readonly object gate = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly LiveSession session;
    private readonly Thread worker;
    private readonly float[] mix = new float[WaveDevice.BlockFrames * 2];
    private const int Rate = LiveSession.SampleRate;
    private Request request;
    private PlaybackState state;
    private int? nextKey;
    private volatile bool closing;

    public PreviewPlayer(LiveSession session)
    {
        this.session = session;
        worker = new Thread(Pump)
        {
            IsBackground = true, Name = "RynthV audio", Priority = ThreadPriority.AboveNormal
        };
        worker.Start();
    }

    public PlaybackState State { get { lock (gate) return state; } }

    // Use the same conversion as LiveSession so round-tripping a completed
    // packet's frame number through seconds cannot gain a sample on resume.
    public static long Frame(double seconds) =>
        long.CreateSaturating(Math.Round(Math.Max(0, seconds) * Rate, MidpointRounding.AwayFromZero));

    public void Set(double position, bool play, Loop? range = null)
    {
        long frame = Frame(position);
        if (play && range is { } loop && (frame < loop.Start || frame >= loop.End))
            frame = loop.Start;
        lock (gate)
        {
            request = new(request.Version + 1, frame, play, range);
            state = new(frame / (double)Rate, play, play);
            nextKey = null;
        }
        wake.Set();
    }

    public void Audition(int midi)
    {
        lock (gate)
        {
            nextKey = midi;
            state = state with { Error = null };
        }
        wake.Set();
    }

    private void Pump()
    {
        WaveDevice? device = null;
        long cursor = 0, heard = 0;
        int revision = -1;
        var tone = new PianoTone();
        try
        {
            while (!closing)
            {
                Request current;
                int? key;
                lock (gate)
                {
                    current = request;
                    key = nextKey;
                    nextKey = null;
                }
                try
                {
                    if (current.Version != revision)
                    {
                        device?.Flush();
                        revision = current.Version;
                        heard = cursor = current.Frame;
                        tone.Clear();
                    }
                    if (key.HasValue) tone.Strike(key.Value);
                    while (device != null && device.Reclaim(out long position))
                        heard = position;

                    bool waiting = false, ended = false;
                    while ((current.Play || tone.Active) && device?.Full != true && !closing)
                    {
                        Array.Clear(mix);
                        int frames = current.Play ? Read(current.Range, ref cursor, out waiting, out ended) : 0;
                        if (frames == 0 && !tone.Active) break;
                        tone.Mix(mix);
                        device ??= new WaveDevice(wake);
                        lock (gate)
                            if (current.Version != request.Version) break;
                        device.Write(mix, cursor);
                    }

                    int queued = device?.Queued ?? 0;
                    lock (gate)
                    {
                        if (current.Version != request.Version) continue;
                        if (ended && queued == 0)
                            request = request with { Play = false };
                        if (current.Play)
                            state = new(heard / (double)Rate, request.Play, waiting && queued == 0);
                    }
                    // A missing project block freezes its clock; no silence is
                    // queued ahead of it. Audition can still wake the device.
                    if (!closing) wake.WaitOne(queued > 0 ? 35 : waiting ? 10 : Timeout.Infinite);
                }
                catch (Exception error)
                {
                    device?.Dispose();
                    device = null;
                    tone.Clear();
                    lock (gate)
                    {
                        if (current.Version != request.Version) continue;
                        request = request with { Play = false };
                        state = new(heard / (double)Rate, false, false, error.Message);
                    }
                }
            }
        }
        finally { device?.Dispose(); }
    }

    // Fill across half-open loop boundaries even if the loop is shorter
    // than a native packet. Never skip over unavailable PCM.
    private int Read(Loop? loop, ref long cursor, out bool waiting, out bool ended)
    {
        waiting = ended = false;
        int used = 0;
        while (used < WaveDevice.BlockFrames)
        {
            long end = Frame(session.DurationSeconds);
            if (loop is { } range)
            {
                end = Math.Min(end, range.End);
                if (cursor < range.Start || cursor >= end) cursor = range.Start;
            }
            if (cursor >= end)
            {
                // An early duration estimate may grow as phrases complete.
                waiting = session.Progress < 1;
                ended = !waiting;
                break;
            }
            int count = (int)Math.Min(end - cursor, WaveDevice.BlockFrames - used);
            if (!session.TryRead(cursor, mix.AsSpan(used * 2, count * 2)))
            {
                mix.AsSpan(used * 2).Clear();
                waiting = true;
                break;
            }
            cursor += count;
            used += count;
            if (loop.HasValue && cursor == end) cursor = loop.Value.Start;
        }
        return used;
    }

    public void Dispose()
    {
        closing = true;
        wake.Set();
        worker.Join();
        wake.Dispose();
    }

    // Four overlapping, naturally decaying key strikes. Audition is mixed
    // into the output even while the project is paused or buffering.
    private sealed class PianoTone
    {
        private const int Length = Rate / 3;
        private readonly double[] angles = new double[4];
        private readonly int[] ages = [Length, Length, Length, Length];
        private int next;

        public bool Active => ages[0] < Length || ages[1] < Length || ages[2] < Length || ages[3] < Length;
        public void Clear() => Array.Fill(ages, Length);

        public void Strike(int note)
        {
            angles[next] = Math.Tau * 440 * Math.Pow(2, (note - 69) / 12.0) / Rate;
            ages[next] = 0;
            next = (next + 1) % ages.Length;
        }

        public void Mix(Span<float> stereo)
        {
            for (int voice = 0; voice < ages.Length; voice++)
            for (int i = 0; i < stereo.Length && ages[voice] < Length; i += 2)
            {
                int age = ages[voice]++;
                double phase = angles[voice] * age;
                double value = Math.Sin(phase) + 0.18 * Math.Sin(2 * phase) + 0.08 * Math.Sin(3 * phase);
                double level = Math.Min(1, age / 120.0) * Math.Exp(-10.0 * age / Rate) * Math.Min(1, (Length - age) / 800.0);
                float sample = (float)(0.17 * value * level);
                stereo[i] += sample;
                stereo[i + 1] += sample;
            }
        }
    }
}
