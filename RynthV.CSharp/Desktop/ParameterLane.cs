using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace RynthV.Desktop;

public partial class MainWindow
{
    private bool updatingLane;

    private void ShowLane()
    {
        updatingLane = true;
        if (ParameterSelector.SelectedIndex < 0) ParameterSelector.SelectedIndex = 0;
        LaneToggle.IsEnabled = !Current.IsInstrumental;
        LanePanel.Visibility = LaneToggle.IsChecked == true && !Current.IsInstrumental
            ? Visibility.Visible : Visibility.Collapsed;
        Roll.Lane.SetParameter(ParameterSelector.SelectedIndex);
        ModeSelector.SelectedValue = Roll.Lane.Mode;
        string group = Roll.GroupIndex == 0 ? "主组" : $"组 {Roll.GroupIndex}";
        LaneTitle.Text = $"{group} · {Current.Name}";
        LaneTitle.ToolTip = $"音轨 {selectedTrack + 1} · {Current.Name} · {group}";
        updatingLane = false;
    }

    private void ToggleLane(object sender, RoutedEventArgs e)
    {
        ShowLane();
        Roll.Focus();
    }

    private void ParameterChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !updatingLane) ShowLane();
    }

    private void ModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ready && !updatingLane && ModeSelector.SelectedValue is string mode) Roll.Lane.Mode = mode;
    }

    private void ClearCurve(object sender, RoutedEventArgs e)
    {
        Roll.Lane.Clear();
        Roll.Focus();
    }
}

public sealed partial class PianoRoll
{
    // The lane and roll use a single timeline transform. Automation points are
    // local to the group, while cursor positions and the ruler are absolute.
    internal sealed class ParameterLane : FrameworkElement
    {
        private sealed record Parameter(string Key, double Low, double High, double Default, string Unit = "");
        private static readonly Parameter[] Parameters =
        [
            new("pitchDelta", -1200, 1200, 0, " 音分"),
            new("loudness", -48, 12, 0, " dB"),
            new("voicing", 0, 1, 1),
            new("tension", -1, 1, 0),
            new("breathiness", -1, 1, 0),
            new("gender", -1, 1, 0),
            new("vibratoEnv", 0, 2, 1)
        ];
        private readonly PianoRoll roll;
        private Parameter parameter = Parameters[0];
        private Automation? stroke;
        private MouseButton button;
        private (long Time, double Value) last;
        private long eraseLeft, eraseRight;

        internal event Action<string>? Readout;
        internal event Action? Edited;
        private Automation? Original => roll.ActiveGroup.Parameters.GetValueOrDefault(parameter.Key);
        private Automation Curve => Original ?? (roll.ActiveGroup.Parameters[parameter.Key] = new Automation());

        public ParameterLane(PianoRoll roll)
        {
            this.roll = roll;
            ClipToBounds = true;
            Cursor = Cursors.Cross;
            ToolTip = "左键拖动绘制，右键擦除，Esc 取消本次绘制。滚轮平移，Ctrl + 滚轮缩放。";
            ToolTipService.SetInitialShowDelay(this, 1400);
        }

        internal void SetParameter(int index)
        {
            Cancel();
            parameter = Parameters[index];
            Readout?.Invoke($"{Original?.Points.Count ?? 0} 点");
            InvalidateVisual();
        }

        internal string Mode
        {
            get => Original?.Mode ?? "cubic";
            set
            {
                if (!roll.CanEdit || value == Mode) return;
                Curve.Mode = value;
                Edited?.Invoke();
            }
        }

        internal void Clear()
        {
            if (!roll.CanEdit || Original is not { Points.Count: > 0 } curve) return;
            curve.Points.Clear();
            Edited?.Invoke();
        }

        private double PlotHeight => Math.Max(1, ActualHeight - 20);
        private double YAt(double value) => 10 + PlotHeight *
            (parameter.High - Math.Clamp(value, parameter.Low, parameter.High)) / (parameter.High - parameter.Low);
        private double ValueAt(double y) =>
            parameter.High - Math.Clamp((y - 10) / PlotHeight, 0, 1) * (parameter.High - parameter.Low);
        private long Local(long time) => long.CreateSaturating((Int128)time - roll.TimeOffset);
        private long LocalAt(double x) => Local(Math.Clamp(roll.TimeAt(x), roll.StartLimit, roll.EndLimit));

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Canvas, null, new Rect(RenderSize));
            var view = roll.View;
            if (!roll.CanEdit || view.Width < 1 || ActualHeight < 20) return;
            dc.DrawRectangle(Panel, null, new Rect(0, 0, KeyWidth, ActualHeight));
            foreach (double v in new[] { parameter.High, parameter.Default, parameter.Low }.Distinct())
                roll.Label(dc, v.ToString("0.#"), Faint, 12, YAt(v), 11);

