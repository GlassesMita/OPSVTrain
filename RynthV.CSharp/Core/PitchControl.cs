using System.Globalization;
using System.Text.Json;

namespace RynthV;

// Keep each control as JSON so unrecognized control types and native metadata
// survive editing. Positions inside a drawn curve are relative to its anchor.
internal static class PitchControl
{
    private static string? Kind(JsonElement c) =>
        c.ValueKind == JsonValueKind.Object && c.TryGetProperty("type", out var type)
        && type.ValueKind == JsonValueKind.String ? type.GetString() : null;

    internal static IEnumerable<long> Validate(JsonElement control)
    {
        string? kind = Kind(control);
        if (kind is not ("point" or "curve")) yield break;
        if (!control.TryGetProperty("pos", out var pos) || pos.ValueKind != JsonValueKind.Number
            || !pos.TryGetInt64(out long time) || !control.TryGetProperty("pitch", out var pitch)
            || pitch.ValueKind != JsonValueKind.Number || !double.IsFinite(pitch.GetDouble())
            || !control.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
            || !ulong.TryParse(id.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new InvalidDataException("音高控制点的时间、音高或标识无效。");
        if (kind == "point")
        {
            yield return time;
            yield break;
        }
        if (!control.TryGetProperty("points", out var points) || points.ValueKind != JsonValueKind.Array
            || points.GetArrayLength() < 4 || points.GetArrayLength() % 2 != 0)
            throw new InvalidDataException("手绘音高曲线至少需要两个控制点。");
        var iterator = points.EnumerateArray();
        long? previous = null;
        while (iterator.MoveNext())
        {
            if (iterator.Current.ValueKind != JsonValueKind.Number || !iterator.Current.TryGetInt64(out long delta)
                || delta <= previous || !iterator.MoveNext() || iterator.Current.ValueKind != JsonValueKind.Number
                || !double.IsFinite(pitch.GetDouble() + iterator.Current.GetDouble()))
                throw new InvalidDataException("手绘音高曲线的控制点无效或时间未严格递增。");
            previous = delta;
            yield return checked(time + delta);
        }
    }

    internal static double? Sample(List<JsonElement> controls, long time)
    {
        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var control = controls[i];
            string? kind = Kind(control);
            if (kind is not ("point" or "curve")) continue;
            Int128 local = (Int128)time - control.GetProperty("pos").GetInt64();
            double pitch = control.GetProperty("pitch").GetDouble();
            if (kind == "point")
            {
                if (local == 0) return pitch;
                continue;
            }
            var points = control.GetProperty("points");
            int high = points.GetArrayLength() / 2 - 1;
            if (local < points[0].GetInt64() || local > points[high * 2].GetInt64()) continue;
            int low = 0;
            while (high > low + 1)
            {
                int mid = low + (high - low) / 2;
                if (points[mid * 2].GetInt64() < local) low = mid;
                else high = mid;
            }
            Int128 a = points[low * 2].GetInt64(), b = points[high * 2].GetInt64();
            double fraction = (double)(local - a) / (double)(b - a);
            return pitch + points[low * 2 + 1].GetDouble() * (1 - fraction)
                + points[high * 2 + 1].GetDouble() * fraction;
        }
        return null;
    }
}
