using System.Windows;
using System.Windows.Media;

namespace RynthV.Desktop;

/// <summary>A scrolling MIDI editor. The ruler and piano stay fixed while notes move.</summary>
public sealed partial class PianoRoll : FrameworkElement
{
    private const long Quarter = TimeAxis.Quarter;
    private const double KeyWidth = 66, RulerHeight = 36, ScrollSize = 12, BeatWidth = 112;
    private Project? project;
    private Track? track;
    private readonly List<Placement> backgroundNotes = [];
    private long grid = Quarter / 4, playhead;
    private double leftBeat, topPixel, extent;
    private bool centerPending;
    private DrawingGroup? backdrop;

    public event Action? BeforeEdit;
    public event Action? Edited;
    public event Action? SelectionChanged;
    public event Action? EditNoteRequested;
    public event Action<long>? SeekRequested;
    public event Action<int>? KeyPressed;
    public event Action? ZoomChanged;
    internal ParameterLane Lane { get; }
    internal int GroupIndex { get; private set; }
    internal Group ActiveGroup { get; private set; } = null!;
    internal GroupRef Reference { get; private set; } = null!;
    internal IEnumerable<Note> VisibleNotes => Notes.Where(n => Reference.NoteRange(n) != null);

    public string DefaultLyrics { get; set; } = "la";
    public bool DrawMode { get; set; } = true;
    public double ZoomLevel { get; private set; } = 1;
    public long Grid
    {
        get => grid;
        set { grid = Math.Max(0, value); Redraw(); }
    }

    public long Playhead
    {
        get => playhead;
        set
        {
            playhead = Math.Max(0, value);
            if (gesture == Gesture.Idle && View.Width > 1)
            {
                double beat = playhead / (double)Quarter;
                if (beat < leftBeat || beat > leftBeat + VisibleBeats)
                    ScrollTo(Math.Max(0, beat - VisibleBeats * 0.12), topPixel);
            }
            InvalidateVisual();
            Lane.InvalidateVisual();
        }
    }

    public PianoRoll()
    {
        Lane = new ParameterLane(this);
        ClipToBounds = true;
        Focusable = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
    }

    private bool CanEdit => track is { Instrumental: null };
    private List<Note> Notes => ActiveGroup.Notes;
    private long TimeOffset => Reference.BlickOffset;
    private int Transpose => Reference.PitchOffset;
    private long StartLimit => Reference.BlickAbsoluteBegin;
    private long EndLimit => Reference.VisibleEnd;
    private double PixelsPerBeat => BeatWidth * ZoomLevel;
    private Rect View => new(KeyWidth, RulerHeight, Math.Max(0, ActualWidth - KeyWidth - ScrollSize),
        Math.Max(0, ActualHeight - RulerHeight - ScrollSize));
    private double RowHeight => Math.Max(21, View.Height / 128);
    private double VisibleBeats => View.Width / PixelsPerBeat;
    private double MaxScrollX => Math.Max(0, extent - VisibleBeats);
    private double MaxScrollY => Math.Max(0, 128 * RowHeight - View.Height);
    private double X(long time) => KeyWidth + (time / (double)Quarter - leftBeat) * PixelsPerBeat;
    private double Y(double pitch) => RulerHeight + (127 - pitch) * RowHeight - topPixel;
    private int PitchAt(double y) =>
        Math.Clamp(127 - (int)Math.Floor((y - RulerHeight + topPixel) / RowHeight), 0, 127);
    private long TimeAt(double x) =>
        (long)Math.Round((leftBeat + (x - KeyWidth) / PixelsPerBeat) * Quarter);

