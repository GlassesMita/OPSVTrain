using System.Buffers.Binary;
using System.Text;

namespace RynthV;

// Standard MIDI files, formats 0 and 1, metrical clock. Singing tracks retain
// literal note-off times. Controllers never extend a note implicitly.
public static partial class Midi
{
    private const int MaxEvents = 2_000_000;
    private const int MaxNotes = 200_000;
    private const int MaxTracks = 256;
    private const int MaxChannels = 4096;
    private const int MaxVoices = 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static Project Load(string path, out List<string> warnings)
    {
        var file = new Reader(Storage.ReadBounded(path));
        if (!file.Bytes(4).SequenceEqual("MThd"u8)) throw new InvalidDataException("MIDI 缺少文件头。");
        var header = new Reader(file.Chunk());
        int format = header.U16(), count = header.U16(), ppqn = header.U16();
        if (format > 1) throw new InvalidDataException("仅支持格式 0 或 1 的 MIDI。");
        if (count is < 1 or > MaxTracks || format == 0 && count != 1)
            throw new InvalidDataException($"MIDI 音轨数无效或超过 {MaxTracks}。");
        if (ppqn is 0 or >= 0x8000)
            throw new InvalidDataException("MIDI 必须使用正数的每四分音符刻度，不支持 SMPTE 时间码计时。");

        warnings = [];
        var clock = new MidiTime(ppqn);
        var budget = new Budget();
        var project = new Project { Tracks = [] };
        var names = new HashSet<string>();
        int index = 0;
        while (!file.Empty)
        {
            bool trackHeader = file.Bytes(4).SequenceEqual("MTrk"u8);
            var data = file.Chunk();
            if (!trackHeader) continue;
            if (++index > count) throw new InvalidDataException("MIDI 音轨数超过文件头声明的数量。");
            var track = new SourceTrack(index);
            try
            {
                track.Read(new Reader(data), budget, clock);
                track.Append(project, clock, budget, names, warnings);
            }
            catch (InvalidDataException e)
            {
                throw new InvalidDataException($"MIDI 音轨 {index} 无效。{e.Message}", e);
            }
        }
        if (index != count) throw new InvalidDataException("MIDI 音轨数与文件头声明不符。");
        if (project.Tracks.Count == 0) throw new InvalidDataException("MIDI 没有可导入的音符。");
        project.Time = clock.Finish(warnings);
        Storage.Validate(project);
        return project;
    }

    private sealed class Budget
    {
        public int Events;
        public int Notes;
        public int Channels;
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private ReadOnlySpan<byte> remaining = bytes;
        public bool Empty => remaining.IsEmpty;

        public ReadOnlySpan<byte> Bytes(int count)
        {
            if ((uint)count > remaining.Length) throw new InvalidDataException("MIDI 数据不完整。");
            var value = remaining[..count];
            remaining = remaining[count..];
            return value;
        }

        public byte Byte() => Bytes(1)[0];
        public int U16() => BinaryPrimitives.ReadUInt16BigEndian(Bytes(2));
        public ReadOnlySpan<byte> Chunk() => Bytes(BinaryPrimitives.ReadInt32BigEndian(Bytes(4)));

        public byte DataByte()
        {
            byte value = Byte();
            if (value >= 128) throw new InvalidDataException("MIDI 通道事件数据超出范围。");
            return value;
        }

        public int Variable()
        {
            int result = 0;
            for (int i = 0; i < 4; i++)
            {
                byte b = Byte();
                result = result << 7 | b & 127;
                if (b < 128) return result;
            }
            throw new InvalidDataException("MIDI 变长整数超过四字节。");
        }
    }

    private sealed class SpanNote(long start, int pitch, int channel)
    {
        public long Start { get; } = start;
        public int Pitch { get; } = pitch;
        public int Channel { get; } = channel;
        public long? End { get; set; }
    }

