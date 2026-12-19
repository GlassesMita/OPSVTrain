using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;

namespace RynthV.Desktop;

public sealed partial class PianoRoll
{
    // All editor positions are absolute, including projects with a shifted main group.
    private readonly record struct Placement(long Start, long Length, int Pitch)
    {
        public long End => Start + Length;
    }

    private readonly HashSet<Note> selection = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Note, Placement> preview = new(ReferenceEqualityComparer.Instance);
    private bool duplicate;
    private Note? insertion;

    public Note? SelectedNote { get; private set; }
    public IReadOnlyList<Note> SelectedNotes =>
        selection.OrderBy(n => n.Onset).ThenBy(n => n.Pitch).ToArray();

    private Placement Place(Note note) =>
        new(note.Onset + TimeOffset, note.Duration, note.Pitch + Transpose);

    private void SetSelection(IEnumerable<Note> notes, Note? primary = null)
    {
        var items = notes.ToArray();
        selection.Clear();
        selection.UnionWith(items);
        SelectedNote = primary != null && selection.Contains(primary) ? primary : items.FirstOrDefault();
        InvalidateVisual();
        SelectionChanged?.Invoke();
    }

    public void SelectAll()
    {
        if (CanEdit) SetSelection(VisibleNotes);
    }

    public void DeleteSelection()
    {
        if (!CanEdit || selection.Count == 0) return;
        CancelGesture();
        BeforeEdit?.Invoke();
        Notes.RemoveAll(selection.Contains);
        SetSelection([]);
        Refresh();
        Edited?.Invoke();
    }

    private static long RoundTo(long time, long step) => step <= 1 ? time :
        (long)Math.Round((double)time / step, MidpointRounding.AwayFromZero) * step;

    public void Quantize()
    {
        if (!CanEdit || Grid == 0) return;
        CancelGesture();
        foreach (var note in selection.Count == 0 ? VisibleNotes : SelectedNotes)
        {
            var b = Place(note);
            // Quantization must not shorten the hidden portion of a clipped note.
            if (b.Start < StartLimit || b.End > EndLimit) continue;
            long start = Math.Max(StartLimit, RoundTo(b.Start, Grid));
            long end = Math.Min(EndLimit, Math.Max(start + Grid, RoundTo(b.End, Grid)));
            if (end > start) preview[note] = new(start, end - start, b.Pitch);
        }
        ApplyPreview();
    }

    private const string ClipboardHeader = "RynthV notes 1 ";
    private static readonly JsonSerializerOptions ClipboardJson = new()
    {
        MaxDepth = 128, RespectNullableAnnotations = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private string? localClipboard;
    private bool useLocal;

    public void Copy()
    {
        if (selection.Count == 0) return;
        var notes = SelectedNotes.Select(n =>
        {
            var copy = n.Copy();
            copy.Pitch += Transpose;
            return copy;
        }).ToArray();
        long origin = notes[0].Onset;
        foreach (var note in notes) note.Onset -= origin;
        localClipboard = ClipboardHeader + JsonSerializer.Serialize(notes, ClipboardJson);
        try { Clipboard.SetText(localClipboard); useLocal = false; }
        catch (ExternalException) { useLocal = true; }
    }

    public void Cut()
    {
        Copy();
        DeleteSelection();
    }

    public void Paste()
    {
        if (!CanEdit) return;
        string? content;
        try { content = useLocal ? localClipboard : Clipboard.GetText(); }
        catch (ExternalException) { content = localClipboard; }
        if (content == null || !content.StartsWith(ClipboardHeader, StringComparison.Ordinal) ||
            content.Length > 16_777_216) return;
        Note[]? notes;
        try
        {
            notes = JsonSerializer.Deserialize<Note[]>(content[ClipboardHeader.Length..], ClipboardJson);
            if (notes == null || notes.Length == 0) return;
            var clipboard = new Project();
            clipboard.Tracks[0].MainGroup.Notes.AddRange(notes);
            Storage.Validate(clipboard);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException) { return; }
        long anchor = Math.Max(StartLimit, RoundTo(Playhead, Grid));
        if (notes.Any(n => n == null || n.Lyrics == null || n.Phonemes == null ||
            n.Onset < 0 || n.Onset > EndLimit - anchor || n.Duration <= 0 ||
            n.Duration > EndLimit - anchor - n.Onset || n.Pitch is < 0 or > 127 ||
            n.Pitch - Transpose is < 0 or > 127)) return;
        CancelGesture();
        foreach (var note in notes)
            preview[note.Copy()] = new(anchor + note.Onset, note.Duration, note.Pitch);
        ApplyPreview(add: true);
    }

    // Use one shared delta for the entire selection, keeping chord and phrase spacing intact.
    private void Transform(Gesture kind, long delta, int semitones, long minimum)
    {
        if (selection.Count == 0) return;
        long left = selection.Min(n => Place(n).Start);
        long right = selection.Max(n => Place(n).End);
        long shrink = Math.Max(0, selection.Min(n => n.Duration) - minimum);
        delta = Math.Clamp(delta, kind == Gesture.Right ? -shrink : Math.Min(0, StartLimit - left),
            kind == Gesture.Left ? shrink : Math.Max(0, EndLimit - right));
        int low = selection.Min(n => n.Pitch), high = selection.Max(n => n.Pitch);
        semitones = Math.Clamp(semitones, Math.Min(0, -low - Math.Min(0, Transpose)),
            Math.Max(0, 127 - high - Math.Max(0, Transpose)));
        foreach (var note in selection)
        {
            var b = Place(note);
            preview[note] = kind switch
            {
                Gesture.Left => new(b.Start + delta, b.Length - delta, b.Pitch),
                Gesture.Right => new(b.Start, b.Length + delta, b.Pitch),
                _ => new(b.Start + delta, b.Length, b.Pitch + semitones)
            };
        }
    }

    // Mutate only on release. Cancelled drags leave both project data and undo history untouched.
    private void ApplyPreview(bool add = false)
    {
        if (!CanEdit || preview.Count == 0) return;
        if (!add && !preview.Any(pair => Place(pair.Key) != pair.Value))
        {
            preview.Clear();
            return;
        }
        BeforeEdit?.Invoke();
        var changed = new List<Note>(preview.Count);
        foreach (var (original, position) in preview)
        {
            Note target = duplicate ? original.Copy() : original;
            target.Onset = position.Start - TimeOffset;
            target.Duration = position.Length;
            target.Pitch = position.Pitch - Transpose;
            if (add || duplicate) Notes.Add(target);
            changed.Add(target);
        }
        preview.Clear();
        Notes.Sort((a, b) => a.Onset != b.Onset ? a.Onset.CompareTo(b.Onset) : a.Pitch.CompareTo(b.Pitch));
        SetSelection(changed, SelectedNote);
        Refresh();
        Edited?.Invoke();
    }
}