    public void Bind(Project project, Track track, int groupIndex = 0)
    {
        Lane.Cancel();
        CancelGesture();
        // Undo reconstructs the project objects. Keep the viewport when we
        // return to the same group instance, including its absolute playhead.
        bool changed = this.project?.Uuid != project.Uuid;
        bool wasReference = GroupIndex != 0;
        var previous = Reference;
        this.project = project;
        this.track = track;
        GroupIndex = groupIndex;
        Reference = groupIndex == 0 ? track.MainRef : track.Groups[groupIndex - 1];
        ActiveGroup = groupIndex == 0 ? track.MainGroup : project.FindGroup(Reference.GroupId)!;
        if (changed)
        {
            leftBeat = 0;
            playhead = 0;
        }
        centerPending = changed || previous?.Uuid != Reference.Uuid;
        if (centerPending && (groupIndex != 0 || wasReference))
        {
            long first = Notes.Select(n => Reference.NoteRange(n)?.Start).Min()
                ?? Math.Clamp(TimeOffset, StartLimit, EndLimit);
            leftBeat = Math.Max(0, first / (double)Quarter - 1);
        }
        SetSelection([]);
        Refresh();
    }

    public void Refresh()
    {
        if (project == null || track == null) return;
        if (selection.Count > 0 && selection.Count != Notes.Count(selection.Contains))
            SetSelection(Notes.Where(selection.Contains));
        backgroundNotes.Clear();
        long last = playhead;
        foreach (var part in project.Tracks)
        {
            if (part.Instrumental?.Clip is { } clip)
                last = Math.Max(last, project.Time.Blick(clip.OnsetSeconds + clip.DurationSeconds));
            Include(part.MainGroup, part.MainRef, part.MainRef != Reference);
            foreach (var reference in part.Groups)
                if (project.FindGroup(reference.GroupId) is { } group)
                    Include(group, reference, reference != Reference);
        }
        extent = Math.Max(32, Math.Ceiling(last / (double)Quarter / 4) * 4 + 16);
        UpdateViewport();

        void Include(Group group, GroupRef reference, bool ghost)
        {
            foreach (var note in group.Notes)
            {
                if (reference.NoteRange(note) is not { } range) continue;
                last = Math.Max(last, range.End);
                if (ghost && !reference.Mute && !note.Muted)
                    backgroundNotes.Add(new(range.Start, range.End - range.Start, note.Pitch + reference.PitchOffset));
            }
        }
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateViewport();
    }

    private void UpdateViewport()
    {
        if (centerPending && View.Height > 0 && track != null)
        {
            double center = VisibleNotes.Take(64).Select(n => (double)n.Pitch + Transpose).DefaultIfEmpty(62).Average();
            topPixel = (127.5 - center) * RowHeight - View.Height / 2;
            centerPending = false;
        }
        ScrollTo(leftBeat, topPixel);
    }

    public void Zoom(double factor)
    {
        double x = X(playhead);
        ZoomAt(factor, x >= KeyWidth && x <= View.Right ? x : KeyWidth + View.Width / 2);
    }

    private void ZoomAt(double factor, double x)
    {
        if (!double.IsFinite(factor) || factor <= 0) return;
        double anchor = Math.Clamp(x, KeyWidth, View.Right) - KeyWidth;
        double beat = leftBeat + anchor / PixelsPerBeat;
        ZoomLevel = Math.Clamp(ZoomLevel * factor, 0.125, 8);
        ScrollTo(beat - anchor / PixelsPerBeat, topPixel);
        ZoomChanged?.Invoke();
    }

    private void ScrollTo(double beat, double top)
    {
        leftBeat = Math.Max(0, beat);
        extent = Math.Max(extent, leftBeat + VisibleBeats);
        topPixel = Math.Clamp(top, 0, MaxScrollY);
        Redraw();
    }

    private void Redraw()
    {
        backdrop = null;
        InvalidateVisual();
        Lane.InvalidateVisual();
    }

    private Rect Thumb(bool horizontal)
    {
        var view = View;
        double length = horizontal ? view.Width : view.Height;
        double total = horizontal ? extent * PixelsPerBeat : 128 * RowHeight;
        double size = Math.Min(length, Math.Max(30, length * length / Math.Max(total, 1)));
        double max = horizontal ? MaxScrollX : MaxScrollY;
        double offset = max > 0 ? (length - size) * (horizontal ? leftBeat : topPixel) / max : 0;
        return horizontal
            ? new Rect(view.Left + offset, view.Bottom + 3, size, ScrollSize - 6)
            : new Rect(view.Right + 3, view.Top + offset, ScrollSize - 6, size);
    }
}
