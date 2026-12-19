namespace RynthV;

public static partial class Midi
{
    private sealed class MidiTime(int ppqn)
    {
        private readonly SortedDictionary<long, int> tempos = [];
        private readonly SortedDictionary<long, (int Numerator, int Power)> meters = [];
        private int tempoConflicts, meterConflicts, skippedMeters;

        public long Scale(long tick)
        {
            Int128 scaled = ((Int128)tick * TimeAxis.Quarter + ppqn / 2) / ppqn;
            if (scaled > long.MaxValue) throw new InvalidDataException("MIDI 时间超出可用范围。");
            return (long)scaled;
        }

        public void Tempo(long tick, int micros)
        {
            if (micros <= 0) throw new InvalidDataException($"第 {tick} 刻的曲速无效。");
            if (tempos.TryGetValue(tick, out int previous) && previous != micros) tempoConflicts++;
            tempos[tick] = micros;
        }

        public void Meter(long tick, int numerator, int power)
        {
            if (numerator is < 1 or > 64 || power > 6)
            {
                skippedMeters++;
                return;
            }
            if (meters.TryGetValue(tick, out var previous) && previous != (numerator, power)) meterConflicts++;
            meters[tick] = (numerator, power);
        }

        public TimeAxis Finish(List<string> warnings)
        {
            tempos.TryAdd(0, 500_000);
            meters.TryAdd(0, (4, 2));
            var axis = new TimeAxis { Meter = [], Tempo = [] };
            int previousMicros = 0;
            foreach (var (tick, micros) in tempos)
            {
                long position = Scale(tick);
                if (previousMicros != micros)
                    axis.Tempo.Add(new Tempo { Position = position, Bpm = 60_000_000.0 / micros });
                previousMicros = micros;
            }

            int index = 0;
            long previousTick = 0;
            foreach (var (tick, meter) in meters)
            {
                int denominator = 1 << meter.Power;
                if (axis.Meter.Count > 0)
                {
                    var previous = axis.Meter[^1];
                    if (previous.Numerator == meter.Numerator && previous.Denominator == denominator) continue;
                    // Decide whether this is a bar boundary on the MIDI clock,
                    // before scaling the event to an integral SVP position.
                    long elapsed = (tick - previousTick) * previous.Denominator;
                    long bar = ppqn * 4 * previous.Numerator;
                    if (elapsed % bar != 0 || elapsed / bar > int.MaxValue - index
                        || ((Int128)tick * TimeAxis.Quarter + ppqn / 2) / ppqn > long.MaxValue)
                    {
                        skippedMeters++;
                        continue;
                    }
                    index += (int)(elapsed / bar);
                }
                axis.Meter.Add(new Meter { Index = index, Numerator = meter.Numerator, Denominator = denominator });
                previousTick = tick;
            }
            if (tempoConflicts > 0) warnings.Add($"有 {tempoConflicts} 处同位置曲速冲突，使用最后读取的曲速。");
            if (meterConflicts > 0) warnings.Add($"有 {meterConflicts} 处同位置拍号冲突，使用最后读取的拍号。");
            if (skippedMeters > 0) warnings.Add($"跳过 {skippedMeters} 个不受支持、越界或在小节中途发生的拍号变化。");
            return axis;
        }
    }
}
