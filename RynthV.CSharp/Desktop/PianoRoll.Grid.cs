using System.Windows;
using System.Windows.Media;

namespace RynthV.Desktop;

public sealed partial class PianoRoll
{
    private static readonly string[] PitchNames =
        ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];
    private static readonly int[] WhiteIndices = [0, -1, 1, -1, 2, 3, -1, 4, -1, 5, -1, 6];

    private void DrawGrid(DrawingContext dc, TimeAxis time)
    {
        var view = View;
        dc.DrawRectangle(Panel, null, new Rect(0, 0, view.Right, RulerHeight));
        dc.PushClip(new RectangleGeometry(view));
        for (int pitch = 0; pitch < 128; pitch++)
        {
            double y = Y(pitch);
            if (y > view.Bottom || y + RowHeight < view.Top) continue;
            if (WhiteIndices[pitch % 12] >= 0)
                dc.DrawRectangle(Row, null, new Rect(KeyWidth, y, view.Width, RowHeight));
            double bottom = Math.Floor(y + RowHeight) + 0.5;
            dc.DrawLine(pitch % 12 == 0 ? BarLine : Hairline, new Point(KeyWidth, bottom), new Point(view.Right, bottom));
        }
        long first = Math.Max(0, TimeAt(KeyWidth));
        long last = TimeAt(view.Right);
        if (Grid > 0 && Grid / (double)Quarter * PixelsPerBeat >= 7)
        {
            for (long t = first - first % Grid; t < last; t += Grid)
            {
                double x = Math.Floor(X(t)) + 0.5;
                dc.DrawLine(Hairline, new Point(x, RulerHeight), new Point(x, view.Bottom));
            }
        }
        dc.Pop();
        dc.PushClip(new RectangleGeometry(new Rect(KeyWidth, 0, view.Width, view.Bottom)));
        DrawBars(dc, time, first, last);
        dc.Pop();
        dc.PushClip(new RectangleGeometry(view));
        foreach (var note in backgroundNotes)
        {
            var rect = NoteRect(note);
            if (view.IntersectsWith(rect)) dc.DrawRoundedRectangle(Ghost, null, rect, 3, 3);
        }
        dc.Pop();
        dc.DrawLine(Edge, new Point(0, RulerHeight), new Point(view.Right, RulerHeight));
    }

    private void DrawBars(DrawingContext dc, TimeAxis time, long first, long last)
    {
        var (index, start) = time.BarAt(first);
        double previous = -100;
        while (start <= last)
        {
            var meter = time.MeterAt(index);
            long beat = Quarter * 4 / meter.Denominator;
            if (beat <= 0 || meter.Numerator <= 0) break;
            double x = Math.Floor(X(start)) + 0.5;
            double beatPixels = beat / (double)Quarter * PixelsPerBeat;
            if (x - previous >= 28)
            {
                dc.DrawLine(BarLine, new Point(x, 0), new Point(x, View.Bottom));
                Label(dc, (index + 1).ToString(), Text, x + 6, 10);
                if (meter.Index == index && beatPixels * meter.Numerator >= 90)
                    Label(dc, $"{meter.Numerator}/{meter.Denominator}", Faint, x + 40, 10, 10.5);
                previous = x;
            }
            if (beatPixels >= 10)
            {
                for (int j = 1; j < meter.Numerator && start + beat * j < last; j++)
                {
                    double line = Math.Floor(X(start + beat * j)) + 0.5;
                    if (line >= KeyWidth)
                        dc.DrawLine(BeatLine, new Point(line, 24), new Point(line, View.Bottom));
                }
            }
            if (start > long.MaxValue - meter.BarLength || index == int.MaxValue) break;
            start += meter.BarLength;
            index++;
        }
        double previousTempo = -100;
        foreach (var tempo in time.Tempo)
        {
            if (tempo.Position < first || tempo.Position > last) continue;
            double x = X(tempo.Position);
            if (x - previousTempo < 68) continue;
            Label(dc, $"{tempo.Bpm:0.##} BPM", Accent, x + 6, 25.5, 10);
            previousTempo = x;
        }
    }

    // White and black keys share an octave origin, but have different heights.
    // Painting and hit testing use exactly the same geometry at every scroll position.
    private Rect KeyRect(int pitch)
    {
        int index = WhiteIndices[pitch % 12];
        if (index < 0) return new Rect(0, Y(pitch) + 0.5, KeyWidth * 0.58, RowHeight - 1);
        double height = RowHeight * 12 / 7;
        double bottom = Y(pitch / 12 * 12) + RowHeight - index * height;
        return new Rect(0, bottom - height, KeyWidth, height);
    }

    private int KeyAt(Point p)
    {
        if (p.X < 0 || p.X >= KeyWidth || p.Y < RulerHeight || p.Y > View.Bottom) return -1;
        int pitch = PitchAt(p.Y);
        if (WhiteIndices[pitch % 12] < 0 && KeyRect(pitch).Contains(p)) return pitch;
        for (int key = Math.Max(0, pitch - 1); key <= Math.Min(127, pitch + 1); key++)
            if (WhiteIndices[key % 12] >= 0 && KeyRect(key).Contains(p)) return key;
        return -1;
    }

    private void DrawKeys(DrawingContext dc)
    {
        var strip = new Rect(0, RulerHeight, KeyWidth, View.Height);
        dc.PushClip(new RectangleGeometry(strip));
        for (int pitch = 0; pitch <= 127; pitch++)
        {
            if (WhiteIndices[pitch % 12] < 0) continue;
            var bounds = KeyRect(pitch);
            if (!strip.IntersectsWith(bounds)) continue;
            dc.DrawRectangle(activeKey == pitch ? Accent : WhiteKey, KeyEdge, bounds);
            dc.DrawLine(KeyLight, bounds.TopLeft + new Vector(0, 1), bounds.TopRight + new Vector(0, 1));
            if (pitch % 12 == 0)
                Label(dc, $"C{pitch / 12 - 1}", KeyInk, 42, Y(pitch) + RowHeight / 2, 11.5);
        }
        for (int pitch = 0; pitch <= 127; pitch++)
        {
            if (WhiteIndices[pitch % 12] >= 0) continue;
            var bounds = KeyRect(pitch);
            if (!strip.IntersectsWith(bounds)) continue;
            dc.DrawRoundedRectangle(activeKey == pitch ? Accent : BlackKey, Edge, bounds, 2, 2);
            dc.DrawLine(BarLine, bounds.TopLeft + new Vector(0, 2), bounds.TopRight + new Vector(-3, 2));
        }
        dc.Pop();
        int current = activeKey >= 0 ? activeKey : hoverPitch;
        if (current >= 0)
            Label(dc, $"{PitchNames[current % 12]}{current / 12 - 1}", Accent, 20, RulerHeight / 2, 13);
        else Label(dc, "音高", Faint, 20, RulerHeight / 2);
        dc.DrawLine(Edge, new Point(KeyWidth, 0), new Point(KeyWidth, View.Bottom));
    }
}