            double left = Math.Max(view.Left, roll.X(roll.StartLimit));
            double right = Math.Min(view.Right, roll.X(roll.EndLimit));
            if (left >= right) return;
            dc.PushClip(new RectangleGeometry(new Rect(left, 0, right - left, ActualHeight)));
            long step = roll.Grid > 0 && roll.Grid * roll.PixelsPerBeat / Quarter >= 7 ? roll.Grid : Quarter;
            long first = Math.Max(0, roll.TimeAt(left));
            long end = roll.TimeAt(right);
            for (long t = first - first % step; t <= end; t += step)
            {
                double x = Math.Floor(roll.X(t)) + .5;
                dc.DrawLine(t % Quarter == 0 ? BeatLine : Hairline, new(x, 0), new(x, ActualHeight));
                if (t > long.MaxValue - step) break;
            }
            double baseline = YAt(parameter.Default);
            dc.DrawLine(BarLine, new(left, baseline), new(right, baseline));
            var curve = stroke ?? Original;
            if (curve is { Points.Count: > 0 }) DrawCurve(dc, curve, left, right);
            double head = roll.X(roll.Playhead);
            dc.DrawLine(PlayheadLine, new(head, 0), new(head, ActualHeight));
            dc.Pop();
        }

        private void DrawCurve(DrawingContext dc, Automation curve, double left, double right)
        {
            var line = new StreamGeometry();
            using (var path = line.Open())
            {
                for (double x = left; x < right; x++)
                {
                    double value;
                    try { value = curve.Sample(LocalAt(x), parameter.Default); }
                    catch (System.IO.InvalidDataException) { return; }
                    var point = new Point(x, YAt(value));
                    if (x == left) path.BeginFigure(point, false, false);
                    else path.LineTo(point, true, false);
                }
            }
            line.Freeze();
            dc.DrawGeometry(null, BoxBorder, line);
            if (curve.Points.Count > 10000) return;
            double previous = double.NegativeInfinity;
            foreach (var p in curve.Points)
            {
                double x = roll.X(long.CreateSaturating((Int128)p.Time + roll.TimeOffset));
                if (x > right) break;
                if (x < left || x - previous < 6) continue;
                dc.DrawEllipse(Accent, null, new Point(x, YAt(p.Value)), 2, 2);
                previous = x;
            }
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            var p = e.GetPosition(this);
            if (!roll.CanEdit || stroke != null || e.ChangedButton is not (MouseButton.Left or MouseButton.Right)
                || p.X < KeyWidth || p.X > roll.View.Right ||
                roll.TimeAt(p.X) < roll.StartLimit || roll.TimeAt(p.X) > roll.EndLimit) return;
            roll.Focus();
            if (!CaptureMouse()) return;
            e.Handled = true;
            ToolTipService.SetIsEnabled(this, false);
            button = e.ChangedButton;
            stroke = new Automation { Mode = Mode, Points = Original is { } source ? [.. source.Points] : [] };
            eraseLeft = eraseRight = LocalAt(p.X);
            last = (eraseLeft, ValueAt(p.Y));
            DrawTo(p);
        }

        private void DrawTo(Point point)
        {
            if (stroke == null || roll.View.Width < 1) return;
            double x = Math.Clamp(point.X, KeyWidth, roll.View.Right);
            long time = LocalAt(x);
            double value = ValueAt(point.Y);
            if (button == MouseButton.Right)
            {
                eraseLeft = Math.Min(eraseLeft, LocalAt(x - 4));
                eraseRight = Math.Max(eraseRight, LocalAt(x + 4));
                stroke.ReplaceRange(eraseLeft, eraseRight, []);
                stroke.Insert(eraseLeft, parameter.Default);
                stroke.Insert(eraseRight, parameter.Default);
            }
            else if (time == last.Time) stroke.Insert(time, value);
            else
            {
                (long Time, double Value) pointAtCursor = (time, value);
                var (a, b) = time < last.Time ? (pointAtCursor, last) : (last, pointAtCursor);
                double pixels = (b.Time - a.Time) / (double)Quarter * roll.PixelsPerBeat;
                int count = Math.Clamp((int)Math.Ceiling(pixels / 3), 1, 512);
                var segment = new List<(long, double)>(count + 1);
                for (int i = 0; i <= count; i++)
                {
                    double t = i / (double)count;
                    long position = a.Time + (long)Math.Round((b.Time - a.Time) * t);
                    segment.Add((position, double.Lerp(a.Value, b.Value, t)));
                }
                stroke.ReplaceRange(a.Time, b.Time, segment);
            }
            last = (time, value);
            InvalidateVisual();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var p = e.GetPosition(this);
            if (stroke != null) DrawTo(p);
            Readout?.Invoke($"{ValueAt(p.Y):0.##}{parameter.Unit}");
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (stroke == null) Readout?.Invoke($"{Original?.Points.Count ?? 0} 点");
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (stroke == null || e.ChangedButton != button) return;
            DrawTo(e.GetPosition(this));
            Curve.Points = stroke.Points;
            Cancel();
            Edited?.Invoke();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            stroke = null;
            ToolTipService.SetIsEnabled(this, true);
            InvalidateVisual();
        }

        internal void Cancel()
        {
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        protected override void OnMouseWheel(MouseWheelEventArgs e)
        {
            if (stroke != null) return;
            if (Modifier(ModifierKeys.Control))
                roll.ZoomAt(Math.Pow(1.18, e.Delta / 120.0), e.GetPosition(this).X);
            else roll.ScrollTo(roll.leftBeat - e.Delta * 0.8 / roll.PixelsPerBeat, roll.topPixel);
            e.Handled = true;
        }
    }
}
