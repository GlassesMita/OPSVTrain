using System.Text.Json;
using System.Text.Json.Serialization;

namespace RynthV;

public sealed class Automation : SvpObject
{
    [JsonRequired] public string Mode { get; set; } = "cubic";
    [JsonRequired, JsonConverter(typeof(PointListConverter))]
    public List<(long Time, double Value)> Points { get; set; } = [];

    internal static Dictionary<string, Automation> Defaults() => new[]
    {
        "pitchDelta", "vibratoEnv", "loudness", "tension", "breathiness",
        "voicing", "gender", "toneShift", "mouthOpening"
    }.ToDictionary(key => key, _ => new Automation());

    internal void Validate()
    {
        if (Mode is not ("linear" or "cubic" or "cosine"))
            throw new InvalidDataException($"未知参数插值模式 {Mode}。");
        for (int i = 0; i < Points.Count; i++)
        {
            if (!float.IsFinite((float)Points[i].Value) || (i > 0 && Points[i].Time <= Points[i - 1].Time))
                throw new InvalidDataException("参数值必须有限，控制点时间必须严格递增。");
        }
    }

    private int LowerBound(long time)
    {
        int low = 0, high = Points.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (Points[mid].Time < time) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    public void Insert(long time, double value)
    {
        if (!float.IsFinite((float)value)) throw new ArgumentOutOfRangeException(nameof(value));
        int i = LowerBound(time);
        if (i < Points.Count && Points[i].Time == time) Points[i] = (time, (float)value);
        else Points.Insert(i, (time, (float)value));
    }

    public void ReplaceRange(long start, long end, IEnumerable<(long Time, double Value)> points)
    {
        var replacement = points.ToList();
        if (start > end || replacement.Any(p => p.Time < start || p.Time > end))
            throw new ArgumentOutOfRangeException(nameof(start));
        new Automation { Points = replacement }.Validate();
        int first = LowerBound(start);
        int last = end == long.MaxValue ? Points.Count : LowerBound(end + 1);
        Points.RemoveRange(first, last - first);
        Points.InsertRange(first, replacement.Select(p => (p.Time, (double)(float)p.Value)));
    }

    public double Sample(long position, double fallback = 0)
    {
        if (Points.Count == 0) return (float)fallback;
        if (position <= Points[0].Time) return (float)Points[0].Value;
        if (position >= Points[^1].Time) return (float)Points[^1].Value;
        int right = LowerBound(position);
        if (Points[right].Time == position) return (float)Points[right].Value;
        int i = right - 1;
        float a = (float)Points[i].Value, b = (float)Points[right].Value;
        float width = (float)((Int128)Points[right].Time - Points[i].Time);
        float t = (float)((Int128)position - Points[i].Time) / width;
        if (Mode == "cosine") t = (float)((1 - Math.Cos(t * Math.PI)) * 0.5);
        float result = Mode == "cubic" && Points.Count >= 3
            ? Cubic(i, a, b, width, t)
            : a * (1 - t) + b * t;
        if (!float.IsFinite(result)) throw new InvalidDataException("参数曲线求值超出有限数范围。");
        return result;
    }

    // RynthV blends the adjacent slopes toward the straight segment for
    // wider intervals. Keep single-precision rounding at the same boundaries.
    private float Cubic(int i, float a, float b, float width, float t)
    {
        Int128 left = Points[i].Time, right = Points[i + 1].Time;
        Int128 before = i == 0 ? left - 1 : Points[i - 1].Time;
        Int128 after = i + 2 == Points.Count ? right + 1 : Points[i + 2].Time;
        float previous = i == 0 ? a : (float)Points[i - 1].Value;
        float next = i + 2 == Points.Count ? b : (float)Points[i + 2].Value;
        float distance = MathF.Max(width / TimeAxis.Quarter - 0.25f, 0);
        float weight = distance <= 4 ? (float)(1.0 / (distance * 10f + 1.0)) : 0;
        double linear = (b - a) / width * (1.0 - weight);
        float tangentA = (float)((b - previous) / (float)(right - before) * width * weight + linear);
        float tangentB = (float)((next - a) / (float)(after - left) * width * weight + linear);
        double squared = t * t, cubed = t * t * t;
        return (float)((cubed - 2 * squared + t) * tangentA + (2 * cubed - 3 * squared + 1) * a
            + (3 * squared - 2 * cubed) * b + (cubed - squared) * tangentB);
    }
}

internal sealed class PointListConverter : JsonConverter<List<(long Time, double Value)>>
{
    public override List<(long, double)> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("参数控制点必须为数组。");
        var points = new List<(long, double)>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt64(out long time)
                || !reader.Read() || reader.TokenType != JsonTokenType.Number || !reader.TryGetDouble(out double value))
                throw new JsonException("参数控制点必须为整数时间和数值对。");
            points.Add((time, value));
        }
        return points;
    }

    public override void Write(Utf8JsonWriter writer, List<(long Time, double Value)> points, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var point in points)
        {
            writer.WriteNumberValue(point.Time);
            writer.WriteNumberValue(point.Value);
        }
        writer.WriteEndArray();
    }
}
