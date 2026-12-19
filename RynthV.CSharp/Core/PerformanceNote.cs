using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using static OpenSV.Guard;

namespace RynthV;

// Explicit scores use snake_case outside this nested, camelCase performance object.
internal sealed record NotePerformance(
    string Mode = "singing",
    [property: JsonPropertyName("expressionX")] double ExpressionX = 0,
    [property: JsonPropertyName("expressionY")] double ExpressionY = 0,
    double Vibrato = 1,
    [property: JsonPropertyName("rTone")] double? RTone = null,
    [property: JsonPropertyName("rIntonation")] double? RIntonation = null)
{
    public static readonly NotePerformance Neutral = new();

    public static NotePerformance From(Note note)
    {
        double? Number(string name)
        {
            if (note.Attributes[name] is not JsonValue value) return null;
            if (value.TryGetValue<double>(out var d)) return (float)d;
            if (value.TryGetValue<float>(out var f)) return f;
            if (value.TryGetValue<int>(out var i)) return i;
            throw new InvalidDataException($"无效的音符属性 {name}");
        }
        var performance = new NotePerformance(note.MusicalType, Number("expValueX") ?? 0,
            Number("expValueY") ?? 0, Number("dF0VbrMod") ?? 1, Number("rTone"), Number("rIntonation"));
        performance.Validate();
        return performance;
    }

    public void Validate()
    {
        Require(Mode is "singing" or "rap", "音符模式只能是 singing 或 rap");
        Require(ExpressionX is >= -1 and <= 1 && ExpressionY is >= -1 and <= 1, "演绎坐标超出范围");
        Require(Vibrato is >= 0 and <= 2, "颤音调制超出范围");
        Require(RTone is null or >= -5 and <= 1, "说唱音调超出范围");
        Require(RIntonation is null or >= -0.5 and <= 0.5, "说唱语调超出范围");
    }
}
