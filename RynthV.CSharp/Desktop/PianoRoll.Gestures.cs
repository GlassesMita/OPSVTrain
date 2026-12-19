using System.Windows;
using System.Windows.Input;

namespace RynthV.Desktop;

public sealed partial class PianoRoll
{
    private enum Gesture { Idle, Pan, ScrollX, ScrollY, Key, Seek, Box, Create, Move, Left, Right }
    private Gesture gesture;
    private Point origin;
    private double initialBeat, initialTop, grabOffset;
    private long anchor;
    private int activeKey = -1, hoverPitch = -1;
    private bool extendSelection;
    private Rect? marquee;
    private Note? hoverNote;
    private MouseButton button;

    private static bool Modifier(ModifierKeys key) => (Keyboard.Modifiers & key) == key;
    private long Step => Modifier(ModifierKeys.Control | ModifierKeys.Alt) ? 0 : Grid;
    private long MinimumLength => Step == 0 ? Quarter / 100 : Step;

    private Note? HitNote(Point point)
    {
        if (!View.Contains(point) || !CanEdit) return null;
        Note? hit = null;
        for (int i = Notes.Count - 1; i >= 0; i--)
        {
            var note = Notes[i];
            if (!NoteRect(note).Contains(point)) continue;
            if (selection.Contains(note)) return note;
            hit ??= note;
        }
        return hit;
    }

    private Gesture NoteGesture(Note note, Point point)
    {
        var rect = NoteRect(note);
        double handle = Math.Min(6, rect.Width / 4);
        if (point.X < rect.Left + handle) return Gesture.Left;
        if (point.X > rect.Right - handle) return Gesture.Right;
        return Gesture.Move;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (track == null || gesture != Gesture.Idle) return;
        Focus();
        e.Handled = true;
        origin = e.GetPosition(this);
        button = e.ChangedButton;
        initialBeat = leftBeat;
        initialTop = topPixel;
        if (button is MouseButton.Middle or MouseButton.Right)
        {
            gesture = Gesture.Pan;
            Cursor = Cursors.ScrollAll;
        }
        else if (button != MouseButton.Left) return;
        else if (origin.Y >= View.Bottom || origin.X >= View.Right)
        {
            bool horizontal = origin.Y >= View.Bottom;
            var thumb = Thumb(horizontal);
            double relative = horizontal ? origin.X - thumb.Left : origin.Y - thumb.Top;
            double length = horizontal ? thumb.Width : thumb.Height;
            grabOffset = relative >= 0 && relative <= length ? relative : length / 2;
            gesture = horizontal ? Gesture.ScrollX : Gesture.ScrollY;
            DragScroll(origin);
        }
        else if (origin.Y < RulerHeight)
        {
            if (origin.X < KeyWidth) return;
            gesture = Gesture.Seek;
            Seek(origin.X);
        }
        else if (origin.X < KeyWidth)
        {
            gesture = Gesture.Key;
            Audition(origin);
        }
        else if (!CanEdit) return;
        else if (HitNote(origin) is { } note)
        {
            if (Keyboard.Modifiers == ModifierKeys.None && RetakeBadge(note, NoteRect(note)).Contains(origin))
            {
                SetSelection([note]);
                RetakeRequested?.Invoke();
                return;
            }
            if (e.ClickCount >= 2)
            {
                SetSelection([note]);
                EditNoteRequested?.Invoke();
                return;
            }
            if (Modifier(ModifierKeys.Shift) || Modifier(ModifierKeys.Control) && !Modifier(ModifierKeys.Alt))
            {
                if (selection.Contains(note)) SetSelection(selection.Where(n => n != note));
                else SetSelection(selection.Append(note), note);
                return;
            }
            if (!selection.Contains(note)) SetSelection([note]);
            else if (SelectedNote != note) SetSelection(selection, note);
            gesture = NoteGesture(note, origin);
            var bounds = Place(note);
            anchor = gesture == Gesture.Right ? bounds.End : bounds.Start;
            duplicate = gesture == Gesture.Move && Modifier(ModifierKeys.Alt) && !Modifier(ModifierKeys.Control);
        }
        else if (Modifier(ModifierKeys.Shift) || !DrawMode && !Modifier(ModifierKeys.Control))
        {
            gesture = Gesture.Box;
            extendSelection = Modifier(ModifierKeys.Shift);
            marquee = new Rect(origin, origin);
        }
        else
        {
            int pitch = PitchAt(origin.Y);
            anchor = Math.Max(StartLimit, RoundTo(TimeAt(origin.X), Step));
            if (pitch - Transpose is < 0 or > 127 || anchor >= EndLimit) return;
            gesture = Gesture.Create;
            insertion = new Note { Lyrics = DefaultLyrics, Pitch = pitch - Transpose };
            preview[insertion] = new(anchor, Math.Min(EndLimit - anchor, Step == 0 ? Quarter / 4 : Step), pitch);
        }
        if (!CaptureMouse()) CancelGesture();
        InvalidateVisual();
    }