    private sealed partial class SourceTrack(int index)
    {
        private readonly List<SpanNote> notes = [];
        private readonly Dictionary<(int Channel, int Pitch), Queue<SpanNote>> active = [];
        private readonly Dictionary<long, Queue<string>> lyrics = [];
        private string name = "";
        private long tick;
        private int port;
        private bool ended, performance, smpte, lossy;
        private int unmatchedOff;

        public void Read(Reader reader, Budget budget, MidiTime clock)
        {
            byte running = 0;
            while (!reader.Empty)
            {
                if (ended) throw new InvalidDataException("结束标记后仍有事件。");
                if (++budget.Events > MaxEvents) throw new InvalidDataException($"MIDI 事件超过 {MaxEvents} 个。");
                tick += reader.Variable();
                byte first = reader.Byte();
                if (first >= 0xf0)
                {
                    running = 0;
                    if (first == 0xff)
                    {
                        byte type = reader.Byte();
                        Meta(type, reader.Bytes(reader.Variable()), clock);
                    }
                    else if (first is 0xf0 or 0xf7) reader.Bytes(reader.Variable());
                    else throw new InvalidDataException("不支持的 MIDI 系统消息。");
                    continue;
                }
                if (first >= 0x80)
                {
                    running = first;
                    first = reader.DataByte();
                }
                if (running == 0) throw new InvalidDataException("MIDI 事件缺少状态字节。");
                int kind = running >> 4;
                int second = kind is 0xc or 0xd ? 0 : reader.DataByte();
                int channel = port * 16 + (running & 15);
                var key = (channel, (int)first);
                if (kind == 9 && second > 0)
                {
                    if (++budget.Notes > MaxNotes) throw new InvalidDataException($"MIDI 音符超过 {MaxNotes} 个。");
                    var note = new SpanNote(tick, first, channel);
                    notes.Add(note);
                    if (!active.TryGetValue(key, out var queue)) active.Add(key, queue = new());
                    queue.Enqueue(note);
                }
                else if (kind is 8 or 9)
                {
                    // Repeated note-ons of equal pitch pair with note-offs in FIFO order.
                    if (active.TryGetValue(key, out var queue) && queue.TryDequeue(out var note))
                        note.End = tick;
                    else unmatchedOff++;
                }
                else if (kind != 0xc) performance = true;
            }
        }

        private void Meta(byte type, ReadOnlySpan<byte> data, MidiTime clock)
        {
            switch (type)
            {
                case 0x03 when name.Length == 0:
                    name = Text(data);
                    break;
                case 0x04 or 0x08:
                    Text(data); // Instrument names are not singing parameters.
                    break;
                case 0x05:
                    string lyric = Text(data).TrimStart('/', '\\').Trim();
                    if (lyric.Length == 0) break;
                    if (!lyrics.TryGetValue(tick, out var queue)) lyrics.Add(tick, queue = new());
                    queue.Enqueue(lyric);
                    break;
                case 0x21 when data.Length == 1 && data[0] < 128:
                    port = data[0];
                    break;
                case 0x2f when data.Length == 0:
                    ended = true;
                    break;
                case 0x51 when data.Length == 3:
                    clock.Tempo(tick, data[0] << 16 | data[1] << 8 | data[2]);
                    break;
                case 0x58 when data.Length == 4:
                    clock.Meter(tick, data[0], data[1]);
                    break;
                case 0x30:
                    smpte = true;
                    break;
                case 0x21 or 0x2f or 0x51 or 0x58:
                    throw new InvalidDataException("端口、结束、曲速或拍号事件格式无效。");
            }
        }

        private string Text(ReadOnlySpan<byte> data)
        {
            if (data.Length > 4096) throw new InvalidDataException("名称或歌词单项长度超过 4096 字节。");
            string text;
            try { text = Utf8.GetString(data); }
            catch (DecoderFallbackException)
            {
                lossy = true;
                text = Encoding.UTF8.GetString(data);
            }
            return text.Trim('\0', '\uFEFF').Trim();
        }
    }
}
