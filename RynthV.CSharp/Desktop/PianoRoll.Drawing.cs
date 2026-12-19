using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace RynthV.Desktop;

public sealed partial class PianoRoll
{
    private static Brush Paint(uint rgb, byte alpha = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static Pen Line(Brush brush, double width = 1)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    private static readonly Brush Canvas = Paint(0x11151B), Row = Paint(0x1A2029), Panel = Paint(0x191F27),
        Text = Paint(0xE8EEF4), Faint = Paint(0xA0AEBE), Accent = Paint(0x59D4B1),
        SelectedFill = Paint(0xA5F4DD), NoteInk = Paint(0x092C25), Ghost = Paint(0x7B96BD, 86),
        Muted = Paint(0x65798B), SelectionWash = Paint(0x59D4B1, 44), Highlight = Paint(0x85EBCF, 14),
        Amber = Paint(0xFFB96E), ThumbFill = Paint(0x526274), WhiteKey = Paint(0xB3C1CF),
        BlackKey = Paint(0x222A36), KeyInk = Paint(0x273342);
    private static readonly Pen Hairline = Line(Paint(0x242D39)), BeatLine = Line(Paint(0x303B48)),
        BarLine = Line(Paint(0x495866)), Edge = Line(Canvas), SelectionBorder = Line(Text, 1.4),
        BoxBorder = Line(Accent), PlayheadLine = Line(Amber, 1.5), Grip = Line(NoteInk),
        KeyEdge = Line(Paint(0x637181)), KeyLight = Line(Paint(0xDAE2E9));
    private static readonly Typeface Font = new(new FontFamily("Segoe UI, Microsoft YaHei UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private void Label(DrawingContext dc, string text, Brush brush, double x, double midY,
        double size = 12, double width = 200)
    {
        if (string.IsNullOrEmpty(text) || width < 7) return;
        var label = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            Font, size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
        {
            MaxTextWidth = Math.Min(10000, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis
        };
        dc.DrawText(label, new Point(Math.Floor(x), Math.Round(midY - label.Height / 2)));
    }

    private Rect NoteRect(Placement position) => new(X(position.Start) + 0.5, Y(position.Pitch) + 1,
        Math.Max(2, position.Length / (double)Quarter * PixelsPerBeat - 1), RowHeight - 2);

    private Rect NoteRect(Note note) => Reference.NoteRange(note) is { } span
        ? NoteRect(new Placement(span.Start, span.End - span.Start, note.Pitch + Transpose))
        : Rect.Empty;

    internal bool ShowRetakes { get; set; } = true;
    internal event Action? RetakeRequested;

    // Use the note interior, leaving the handles and neighbouring pitches free.
    private Rect RetakeBadge(Note note, Rect rect)
    {
        if (!ShowRetakes || note.Takes.Takes.Count < 2 || gesture != Gesture.Idle) return Rect.Empty;
        double right = Math.Min(rect.Right, View.Right) - 7;
        double width = 12 + 7 * note.Takes.ActiveTakeId.ToString(CultureInfo.InvariantCulture).Length;
        if (right - width - Math.Max(rect.Left, KeyWidth) < 27) return Rect.Empty;
        return new Rect(right - width, rect.Top + (rect.Height - 15) / 2, width, 15);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var view = View;
        dc.DrawRectangle(Canvas, null, new Rect(RenderSize));
        if (project == null || track == null || view.Width <= 0 || view.Height <= 0) return;

        // Retain the grid and reference tracks while the cursor or playback head moves.
        if (backdrop == null)
        {
            backdrop = new DrawingGroup();
            using (var background = backdrop.Open())
                DrawGrid(background, project.Time);
            backdrop.Freeze();
        }
        dc.DrawDrawing(backdrop);
        dc.PushClip(new RectangleGeometry(view));
        if (hoverPitch != -1 || activeKey != -1)
            dc.DrawRectangle(Highlight, null, new Rect(KeyWidth, Y(activeKey >= 0 ? activeKey : hoverPitch),
                view.Width, RowHeight));
        if (track.Instrumental?.Clip is { } clip)
        {
            double x = X(project.Time.Blick(clip.OnsetSeconds));
            double end = X(project.Time.Blick(clip.OnsetSeconds + clip.DurationSeconds));
            dc.DrawRoundedRectangle(SelectionWash, BoxBorder, new Rect(x, view.Top + 8, Math.Max(1, end - x), 36), 4, 4);
            Label(dc, $"{track.Name}   ·   {clip.DurationSeconds:F2} s", Text, Math.Max(x, view.Left) + 10,
                view.Top + 26, 12, end - Math.Max(x, view.Left) - 20);
        }
        else
        {
            foreach (var note in Notes)
                if (!selection.Contains(note)) DrawNote(dc, note, NoteRect(note), false);
            foreach (var note in selection)
                if (duplicate || !preview.ContainsKey(note)) DrawNote(dc, note, NoteRect(note), true);
            foreach (var (note, position) in preview)
                DrawNote(dc, note, NoteRect(position), true);
        }
        if (marquee is { } box) dc.DrawRectangle(SelectionWash, BoxBorder, box);
        dc.Pop();

        DrawKeys(dc);
        double head = X(playhead);
        if (head >= view.Left && head <= view.Right)
        {
            dc.DrawLine(PlayheadLine, new Point(head, 0), new Point(head, view.Bottom));
            var marker = new StreamGeometry();
            using (var path = marker.Open())
            {
                path.BeginFigure(new Point(head - 5, 0), true, true);
                path.LineTo(new Point(head + 5, 0), false, false);
                path.LineTo(new Point(head + 5, 8), false, false);
                path.LineTo(new Point(head, 13), false, false);
                path.LineTo(new Point(head - 5, 8), false, false);
            }
            dc.DrawGeometry(Amber, null, marker);
        }
        dc.DrawRoundedRectangle(gesture == Gesture.ScrollX ? Faint : ThumbFill, null, Thumb(true), 3, 3);
        dc.DrawRoundedRectangle(gesture == Gesture.ScrollY ? Faint : ThumbFill, null, Thumb(false), 3, 3);
    }

    private void DrawNote(DrawingContext dc, Note note, Rect rect, bool selected)
    {
        if (!View.IntersectsWith(rect)) return;
        if (marquee is { } box) selected = selected && extendSelection || rect.IntersectsWith(box);
        bool hover = note == hoverNote;
        var color = note.Muted ? Muted : selected ? SelectedFill : Accent;
        dc.DrawRoundedRectangle(color, selected || hover ? SelectionBorder : null, rect, 3, 3);
        double mid = rect.Y + rect.Height / 2;
        double start = Math.Max(rect.Left, KeyWidth);
        double width = Math.Min(rect.Right, View.Right) - start;
        var badge = RetakeBadge(note, rect);
        if (!badge.IsEmpty)
        {
            var take = note.Takes.Active;
            dc.DrawRoundedRectangle(NoteInk, null, badge, 3, 3);
            Label(dc, take.Id.ToString(CultureInfo.InvariantCulture), take.Liked ? Amber : Text,
                badge.Left + 6, mid, 10.5, badge.Width - 8);
            width = badge.Left - start;
        }
        if (width >= 21)
        {
            bool showPhones = width >= 120 && !string.IsNullOrWhiteSpace(note.Phonemes);
            Label(dc, note.Lyrics, NoteInk, start + 5, mid, 12, (showPhones ? width / 2 : width) - 9);
            if (showPhones)
                Label(dc, note.Phonemes, NoteInk, start + width / 2, mid, 10.5, width / 2 - 6);
        }
        if (rect.Width >= 18 && (hover || selected))
        {
            foreach (double x in new[] { rect.Left + 2.5, rect.Right - 2.5 })
                dc.DrawLine(Grip, new Point(x, mid - 3.5), new Point(x, mid + 3.5));
        }
    }
}
