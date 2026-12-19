using OpenSV;

namespace RynthV;

// Based on RynthV's voice_controls/scalars and vocoder/voice_control.
// Apply gain and formant changes to the learned response before overlap-add.
internal readonly record struct VoiceFrame(float Tension, float Primary, float Secondary, float Formant)
{
    internal static VoiceFrame From(double db, double tension, double breath, double voicing, double gender)
    {
        var value = new VoiceFrame(
            (float)-Math.Clamp(tension, -1, 1),
            (float)(Math.Max(0, voicing) * Math.Pow(10, (db - 6 * tension - 5.5 * Math.Max(0, breath)) / 20)),
            (float)Math.Pow(10, (db + 7.5 * breath) / 20),
            (float)Math.Exp(-0.5 * gender));
        if (!float.IsFinite(value.Primary) || !float.IsFinite(value.Secondary)
            || !(value.Formant > 0) || !float.IsFinite(value.Formant))
            throw new InvalidDataException("歌声参数曲线产生了无效数值");
        return value;
    }
}

internal sealed class SpectralControls(int rate, VoiceFrame[] frames)
{
    private float[] frequencies = [], logs = [];
    private readonly float nyquist = rate * 0.5f;

    private static float AdjustedShape(float shape, float amount)
    {
        float initial = Math.Clamp(shape, 0.1f, 3);
        float adjusted = initial + amount * (amount > 0 ? 3 - initial : initial - 0.1f);
        static float Convert(float v) => MathF.Log(v + 0.0749f) * -3.1276f - 6.7906f;
        float original = Convert(initial);
        float delta = Convert(adjusted) - original;
        if (delta > 0) delta = (float)(Math.Tanh(delta / 3.0) * 3);
        return Math.Clamp(MathF.Exp((delta + original + 6.7906f) / -3.1276f) - 0.0749f, 0.1f, 3);
    }

    private float Warped(float hz, float f0, float anchor)
    {
        // The warp holds pitch, 8 kHz and the upper frequencies fixed.
        float coordinate = hz <= f0 || hz >= 8000 ? hz :
            hz <= anchor ? f0 + (hz - f0) * (4000 - f0) / (anchor - f0)
            : 4000 + (hz - anchor) * 4000 / (8000 - anchor);
        float x = coordinate * logs.Length / nyquist;
        if (x <= 0) return logs[0];
        if (x + 1.01f >= logs.Length) return logs[^1];
        return float.Lerp(logs[(int)x], logs[(int)x + 1], x - (int)x);
    }

    private static float NoiseGain(float gain, float ratio, float amount, float hz)
    {
        float ramp = Math.Clamp(ratio >= 1 ? (hz - 500) / 1500 : (hz - 3000) / 4000, 0, 1);
        float weight = (float)((ramp * 0.3 + 0.7 - 1) * amount + 1);
        return gain < 1 ? (float)((1 - weight) * (1 - gain) + (double)gain + 1e-8)
            : (float)Math.Exp(weight * Math.Log(gain + 1e-8));
    }

    public void Apply(int frame, Excitation.Source source, bool noise, Span<Complex32> response)
    {
        var voice = frames[frame];
        if (voice == new VoiceFrame(0, 1, 1, 1)) return;
        int count = response.Length - 1;
        if (frequencies.Length != count)
        {
            frequencies = new float[count];
            logs = new float[count];
            for (int i = 0; i < count; i++) frequencies[i] = i * nyquist / count;
        }
        bool warp = Math.Abs(voice.Formant - 1) > 0.01f;
        float anchor = Math.Clamp(4000 * voice.Formant, 100, 7000);
        float ratio = (float)((voice.Secondary + 1e-8) / (voice.Primary + 1e-8));
        float amount = Math.Min(Math.Abs(MathF.Log2(ratio)), 1);
        float[]? adjustment = null;
        if (!noise && voice.Tension != 0)
        {
            float shape = AdjustedShape(source.Shape, voice.Tension);
            if (Math.Abs(shape - source.Shape) > 0.01f)
                adjustment = VoiceTension.LogRatio(source.F0, source.Shape, shape, nyquist, frequencies);
        }
        if (warp)
            for (int i = 0; i < count; i++)
                logs[i] = MathF.Log(Math.Max(1.17549435e-38f, float.Hypot(response[i].Re, response[i].Im)));
        for (int i = 0; i < count; i++)
        {
            float gain = noise ? NoiseGain(voice.Secondary, ratio, amount, frequencies[i]) : voice.Primary;
            if (warp) gain *= MathF.Exp(Warped(frequencies[i], source.F0, anchor) - logs[i]);
            if (adjustment != null) gain *= MathF.Exp(adjustment[i]);
            var bin = response[i];
            response[i] = new(bin.Re * gain, bin.Im * gain);
        }
        if (!noise) response[count] = new(response[count].Re * voice.Primary, response[count].Im * voice.Primary);
    }
}
