using System.Diagnostics;
using OpenSV;

namespace RynthV;

public sealed record AudioReport(string Wav, int SampleRate, int Channels, int Frames,
    double StartSeconds, double DurationSeconds, float Peak, double Rms, long RenderMs);

public static class Synth
{
    public static double WaveDuration(string path) => Wave.Check(path).Seconds;

    internal static string VoicePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new InvalidDataException("请选择可直接读取的 OpenSV 声库");
        if (!Directory.Exists(path) || File.Exists(Path.Combine(path, "base_model.dnni"))) return path;
        var files = Directory.EnumerateFiles(path, "*.nofs").Take(2).ToArray();
        return files.Length == 1 ? files[0] : throw new InvalidDataException("请选择单个 .nofs、.svpk 或包含三个 .dnni 的目录");
    }

    private static AudioReport Finish(AudioMix mix, string output, bool pcm16, Stopwatch timer, double start = 0)
    {
        var (peak, rms) = mix.Write(output, pcm16);
        return new(output, mix.Rate, mix.Channels, mix.Frames, start,
            (double)mix.Frames / mix.Rate, peak, rms, timer.ElapsedMilliseconds);
    }

    public static AudioReport Render(Project project, RenderOptions options, string output,
        bool pcm16 = false, CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();
        Guard.RequireNew(output);
        cancellationToken.ThrowIfCancellationRequested();
        var plan = new RenderResources().Plan(project, options, cancellationToken);
        var mix = new AudioMix(plan.Rate, plan.Channels);
        foreach (var track in plan.Tracks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (track.Instrumental?.Clip is { } clip) mix.AddInstrument(clip, track.Mixer, cancellationToken);
        }
        foreach (var part in plan.Parts) part.Job.Render(mix, part.Mixer, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Finish(mix, output, pcm16, timer);
    }

    public static AudioReport RenderScore(string input, RenderOptions options, string output,
        bool pcm16 = false, CancellationToken cancellationToken = default)
    {
        var timer = Stopwatch.StartNew();
        Guard.RequireNew(output);
        var score = ExplicitScore.Load(input);
        var voice = Voice.Load(VoicePath(options.Voice));
        var mix = new AudioMix(voice.Vocoder.SampleRate, 1);
        double origin = Math.Max(score.VisibleBeginSeconds, score.StartSeconds - 0.5);
        var notes = score.Prepare(origin);
        foreach (var part in PhraseRenderer.Prepare(notes, 0.5, 0, score.VisibleEndSeconds - origin,
            null, options, voice, cancellationToken))
            part.Render(mix, new Mixer(), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return Finish(mix, output, pcm16, timer, origin);
    }
}
