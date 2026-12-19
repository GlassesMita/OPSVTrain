using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace RynthV;

// A producer writes a contiguous prefix. Publishing its length with a release
// barrier makes the samples immutable to the device callback, including on seek.
internal sealed class LiveBuffer(float[] data, bool complete = false)
{
    private int available = complete ? data.Length : 0;
    public int Available => Volatile.Read(ref available);
    public float[] Data => data;

    public void Append(float[] block)
    {
        int offset = available;
        block.CopyTo(data, offset);
        Volatile.Write(ref available, checked(offset + block.Length));
    }
}

internal sealed class LiveLayer
{
    public readonly int Offset, Begin, End;
    public readonly LiveBuffer Buffer;
    private readonly float left, right;
    private readonly int channels, rate;

    public LiveLayer(LiveBuffer buffer, int rate, int channels, Mixer mixer, double start, double begin, double? end)
    {
        Buffer = buffer;
        this.rate = rate;
        this.channels = channels;
        (left, right) = AudioMix.Gains(mixer, channels, 2);
        Offset = LiveSession.Frame(start);
        Begin = Math.Max(Math.Max(0, Offset), LiveSession.Frame(begin));
        int last = checked(Offset + LiveSession.Frame((double)(buffer.Data.Length / channels) / rate));
        End = end.HasValue ? Math.Min(last, LiveSession.Frame(end.Value)) : last;
        if (End > 600 * LiveSession.SampleRate) throw new InvalidDataException("试听时长上限为 10 分钟");
    }

    public bool Add(int start, Span<float> stereo)
    {
        int first = Math.Max(start, Begin), end = Math.Min(End, start + stereo.Length / 2);
        if (first >= end) return true;
        var samples = Buffer.Data;
        if (channels == 1 && rate == LiveSession.SampleRate)
        {
            if (end - Offset > Buffer.Available) return false;
            for (int frame = first; frame < end; frame++)
            {
                float mono = samples[frame - Offset];
                int i = 2 * (frame - start);
                stereo[i] += mono * left;
                stereo[i + 1] += mono * right;
            }
            return true;
        }
        // Instrumental tracks are fully decoded once and resampled at read time.
        for (int frame = first; frame < end; frame++)
        {
            double x = (double)(frame - Offset) * rate / LiveSession.SampleRate;
            int i = (int)x * channels;
            int j = Math.Min(samples.Length - channels, i + channels);
            int dest = 2 * (frame - start);
            float t = (float)(x - (int)x);
            float a = float.Lerp(samples[i], samples[j], t);
            float b = channels == 1 ? a : float.Lerp(samples[i + 1], samples[j + 1], t);
            stereo[dest] += a * left;
            stereo[dest + 1] += b * right;
        }
        return true;
    }
}

internal sealed class AudioCache
{
    private const long Budget = 128L * 1024 * 1024 / sizeof(float);
    private readonly Dictionary<string, (LiveBuffer Audio, long Access)> committed = [];
    private long counter, used;

    // Hash actual neural inputs, not project JSON. Mixer and placement edits
    // can reuse audio, while phone boundaries, curves and retakes invalidate it.
    public static string Key(VoicePart part)
    {
        var job = part.Job;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        writer.Write(part.Bank);
        writer.Write(job.Seed);
        writer.Write(job.Phones.Length);
        foreach (var phone in job.Phones)
        {
            writer.Write(phone.Language);
            writer.Write(phone.Symbol);
            writer.Write(phone.Frames);
        }
        writer.Write(MemoryMarshal.AsBytes(job.Performance.PhoneSeeds));
        writer.Write(job.Pitch.Length);
        writer.Write(MemoryMarshal.AsBytes(job.Pitch.AsSpan()));
        if (job.Controls != null) writer.Write(MemoryMarshal.AsBytes(job.Controls.AsSpan()));
        return Convert.ToHexString(SHA256.HashData(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
    }

    public LiveBuffer? Get(string key)
    {
        if (!committed.TryGetValue(key, out var item)) return null;
        committed[key] = (item.Audio, ++counter);
        return item.Audio;
    }

    public void Commit(string key, LiveBuffer audio)
    {
        if (audio.Available != audio.Data.Length) throw new InvalidDataException("流式合成输出长度与计划不符");
        committed.Add(key, (audio, ++counter));
        used += audio.Data.Length;
        while (used > Budget)
        {
            var victim = committed.MinBy(kv => kv.Value.Access);
            used -= victim.Value.Audio.Data.Length;
            committed.Remove(victim.Key);
        }
    }
}
