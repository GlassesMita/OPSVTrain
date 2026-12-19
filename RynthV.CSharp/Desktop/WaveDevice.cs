using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace RynthV.Desktop;

/// <summary>
/// Single-threaded waveOut sink. The driver signals an event, never a managed
/// callback. Each header and its PCM storage stay fixed until unprepared.
/// </summary>
internal sealed class WaveDevice : IDisposable
{
    private const int Capacity = 4;
    public const int BlockFrames = LiveSession.SampleRate / 100;
    private const int BytesPerFrame = 4; // stereo PCM16
    private const uint WaveMapper = uint.MaxValue, CallbackEvent = 0x50000, Done = 1;
    private static readonly int HeaderSize = Marshal.SizeOf<Header>();
    private static readonly int FlagOffset = (int)Marshal.OffsetOf<Header>(nameof(Header.Flags));

    private readonly nint[] headers = new nint[Capacity];
    private readonly long[] positions = new long[Capacity];
    private readonly short[] pcm = new short[BlockFrames * 2];
    private nint device;
    private int head;
    private long lastCompletion;

    public int Queued { get; private set; }
    public bool Full => Queued == Capacity;

    public WaveDevice(AutoResetEvent wake)
    {
        var format = new WaveFormat
        {
            Format = 1, Channels = 2, Bits = 16, Rate = LiveSession.SampleRate,
            Alignment = BytesPerFrame, BytesPerSecond = LiveSession.SampleRate * BytesPerFrame
        };
        Check(waveOutOpen(out device, WaveMapper, in format, wake.SafeWaitHandle, 0, CallbackEvent));
        try
        {
            for (int i = 0; i < Capacity; i++)
            {
                nint ptr = Marshal.AllocHGlobal(HeaderSize + BlockFrames * BytesPerFrame);
                try
                {
                    var header = new Header { Data = ptr + HeaderSize, Length = BlockFrames * BytesPerFrame };
                    Marshal.StructureToPtr(header, ptr, false);
                    Check(waveOutPrepareHeader(device, ptr, HeaderSize));
                    headers[i] = ptr;
                }
                catch { Marshal.FreeHGlobal(ptr); throw; }
            }
        }
        catch { Dispose(); throw; }
    }

    public void Write(ReadOnlySpan<float> samples, long position)
    {
        if (Full || samples.Length != pcm.Length) throw new InvalidOperationException("无效的播放缓冲区。");
        for (int i = 0; i < samples.Length; i++)
        {
            float sample = float.IsFinite(samples[i]) ? Math.Clamp(samples[i], -1, 1) : 0;
            pcm[i] = (short)MathF.Round(sample * 32767);
        }
        int index = (head + Queued) % Capacity;
        nint header = headers[index];
        Marshal.Copy(pcm, 0, header + HeaderSize, pcm.Length);
        Check(waveOutWrite(device, header, HeaderSize));
        positions[index] = position;
        if (Queued++ == 0) lastCompletion = Environment.TickCount64;
    }

    // Only completed buffers advance the displayed clock. A seek discards
    // all submitted, unplayed buffers and their corresponding time stamps.
    public bool Reclaim(out long position)
    {
        position = 0;
        if (Queued == 0) return false;
        if ((Marshal.ReadInt32(headers[head], FlagOffset) & Done) == 0)
        {
            if (Environment.TickCount64 - lastCompletion > 3000)
                throw new InvalidOperationException("音频设备无响应，请检查输出设备后重新播放。");
            return false;
        }
        lastCompletion = Environment.TickCount64;
        position = positions[head];
        head = (head + 1) % Capacity;
        Queued--;
        return true;
    }

    public void Flush()
    {
        if (Queued == 0) return;
        Check(waveOutReset(device));
        head = Queued = 0;
    }

    public void Dispose()
    {
        if (device == 0) return;
        waveOutReset(device);
        foreach (nint header in headers)
        {
            // A driver that still owns a header must never see freed storage.
            if (header != 0 && waveOutUnprepareHeader(device, header, HeaderSize) == 0)
                Marshal.FreeHGlobal(header);
        }
        waveOutClose(device);
        device = 0;
    }

    private static void Check(uint result)
    {
        if (result == 0) return;
        var detail = new StringBuilder(256);
        waveOutGetErrorTextW(result, detail, detail.Capacity);
        throw new InvalidOperationException($"音频输出错误 ({result})  {detail}");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Format, Channels;
        public uint Rate, BytesPerSecond;
        public ushort Alignment, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Length, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next;
        public nuint Reserved;
    }

    [DllImport("winmm.dll")]
    private static extern uint waveOutOpen(out nint handle, uint id, in WaveFormat format,
        SafeWaitHandle callback, nint instance, uint flags);
    [DllImport("winmm.dll")]
    private static extern uint waveOutPrepareHeader(nint handle, nint header, int size);
    [DllImport("winmm.dll")]
    private static extern uint waveOutWrite(nint handle, nint header, int size);
    [DllImport("winmm.dll")]
    private static extern uint waveOutReset(nint handle);
    [DllImport("winmm.dll")]
    private static extern uint waveOutUnprepareHeader(nint handle, nint header, int size);
    [DllImport("winmm.dll")]
    private static extern uint waveOutClose(nint handle);
    [DllImport("winmm.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint waveOutGetErrorTextW(uint error, StringBuilder text, int length);
}
