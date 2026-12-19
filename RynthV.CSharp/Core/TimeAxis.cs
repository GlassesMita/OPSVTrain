using System.Text.Json.Serialization;

namespace RynthV;

public sealed class Tempo : SvpObject
{
    [JsonRequired] public long Position { get; set; }
    [JsonRequired] public double Bpm { get; set; } = 120;
}

public sealed class Meter : SvpObject
{
    [JsonRequired] public int Index { get; set; }
    private int? numerator, denominator, numAlias, denAlias;
    public int Numerator { get => numerator ?? numAlias ?? 4; set => numerator = value; }
    public int Denominator { get => denominator ?? denAlias ?? 4; set => denominator = value; }
    [JsonInclude, JsonPropertyName("num")]
    internal int? Num { get => numAlias.HasValue ? Numerator : null; set => numAlias = value; }
    [JsonInclude, JsonPropertyName("den")]
    internal int? Den { get => denAlias.HasValue ? Denominator : null; set => denAlias = value; }
    [JsonIgnore] public long BarLength => TimeAxis.Quarter * 4 / Denominator * Numerator;
}

public sealed class TimeAxis : SvpObject
{
    public const long Quarter = 705_600_000;
    public List<Meter> Meter { get; set; } = [new()];
    [JsonRequired] public List<Tempo> Tempo { get; set; } = [new()];
    public double StartTimeSeconds { get; set; }

    public double BpmAt(long position) => Tempo.FindLast(t => t.Position <= position)?.Bpm ?? 120;
    public Meter MeterAt(int index) => Meter.FindLast(m => m.Index <= index) ?? Meter[0];

    public double Seconds(long blick)
    {
        double seconds = StartTimeSeconds;
        for (int i = 0; i < Tempo.Count && Tempo[i].Position < blick; i++)
        {
            long end = i + 1 < Tempo.Count ? Math.Min(blick, Tempo[i + 1].Position) : blick;
            seconds += (end - Tempo[i].Position) / (double)Quarter * 60 / Tempo[i].Bpm;
        }
        return seconds;
    }

    public long Blick(double seconds)
    {
        double remaining = Math.Max(0, seconds - StartTimeSeconds);
        for (int i = 0; i < Tempo.Count; i++)
        {
            var t = Tempo[i];
            if (i + 1 < Tempo.Count)
            {
                double duration = (Tempo[i + 1].Position - t.Position) / (double)Quarter * 60 / t.Bpm;
                if (remaining >= duration)
                {
                    remaining -= duration;
                    continue;
                }
            }
            // The editor truncates fractional blicks when converting from seconds.
            double delta = remaining * t.Bpm / 60 * Quarter;
            return delta >= long.MaxValue - t.Position ? long.MaxValue : checked(t.Position + (long)delta);
        }
        return 0;
    }

    public long BarPosition(int index)
    {
        Int128 start = 0;
        for (int i = 0; i < Meter.Count && Meter[i].Index < index; i++)
        {
            int end = i + 1 < Meter.Count ? Math.Min(Meter[i + 1].Index, index) : index;
            start += (Int128)(end - Meter[i].Index) * Meter[i].BarLength;
        }
        return long.CreateSaturating(start);
    }

    public (int Index, long Start) BarAt(long position)
    {
        position = Math.Max(0, position);
        long start = 0;
        for (int i = 0; i < Meter.Count; i++)
        {
            var m = Meter[i];
            long bars = Math.Min((position - start) / m.BarLength, int.MaxValue - m.Index);
            if (i + 1 == Meter.Count || m.Index + bars < Meter[i + 1].Index)
                return (m.Index + (int)bars, start + bars * m.BarLength);
            start += (Meter[i + 1].Index - m.Index) * m.BarLength;
        }
        throw new InvalidDataException("时间轴缺少拍号。");
    }
}
