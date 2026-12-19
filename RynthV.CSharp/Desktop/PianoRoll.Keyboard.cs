using System.Windows.Input;

namespace RynthV.Desktop;

public sealed partial class PianoRoll
{
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
        {
            if (gesture != Gesture.Idle) CancelGesture();
            else SetSelection([]);
            e.Handled = true;
            return;
        }
        if (gesture != Gesture.Idle) return;
        bool shift = Modifier(ModifierKeys.Shift);
        if (Modifier(ModifierKeys.Control))
        {
            switch (e.Key)
            {
                case Key.A: SelectAll(); break;
                case Key.X: Cut(); break;
                case Key.C: Copy(); break;
                case Key.V: if (!e.IsRepeat) Paste(); break;
                default: return;
            }
        }
        else
        {
            switch (e.Key)
            {
                case Key.Enter when SelectedNote != null: EditNoteRequested?.Invoke(); break;
                case Key.Delete or Key.Back: DeleteSelection(); break;
                case Key.OemPlus or Key.Add: Zoom(1.25); break;
                case Key.OemMinus or Key.Subtract: Zoom(0.8); break;
                case Key.Left or Key.Right or Key.Up or Key.Down:
                    Nudge(e.Key, shift);
                    break;
                case Key.PageUp: ScrollTo(leftBeat, topPixel - View.Height * 0.85); break;
                case Key.PageDown: ScrollTo(leftBeat, topPixel + View.Height * 0.85); break;
                default: return;
            }
        }
        e.Handled = true;
    }

    private void Nudge(Key key, bool shift)
    {
        int direction = key is Key.Left or Key.Down ? -1 : 1;
        bool horizontal = key is Key.Left or Key.Right;
        if (selection.Count == 0)
        {
            if (horizontal) ScrollTo(leftBeat + direction, topPixel);
            else ScrollTo(leftBeat, topPixel - direction * RowHeight);
            return;
        }
        if (horizontal)
            Transform(shift ? Gesture.Right : Gesture.Move, direction * MinimumLength, 0, MinimumLength);
        else
            Transform(Gesture.Move, 0, direction * (shift ? 12 : 1), MinimumLength);
        ApplyPreview();
    }
}
