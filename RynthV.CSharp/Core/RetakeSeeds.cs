using System.Text;

namespace RynthV;

internal readonly record struct RetakeSeeds(uint Duration = 0, uint Pitch = 0, uint Timbre = 0)
{
    // Reference takes are an editor extension for the SV1 backend. Keep the
    // component independent so a new pitch take cannot change the timbre seed.
    public static RetakeSeeds Combine(Take note, Take group) => new(
        Mix(note.SeedDuration, group.SeedDuration),
        Mix(note.SeedPitch, group.SeedPitch),
        Mix(note.SeedTimbre, group.SeedTimbre));

    private static uint Mix(uint note, uint group) =>
        group == 0 ? note : note == 0 ? group : Context($"group{group}_{note}");

    // RynthV extends UTF-8 bytes as signed values and formats labels in decimal.
    public static uint Context(FormattableString label)
    {
        const uint initial = 0x811c9dc5, factor = 0x01000193;
        uint value = initial;
        foreach (byte b in Encoding.UTF8.GetBytes(FormattableString.Invariant(label)))
            value = unchecked((value ^ (uint)(sbyte)b) * factor);
        return value == 0 ? unchecked((initial ^ 32u) * factor) : value;
    }
}
