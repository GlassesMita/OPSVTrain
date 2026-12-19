namespace RynthV;

internal static class MetronomeClick
{
    private static readonly float[] Strong = Click(1850, 0.24);
    private static readonly float[] Weak = Click(1250, 0.16);

    private static float[] Click(double frequency, double gain)
    {
        var samples = new float[LiveSession.SampleRate / 25];
        for (int i = 0; i < samples.Length; i++)
        {
            double seconds = (double)i / LiveSession.SampleRate;
            double phase = Math.Tau * frequency * seconds;
            double tail = 1 - (double)i / samples.Length;
            double envelope = Math.Min(1, seconds / 0.0005) * Math.Exp(-seconds * 110) * tail * tail;
            samples[i] = (float)((0.8 * Math.Sin(phase) + 0.2 * Math.Sin(2 * phase)) * envelope * gain);
        }
        return samples;
    }

    public static void Add(TimeAxis time, int first, Span<float> stereo)
    {
        int last = first + stereo.Length / 2;
        for (int frame = first; frame < last;)
        {
            long tick = time.Blick((frame + 0.5) / LiveSession.SampleRate);
            var (bar, start) = time.BarAt(tick);
            long step = TimeAxis.Quarter * 4 / time.MeterAt(bar).Denominator;
            long index = (tick - start) / step;
            long beat = start + index * step;
            int onset = LiveSession.Frame(time.Seconds(beat));
            int next = LiveSession.Frame(time.Seconds(beat + step));
            var click = index == 0 ? Strong : Weak;
            int stop = Math.Min(last, Math.Min(next, onset + click.Length));
            for (int i = Math.Max(onset, frame); i < stop; i++)
            {
                stereo[2 * (i - first)] += click[i - onset];
                stereo[2 * (i - first) + 1] += click[i - onset];
            }
            frame = Math.Max(next, frame + 1);
        }
    }
}
