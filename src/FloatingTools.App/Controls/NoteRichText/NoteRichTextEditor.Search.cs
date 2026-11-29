using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace FloatingTools.App.Controls.NoteRichText;

/// <summary>
/// Find in note (N17): the matches of this editor's text drawn over it, in an adorner — the
/// document, its formatting and the selection are never touched, so searching can never edit
/// or dirty a note. The active match is drawn stronger and can be brought into view.
/// </summary>
public sealed partial class NoteRichTextEditor
{
    private SearchHighlightAdorner? _searchHighlight;

    /// <summary>The matches shown (saved-text ranges) and which one is active (-1: none).</summary>
    internal IReadOnlyList<(int Start, int Length)> SearchMatches => _searchHighlight?.Matches ?? [];

    internal int ActiveSearchMatch => _searchHighlight?.Active ?? -1;

    internal void ShowSearchMatches(IReadOnlyList<(int Start, int Length)> matches, int active)
    {
        if (matches.Count == 0)
        {
            ClearSearchMatches();
            return;
        }

        if (_searchHighlight is null)
        {
            if (AdornerLayer.GetAdornerLayer(this) is not { } layer) return;
            _searchHighlight = new SearchHighlightAdorner(this);
            layer.Add(_searchHighlight);
        }

        _searchHighlight.Set(matches, active);
    }

    internal void ClearSearchMatches()
    {
        if (_searchHighlight is null) return;
        _searchHighlight.Detach();
        AdornerLayer.GetAdornerLayer(this)?.Remove(_searchHighlight);
        _searchHighlight = null;
    }

    /// <summary>Brings a saved-text range into view (the page scrolls; the caret does not move).</summary>
    internal void BringRangeIntoView(int start, int length)
    {
        var rects = RangeRects(start, length);
        if (rects.Count == 0) return;
        var bounds = rects.Aggregate(Rect.Union);
        bounds.Inflate(0, 24); // a little context above and below
        BringIntoView(bounds);
    }

    /// <summary>
    /// The visual rectangles of a saved-text range in editor coordinates: per line, adjacent
    /// characters merged. Right-to-left and mixed lines give the characters' real positions
    /// (a logical range may be visually split).
    /// </summary>
    internal IReadOnlyList<Rect> RangeRects(int start, int length)
    {
        var rects = new List<Rect>();
        var end = Math.Min(Text.Length, start + length);
        for (var index = Math.Max(0, start); index < end; index++)
        {
            var leading = GetRectFromCharacterIndex(index, false);
            var trailing = GetRectFromCharacterIndex(index, true);
            if (leading.IsEmpty || trailing.IsEmpty || Math.Abs(leading.Top - trailing.Top) > 1) continue; // a line break
            var left = Math.Min(leading.X, trailing.X);
            var right = Math.Max(leading.X, trailing.X);
            if (right - left < 0.5) continue;
            var rect = new Rect(left, leading.Top, right - left, Math.Max(leading.Height, trailing.Height));
            var merged = false;
            for (var other = rects.Count - 1; other >= 0 && !merged; other--)
            {
                var existing = rects[other];
                if (Math.Abs(existing.Top - rect.Top) > 1) continue;
                if (rect.Left <= existing.Right + 0.75 && rect.Right >= existing.Left - 0.75)
                {
                    rects[other] = Rect.Union(existing, rect);
                    merged = true;
                }
            }

            if (!merged) rects.Add(rect);
        }

        return rects;
    }

    private sealed class SearchHighlightAdorner : Adorner
    {
        private static readonly Brush MatchBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xD5, 0x4F)));
        private static readonly Brush ActiveBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0x98, 0x00)));
        private static readonly Pen ActivePen = Freeze(new Pen(Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0x7E, 0x00))), 1));
        private readonly NoteRichTextEditor _editor;

        public SearchHighlightAdorner(NoteRichTextEditor editor) : base(editor)
        {
            _editor = editor;
            IsHitTestVisible = false; // clicks and the caret go to the text underneath
            // Rewrapping (a resize) and edits move the text: redraw with it. The editor's own
            // events (never the dispatcher-wide LayoutUpdated, which would keep this alive).
            editor.SizeChanged += Redraw;
            editor.TextChanged += Redraw;
        }

        private void Redraw(object sender, EventArgs e) => InvalidateVisual();

        public void Detach()
        {
            _editor.SizeChanged -= Redraw;
            _editor.TextChanged -= Redraw;
        }

        public IReadOnlyList<(int Start, int Length)> Matches { get; private set; } = [];

        public int Active { get; private set; } = -1;

        public void Set(IReadOnlyList<(int Start, int Length)> matches, int active)
        {
            Matches = matches;
            Active = active;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var visible = new Rect(_editor.RenderSize);
            for (var index = 0; index < Matches.Count; index++)
            {
                var (start, length) = Matches[index];
                foreach (var rect in _editor.RangeRects(start, length))
                {
                    if (!rect.IntersectsWith(visible)) continue;
                    if (index == Active) drawingContext.DrawRoundedRectangle(ActiveBrush, ActivePen, rect, 2, 2);
                    else drawingContext.DrawRoundedRectangle(MatchBrush, null, rect, 2, 2);
                }
            }
        }

        private static T Freeze<T>(T freezable) where T : Freezable
        {
            freezable.Freeze();
            return freezable;
        }
    }
}
