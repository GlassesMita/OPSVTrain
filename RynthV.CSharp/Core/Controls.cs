using OpenSV;

namespace RynthV;

internal sealed class Controls(TimeAxis axis, Owner owner)
{
    private Automation? Curve(string key) =>
        owner.Group.Parameters.GetValueOrDefault(key) is { Points.Count: > 0 } value ? value : null;

    private double Scalar(string key) =>
        (owner.Reference.Voice[key] ?? owner.Track.MainRef.Voice[key])?.GetValue<double>() ?? 0;

    public float[]? Vibrato(double start, int frames)
    {
        if (Curve("vibratoEnv") is not { } curve) return null;
        var values = new float[frames];
        for (int i = 0; i < frames; i++)
            values[i] = (float)curve.Sample(checked(axis.Blick(start + i * 0.005) - owner.Reference.BlickOffset), 1);
        return values;
    }

    public VoiceFrame[]? Apply(double start, float[] pitch)
    {
        var delta = Curve("pitchDelta");
        var loudness = Curve("loudness");
        var voicing = Curve("voicing");
        var breath = Curve("breathiness");
        var gender = Curve("gender");
        var tension = Curve("tension");
        double db = Scalar("paramLoudness"), air = Scalar("paramBreathiness");
        double formant = Scalar("paramGender"), strength = Scalar("paramTension");
        double shift = Scalar("transposeCents") + 100 * Scalar("transposeSemitones");
        bool drawn = owner.Group.PitchControls.Count > 0;
        bool active = loudness != null || voicing != null || breath != null || tension != null || gender != null
            || db != 0 || air != 0 || formant != 0 || strength != 0;
        if (!drawn && delta == null && shift == 0 && !active) return null;
        VoiceFrame[]? frames = active ? new VoiceFrame[pitch.Length] : null;
        for (int f = 0; f < pitch.Length; f++)
        {
            long t = checked(axis.Blick(start + f * 0.005) - owner.Reference.BlickOffset);
            if (drawn && owner.Group.PitchAt(t) is { } midi)
                pitch[f] = Score.LogPitch(midi + owner.Reference.PitchOffset);
            pitch[f] += (float)((shift + (delta?.Sample(t) ?? 0)) * Math.Log(2) / 1200);
            if (frames != null)
                frames[f] = VoiceFrame.From(loudness?.Sample(t) ?? db, tension?.Sample(t) ?? strength,
                    breath?.Sample(t) ?? air, voicing?.Sample(t, 1) ?? 1, gender?.Sample(t) ?? formant);
        }
        return frames;
    }
}
