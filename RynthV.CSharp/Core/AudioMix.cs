using System.Runtime.InteropServices;
using OpenSV;

namespace RynthV;

// RynthV publishes each group instance at its own position; mixer settings are
// applied only after inference. Keep float headroom until PCM16 playback.
internal sealed class AudioMix(int rate, int channels)
{
    private float[] data = [];
    private int used;
    public int Frames => used / channels;
    public int Rate => rate;
    public int Channels => channels;

    internal void Append(ReadOnlySpan<float> block)
    {
        if (block.Length % channels != 0) throw new InvalidDataException("混音块长度无效");
        int first = used;
        Extend(checked(Frames + block.Length / channels));
        block.CopyTo(data.AsSpan(first));
    }

    private void Extend(int frames)
    {
        if (frames > 600L * rate) throw new InvalidDataException("混音时长上限为 10 分钟");
        int size = checked(frames * channels);
        if (data.Length < size)
            Array.Resize(ref data, Math.Max(size, Math.Min(data.Length * 2, checked(600 * rate * channels))));
        used = Math.Max(size, used);
    }

    internal static (float Left, float Right) Gains(Mixer mixer, int sourceChannels, int channels)
    {
        double pan = mixer.Pan, gain = Math.Pow(10, mixer.GainDecibel / 20);
        if (pan is < -1 or > 1 || !double.IsFinite(pan) || !double.IsFinite(gain))
            throw new InvalidDataException("无效的增益或声像");
        if (channels == 1) return ((float)gain, 0);
        if (sourceChannels == 1)
        {
            double angle = (pan + 1) * Math.PI / 4;
            return ((float)(gain * Math.Cos(angle)), (float)(gain * Math.Sin(angle)));
        }
        double side = gain * Math.Cos(pan * Math.PI / 2);
        return pan < 0 ? ((float)gain, (float)side) : ((float)side, (float)gain);
    }

    public void AddVoice(float[] samples, double start, double begin, double? end, Mixer mixer,
                         CancellationToken cancel)
    {
        int offset = Frame(start);
        int first = Math.Max(0, Frame(begin));
        int limit = checked(offset + samples.Length);
        if (end.HasValue) limit = Math.Min(limit, Frame(end.Value));
        first = Math.Max(first, offset);
        if (first >= limit) return;
        Extend(limit);
        var (l, r) = Gains(mixer, 1, channels);
        for (int frame = first; frame < limit; frame++)
        {
            if ((frame & 8191) == 0) cancel.ThrowIfCancellationRequested();
            int i = frame - offset;
            float sample = samples[i];
            data[frame * channels] += sample * l;
            if (channels == 2) data[2 * frame + 1] += sample * r;
        }
    }

    public void AddInstrument(AudioClip clip, Mixer mixer, CancellationToken cancel)
    {
        var (srcRate, srcChannels, src) = Wave.ReadAudio(clip.Path);
        int offset = Frame(clip.OnsetSeconds);
        int frames = Math.Min(Frame(clip.DurationSeconds), Frame((double)(src.Length / srcChannels) / srcRate));
        if (offset < 0 || frames < 1) throw new InvalidDataException("无效的伴奏位置或长度");
        Extend(checked(offset + frames));
        var (l, r) = Gains(mixer, srcChannels, channels);
        for (int f = 0; f < frames; f++)
        {
            if ((f & 8191) == 0) cancel.ThrowIfCancellationRequested();
            double position = (double)f * srcRate / rate;
            int i = (int)position * srcChannels;
            int j = Math.Min(i + srcChannels, src.Length - srcChannels);
            float fraction = (float)(position - (int)position);
            float left = float.Lerp(src[i], src[j], fraction);
            float right = srcChannels == 1 ? left : float.Lerp(src[i + 1], src[j + 1], fraction);
            int dest = (offset + f) * channels;
            if (channels == 1) data[dest] += (left + right) * 0.5f * l;
            else
            {
                data[dest] += left * l;
                data[dest + 1] += right * r;
            }
        }
    }

    private int Frame(double seconds) => checked((int)Math.Round(seconds * rate, MidpointRounding.AwayFromZero));

    public (float Peak, double Rms) Write(string path, bool pcm16)
    {
        if (used == 0) throw new InvalidDataException("没有可导出的音频，请检查音符、静音和可见范围");
        float peak = 0;
        double sum = 0;
        foreach (float value in data.AsSpan(0, used))
        {
            if (!float.IsFinite(value)) throw new InvalidDataException("混音产生非有限数值");
            peak = Math.Max(peak, Math.Abs(value));
            sum += value * (double)value;
        }
        if (channels == 1 && !pcm16)
        {
            Array.Resize(ref data, used);
            Wave.Write(path, data, rate);
        }
        else
        {
            using var writer = new BinaryWriter(Guard.CreateFile(path));
            int bytes = pcm16 ? 2 : 4;
            writer.Write("RIFF"u8);
            writer.Write(36 + used * bytes);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)(pcm16 ? 1 : 3));
            writer.Write((short)channels);
            writer.Write(rate);
            writer.Write(rate * channels * bytes);
            writer.Write((short)(channels * bytes));
            writer.Write((short)(bytes * 8));
            writer.Write("data"u8);
            writer.Write(used * bytes);
            if (!pcm16) writer.Write(MemoryMarshal.AsBytes(data.AsSpan(0, used)));
            else
            {
                float factor = 32767 / Math.Max(1, peak);
                foreach (float value in data.AsSpan(0, used))
                    writer.Write((short)MathF.Round(value * factor));
            }
        }
        return (peak, Math.Sqrt(sum / used));
    }
}