    private void DragScroll(Point point)
    {
        if (gesture == Gesture.ScrollX)
        {
            double fraction = (point.X - KeyWidth - grabOffset) / Math.Max(1, View.Width - Thumb(true).Width);
            ScrollTo(Math.Clamp(fraction, 0, 1) * MaxScrollX, topPixel);
        }
        else
        {
            double fraction = (point.Y - RulerHeight - grabOffset) / Math.Max(1, View.Height - Thumb(false).Height);
            ScrollTo(leftBeat, Math.Clamp(fraction, 0, 1) * MaxScrollY);
        }
    }

    private void Seek(double x)
    {
        Playhead = Math.Max(0, TimeAt(Math.Clamp(x, KeyWidth, View.Right)));
        SeekRequested?.Invoke(Playhead);
    }

    private void Audition(Point p)
    {
        int pitch = KeyAt(p);
        if (pitch == activeKey) return;
        activeKey = pitch;
        if (pitch >= 0) KeyPressed?.Invoke(pitch);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Point point = e.GetPosition(this);
        Vector delta = point - origin;
        hoverPitch = point.Y >= RulerHeight && point.Y < View.Bottom ? PitchAt(point.Y) : -1;
        switch (gesture)
        {
            case Gesture.Idle:
                hoverNote = HitNote(point);
                Cursor = hoverNote == null ? (View.Contains(point) && CanEdit && DrawMode ? Cursors.Cross : Cursors.Arrow)
                    : Keyboard.Modifiers == ModifierKeys.None && RetakeBadge(hoverNote, NoteRect(hoverNote)).Contains(point)
                        ? Cursors.Hand
                    : NoteGesture(hoverNote, point) == Gesture.Move ? Cursors.SizeAll : Cursors.SizeWE;
                break;
            case Gesture.Pan:
                ScrollTo(initialBeat - delta.X / PixelsPerBeat, initialTop - delta.Y);
                break;
            case Gesture.ScrollX:
            case Gesture.ScrollY:
                DragScroll(point);
                break;
            case Gesture.Key:
                Audition(point);
                break;
            case Gesture.Seek:
                Seek(point.X);
                break;
            case Gesture.Box:
                marquee = new Rect(origin, point);
                break;
            case Gesture.Create:
                if (insertion != null && Math.Abs(delta.X) >= 2)
                {
                    long end = Math.Clamp(RoundTo(TimeAt(point.X), Step), StartLimit, EndLimit);
                    long start = Math.Min(anchor, end);
                    long length = Math.Min(EndLimit - start, Math.Max(MinimumLength, Math.Abs(end - anchor)));
                    preview[insertion] = new(start, length, insertion.Pitch + Transpose);
                }
                break;
            default:
                if (delta.Length < 2) preview.Clear();
                else
                {
                    long shift = (long)Math.Round(delta.X / PixelsPerBeat * Quarter);
                    long movement = Math.Abs(delta.X) < 2 ? 0 : RoundTo(anchor + shift, Step) - anchor;
                    int pitch = (int)Math.Round(-delta.Y / RowHeight);
                    if (Modifier(ModifierKeys.Control) && !Modifier(ModifierKeys.Alt))
                    {
                        if (Modifier(ModifierKeys.Shift)) movement = 0;
                        else pitch = 0;
                    }
                    Transform(gesture, movement, pitch, MinimumLength);
                }
                break;
        }
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != button || gesture == Gesture.Idle) return;
        e.Handled = true;
        if (marquee is { } rect)
            SetSelection(Notes.Where(n => extendSelection && selection.Contains(n) || rect.IntersectsWith(NoteRect(n))));
        else if (preview.Count != 0)
            ApplyPreview(add: insertion != null);
        CancelGesture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (gesture != Gesture.Idle) CancelGesture();
    }

    private void CancelGesture()
    {
        gesture = Gesture.Idle;
        marquee = null;
        preview.Clear();
        duplicate = false;
        insertion = null;
        activeKey = -1;
        hoverNote = null;
        Cursor = Cursors.Arrow;
        if (IsMouseCaptured) ReleaseMouseCapture();
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        hoverPitch = -1;
        hoverNote = null;
        InvalidateVisual();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (gesture != Gesture.Idle) return;
        double steps = e.Delta / 120.0;
        if (Modifier(ModifierKeys.Control)) ZoomAt(Math.Pow(1.18, steps), e.GetPosition(this).X);
        else if (Modifier(ModifierKeys.Shift)) ScrollTo(leftBeat - steps * 96 / PixelsPerBeat, topPixel);
        else ScrollTo(leftBeat, topPixel - steps * RowHeight * 3);
        e.Handled = true;
    }
}
