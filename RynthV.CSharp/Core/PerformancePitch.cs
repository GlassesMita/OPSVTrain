using OpenSV;
using static OpenSV.Guard;

namespace RynthV;

internal sealed partial class Performance
{
    private int Frame(double time, int count) =>
        (int)Math.Clamp(Math.Ceiling((time - start) / 0.005 - 1e-8), 0, count);

    public float[]? Vibrato(float[]? envelope, int frames)
    {
        Require(envelope == null || envelope.Length == frames, "颤音包络长度不匹配");
        for (int i = first; i < end; i++)
        {
            var note = notes[i];
            double level = note.Performance.Vibrato;
            if (level == 1) continue;
            envelope ??= Enumerable.Repeat(1f, frames).ToArray();
            int stop = Frame(note.End, frames);
            for (int f = Frame(note.Start, frames); f < stop; f++)
                envelope[f] = Math.Clamp((float)(envelope[f] * level), 0, 2);
        }
        return envelope;
    }

    public void ShapePitch(float[] pitch, float[] steps)
    {
        Require(steps.Length == pitch.Length, "音高与乐谱长度不匹配");
        float[]? noise = null;
        for (int i = first; i < end; i++)
        {
            var note = notes[i];
            var p = note.Performance;
            bool retake = note.Seeds.Pitch != 0;
            if (!retake && p.ExpressionX == 0 && p.ExpressionY == 0 && p.Mode == "singing" &&
                p.RTone == null && p.RIntonation == null) continue;
            if (retake) noise ??= PitchNoise(pitch.Length);
            int begin = Frame(note.Start, pitch.Length);
            int stop = Frame(note.End, pitch.Length);
            var expression = Blend(p.ExpressionX, p.ExpressionY);

            // OpenSV has a score contour rather than the native DDS F0 sampler.
            // Apply the editor controls to that contour in cents. The two
            // absolute pitch controls retain their offset and slope roles.
            double strength = expression.Amount / Center.Amount;
            double rise = 20 * (expression.C - Center.C);
            double arch = 20 * (expression.B - Center.B);
            double offset = (p.RTone ?? 0) * 100;
            double slope = (p.RIntonation ?? 0) * 100;
            for (int f = begin; f < stop; f++)
            {
                double phase = (f - begin + 0.5) / (stop - begin);
                double motion = offset + (slope + rise) * (2 * phase - 1) + arch * Math.Sin(phase * Math.PI);
                if (retake) motion += 18 * Math.Tanh(Smoothed(noise!, f, begin, stop)) * strength;
                double depth = p.Mode == "rap" ? strength * 0.35 : strength;
                double deviation = Math.Clamp(pitch[f] - steps[f], -0.04, 0.04);
                double edge = 1 / ((1 + Math.Exp(begin - f)) * (1 + Math.Exp(f - stop)));
                pitch[f] += (float)(edge * (deviation * (depth - 1) + motion * Math.Log(2) / 1200));
            }
        }
    }

    private float[] PitchNoise(int frames)
    {
        // Native SV1 resets the MT engine on both the phone and the note
        // clocks, including adjacent notes that happen to have equal seeds.
        var noteEvents = new uint?[frames + 1];
        for (int i = first; i < end; i++)
        {
            noteEvents[Frame(notes[i].Start, frames)] = notes[i].Seeds.Pitch;
            noteEvents[Frame(notes[i].End, frames)] = 0;
        }
        var values = new float[frames];
        var normal = new Gaussian(123);
        int frame = 0;
        uint noteSeed = 0;
        for (int i = 0; i < phones.Length; i++)
        {
            var phone = phones[i];
            string previous = i == 0 ? "" : phones[i - 1].Symbol;
            string next = i + 1 == phones.Length ? "" : phones[i + 1].Symbol;
            uint context = RetakeSeeds.Context($"magic{previous}_{phone.Symbol}_{next}_0");
            for (int j = 0; j < phone.Frames; j++, frame++)
            {
                if (noteEvents[frame] is uint seed) noteSeed = seed;
                if (j == 0 || noteEvents[frame].HasValue) normal.Reseed(context ^ noteSeed);
                values[frame] = normal.Sample();
            }
        }
        return values;
    }

    // Low-pass the noise over 85 ms without mixing neighbouring notes.
    private static double Smoothed(float[] noise, int frame, int begin, int stop)
    {
        double sum = 0, energy = 0;
        for (int i = Math.Max(begin, frame - 8); i < Math.Min(stop, frame + 9); i++)
        {
            int weight = 9 - Math.Abs(frame - i);
            sum += noise[i] * weight;
            energy += weight * weight;
        }
        return sum / Math.Sqrt(energy);
    }

    private static readonly (double Amount, double B, double C) Center = Blend(0, 0);

    // RynthV's nine expression anchors, starting with center, right and upper right.
    private static (double Amount, double B, double C) Blend(double x, double y)
    {
        ReadOnlySpan<(double X, double Y, double Amount, double B, double C)> points =
        [
            (0, 0, .5, .5, .5), (1, 0, .5, 0, 1), (.8, .8, .5, .5, 1),
            (0, 1, .5, 1, 1), (-.8, .8, .5, 1, 0), (-1, 0, .3, 1, 0),
            (-.8, -.8, .2, .5, 0), (0, -1, .3, 0, 0), (.8, -.8, .5, 0, 0)
        ];
        double total = 0, amount = 0, b = 0, c = 0;
        foreach (var point in points)
        {
            double weight = Math.Exp(-4 * double.Hypot(x - point.X, y - point.Y));
            amount += point.Amount * weight;
            b += point.B * weight;
            c += point.C * weight;
            total += weight;
        }
        return (amount / total, b / total, c / total);
    }
}
