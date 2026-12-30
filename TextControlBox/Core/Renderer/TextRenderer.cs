using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System;
using System.Collections.Generic;
using System.Text;
using TextControlBoxNS.Core.Text;
using TextControlBoxNS.Helper;
using TextControlBoxNS.Models;
using Windows.Foundation;

namespace TextControlBoxNS.Core.Renderer;

internal class TextRenderer
{
    public CanvasTextFormat TextFormat = null;
    public CanvasTextLayout DrawnTextLayout = null;
    public CanvasTextLayout CurrentLineTextLayout = null;


    public bool NeedsUpdateTextLayout = true;
    public bool NeedsTextFormatUpdate = true;
    private bool _needsCharWidthUpdate = true;
    private bool _isEnsuringTextFormat = false;
    public void EnsureTextFormat()
    {
        if (_isEnsuringTextFormat)
            return;

        if (NeedsTextFormatUpdate || TextFormat == null)
        {
            _isEnsuringTextFormat = true;
            try
            {
                TextFormat?.Dispose();
                TextFormat = textLayoutManager.CreateCanvasTextFormat();
                NeedsTextFormatUpdate = false;
                _needsCharWidthUpdate = true;
                _monospaceCharWidth = -1;
                _topInset = -1;
                ClearLineLayoutCache();
                InvalidateCurrentLineLayout();

                lineNumberRenderer?.CreateLineNumberTextFormat();
                if (coreTextbox?.canvasText != null && coreTextbox.canvasText.ReadyToDraw)
                {
                    invisibleCharactersRenderer?.UpdateTextFormat(coreTextbox.canvasText, TextFormat);
                }
                else
                {
                    invisibleCharactersRenderer?.CheckDispose();
                }
            }
            finally
            {
                _isEnsuringTextFormat = false;
            }
        }
    }

    public float SingleLineHeight
    {
        get
        {
            if (TextFormat == null && !_isEnsuringTextFormat)
                EnsureTextFormat();
            return TextFormat == null ? 0 : TextFormat.LineSpacing;
        }
    }
    private float ZoomScale => (zoomManager == null ? 100f : zoomManager._ZoomFactor) / 100f;
    /// <summary>Pixels the text layout is pulled up from <see cref="SingleLineHeight"/> when it is drawn.</summary>
    internal float TextVerticalAdjustment => Math.Max(1f, (float)Math.Round(1.5f * ZoomScale));

    // Glyphs with characters that reach the top and the bottom of the font, used to measure where the ink sits.
    private const string InkReferenceText = "Xj_gÅ|";
    private float _topInset = -1;

    /// <summary>Y of the first line's box (selection, search highlight, line highlighter, caret and
    /// hit-testing). The text layout places its baseline at the layout origin, so the box is centered on the
    /// measured ink of the current font. A fixed inset sat too high and cut off descenders like "_" or "j".</summary>
    public float TopInset
    {
        get
        {
            if (NeedsTextFormatUpdate && !_isEnsuringTextFormat)
                EnsureTextFormat();
            if (_topInset < 0)
                _topInset = MeasureTopInset();
            return Math.Max(0, _topInset);
        }
    }

    private float MeasureTopInset()
    {
        float fallback = (float)Math.Round(2f * ZoomScale);
        float lineHeight = SingleLineHeight;
        if (TextFormat == null || lineHeight <= 0)
            return fallback;

        try
        {
            using var inkLayout = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), InkReferenceText, TextFormat, 10000, 10000);
            Rect ink = inkLayout.DrawBounds;
            if (ink.Height <= 0)
                return fallback;

            float inkCenter = (float)(ink.Y + ink.Height / 2);
            float textOffsetY = lineHeight - TextVerticalAdjustment;
            float inset = (float)Math.Round(textOffsetY + inkCenter - lineHeight / 2);
            return Math.Clamp(inset, 0, lineHeight / 2);
        }
        catch
        {
            return fallback;
        }
    }
    public float VerticalSubLineOffset
    {
        get
        {
            if (scrollManager == null || SingleLineHeight <= 0)
                return 0;

            double pixelOffset = scrollManager.OffsetSource?.VerticalOffset ?? (scrollManager.VerticalScroll * scrollManager.DefaultVerticalScrollSensitivity);
            int topRow = IsWordWrapEnabled ? StartVisualRow : NumberOfStartLine;
            float subLine = (float)(pixelOffset - (topRow * SingleLineHeight));
            return (float)Math.Clamp(subLine, 0, Math.Max(0, SingleLineHeight - 0.001f));
        }
    }
    public float GetSelectionTopMargin()
    {
        return TopInset - (LayoutStartRowOffset * SingleLineHeight) - VerticalSubLineOffset;
    }

    /// <summary>Rows of the drawn layout above the viewport. A virtualized line at the top is drawn from its own row
    /// slice, but a normal wrapped line at the top is always laid out completely, even with a virtualized one below it.</summary>
    internal int LayoutStartRowOffset
        => !IsWordWrapEnabled || (IsVirtualizedWrappedLine && (VirtualizedLineIndex < 0 || VirtualizedLineIndex == NumberOfStartLine)) ? 0 : WrappedStartRowOffset;
    public float HorizontalOffset => (float)-scrollManager.HorizontalScroll + HorizontalSlicePixelOffset;
    public int NumberOfStartLine = 0;
    public int NumberOfRenderedLines = 0;
    private string _renderedText = "";
    private bool _renderedTextDirty = false;
    public string RenderedText
    {
        get => _renderedText;
        set
        {
            _renderedText = value;
            _renderedTextDirty = false;
        }
    }

    public bool IsRenderedTextDirty
    {
        get => _renderedTextDirty;
        set => _renderedTextDirty = value;
    }

    public void InvalidateRenderedText()
    {
        _renderedTextDirty = true;
    }

    public string OldRenderedText = null;

    // ── Horizontal virtualization (non-wrap, very long lines) ──────────────────────────
    // Files with pathologically long lines (minified JS/CSS/JSON, JSONL logs) turn every frame into a
    // multi-megabyte string join + text layout, which stutters horizontal scrolling. When any visible line
    // exceeds the threshold we lay out ONLY a sliced window of each visible line instead of the whole line,
    // and record enough offsets to map document positions in and out of that sliced layout for the caret,
    // click hit-testing and selection.
    internal const int HorizontalVirtualizationThreshold = 50_000;
    internal const int HorizontalVirtualizationTotalThreshold = 200_000;
    /// <summary>First document column kept by the current horizontal slice window.</summary>
    public int HorizontalSliceStart { get; private set; }
    /// <summary>Width (in chars) of the horizontal slice window; 0 when not sliced.</summary>
    public int HorizontalSliceLength { get; private set; }
    /// <summary>True while horizontal virtualization is active for the current frame.</summary>
    public bool IsHorizontallyVirtualized { get; private set; }
    /// <summary>Rendered-layout offset of each visible line's text start inside <see cref="DrawnTextLayout"/>
    /// when sliced (indexed by ordinal from <see cref="NumberOfStartLine"/>). Lets selection map a document
    /// (line, char) to a multi-line rendered index in O(1). Rebuilt on every re-slice.</summary>
    private readonly List<int> _renderedLineSlicePrefix = new();
    /// <summary>Measured width of one character in the current font (monospace assumption); falls back to an
    /// estimate until measured.</summary>
    private float _cachedCharWidth;
    internal float CachedCharWidth => _cachedCharWidth > 0 ? _cachedCharWidth : Math.Max(1, zoomManager.ZoomedFontSize * 0.6f);

    // Advance of one character when the font is monospace, measured once per text format; 0 for a proportional
    // font. It lets plain lines be measured by arithmetic instead of building a DirectWrite layout for each.
    private float _monospaceCharWidth = -1;

    internal float MonospaceCharWidth
    {
        get
        {
            EnsureTextFormat();
            if (_monospaceCharWidth < 0 && TextFormat != null)
            {
                float wide = MeasureAdvance("MMMMMMMMMM") / 10;
                float narrow = MeasureAdvance("iiiiiiiiii") / 10;
                _monospaceCharWidth = wide > 0 && Math.Abs(wide - narrow) < 0.01f ? wide : 0;
            }
            return Math.Max(0, _monospaceCharWidth);
        }
    }

    private float MeasureAdvance(string text)
    {
        using var layout = new CanvasTextLayout(CanvasDevice.GetSharedDevice(), text, TextFormat, 0, 0);
        layout.WordWrapping = CanvasWordWrapping.NoWrap;
        return layout.GetCaretPosition(text.Length, false).X;
    }

    /// <summary>Width of <paramref name="line"/> in a monospace font, computed without DirectWrite: printable ASCII
    /// characters and tabs (to the next tab stop). -1 when it can not be computed (proportional font, other characters).</summary>
    internal float GetMonospaceLineWidth(string line)
    {
        float charWidth = MonospaceCharWidth;
        if (charWidth <= 0)
            return -1;

        float tabStop = TextFormat.IncrementalTabStop;
        float x = 0;
        foreach (char c in line)
        {
            if (c == '\t' && tabStop > 0)
                x = (MathF.Floor(x / tabStop + 0.001f) + 1) * tabStop;
            else if (c >= ' ' && c <= '~')
                x += charWidth;
            else
                return -1;
        }
        return x;
    }
    /// <summary>Visible char range covered by the current window's buffered safe zone [start, end); while the
    /// viewport stays inside it the window is reused so small horizontal scrolls don't re-slice.</summary>
    private int _hSliceVisibleStart;
    private int _hSliceVisibleEnd;
    /// <summary>Pixel offset of the slice start. A sliced layout's char 0 is document column
    /// <see cref="HorizontalSliceStart"/>, so adding this to the horizontal draw offset re-aligns it to
    /// document coordinates. 0 when not sliced, which keeps <see cref="HorizontalOffset"/> unchanged.</summary>
    public float HorizontalSlicePixelOffset => IsHorizontallyVirtualized ? HorizontalSliceStart * CachedCharWidth : 0;

    // ── Word wrap (visual-row model) ────────────────────────────────────────────────────
    // In wrap mode a single document line can occupy several visual rows, so the vertical scrollbar, caret
    // and selection all work in "visual-row" space. WrapRowMetrics holds the document-line ↔ visual-row
    // mapping (a prefix sum of per-line row counts) and this renderer feeds it the per-line row measurements.
    /// <summary>First visual row currently scrolled into view (wrap mode).</summary>
    public int StartVisualRow { get; internal set; }
    /// <summary>How many visual rows of the first visible document line are scrolled above the viewport top.</summary>
    public int WrappedStartRowOffset { get; internal set; }
    /// <summary>True when word wrap is enabled (the layout wraps long lines into multiple visual rows).</summary>
    public bool IsWordWrapEnabled => textLayoutManager?.WordWrap == true;
    private readonly WrapRowMetrics wrapMetrics = new();
    private readonly HashSet<int> dirtyWrapLines = new();
    private readonly System.Collections.Generic.Dictionary<int, (CanvasTextLayout layout, string text, float wrapWidth)> _lineLayoutCache = new();
    private const int MaxCachedLineLayouts = 32;

    private int _currentLineLayoutLineIndex = -1;
    private string _currentLineLayoutText = null;
    private float _currentLineLayoutWrapWidth = -1f;
    private bool _currentLineLayoutIsWrapped = false;
    private int _currentLineLayoutSliceStart = -1;
    private int _currentLineLayoutSliceLength = -1;

    public void InvalidateCurrentLineLayout()
    {
        bool inCache = false;
        foreach (var entry in _lineLayoutCache.Values)
        {
            if (entry.layout == CurrentLineTextLayout)
            {
                inCache = true;
                break;
            }
        }
        if (!inCache)
        {
            CurrentLineTextLayout?.Dispose();
        }
        CurrentLineTextLayout = null;
        _currentLineLayoutLineIndex = -1;
        _currentLineLayoutText = null;
        _currentLineLayoutWrapWidth = -1f;
        _currentLineLayoutIsWrapped = false;
        _currentLineLayoutSliceStart = -1;
        _currentLineLayoutSliceLength = -1;
    }

    public void ClearLineLayoutCache()
    {
        foreach (var entry in _lineLayoutCache.Values)
        {
            if (entry.layout != null && entry.layout != CurrentLineTextLayout)
            {
                entry.layout.Dispose();
            }
        }
        _lineLayoutCache.Clear();
    }

    public void InvalidateLineLayout(int lineIndex)
    {
        if (_lineLayoutCache.Remove(lineIndex, out var entry))
        {
            if (entry.layout != null && entry.layout != CurrentLineTextLayout)
                entry.layout.Dispose();
        }
        if (_currentLineLayoutLineIndex == lineIndex)
        {
            InvalidateCurrentLineLayout();
        }
    }

    public void MarkLineWrapDirty(int lineIndex)
    {
        if (lineIndex >= 0 && lineIndex < textManager.LinesCount)
        {
            dirtyWrapLines.Add(lineIndex);
            _renderedTextDirty = true;
            InvalidateLineLayout(lineIndex);
        }
    }

    internal CanvasTextLayout GetOrCreateWrappedLineLayout(CanvasControl canvasText, int lineIndex)
    {
        EnsureTextFormat();
        if (lineIndex < 0 || lineIndex >= textManager.LinesCount)
            return null;

        float wrapWidth = cachedWrapWidth > 1 ? cachedWrapWidth : GetWrapWidth(canvasText);
        string lineText = textManager.GetLineText(lineIndex);

        if (CurrentLineTextLayout != null &&
            _currentLineLayoutLineIndex == lineIndex &&
            _currentLineLayoutIsWrapped &&
            _currentLineLayoutText == lineText &&
            Math.Abs(_currentLineLayoutWrapWidth - wrapWidth) < 0.5f)
        {
            return CurrentLineTextLayout;
        }

        if (_lineLayoutCache.TryGetValue(lineIndex, out var cached))
        {
            if (cached.layout != null &&
                cached.text == lineText &&
                Math.Abs(cached.wrapWidth - wrapWidth) < 0.5f)
            {
                return cached.layout;
            }

            if (cached.layout != null && cached.layout != CurrentLineTextLayout)
                cached.layout.Dispose();
            _lineLayoutCache.Remove(lineIndex);
        }

        if (_lineLayoutCache.Count >= MaxCachedLineLayouts)
        {
            int keyToEvict = -1;
            foreach (var kvp in _lineLayoutCache)
            {
                if (kvp.Value.layout != CurrentLineTextLayout)
                    {
                    keyToEvict = kvp.Key;
                    break;
                }
            }
            if (keyToEvict >= 0 && _lineLayoutCache.Remove(keyToEvict, out var evicted))
            {
                if (evicted.layout != CurrentLineTextLayout)
                    evicted.layout?.Dispose();
            }
        }

        CanvasTextLayout newLayout = CreateWrappedLineTextLayout(canvasText, lineIndex);
        _lineLayoutCache[lineIndex] = (newLayout, lineText, wrapWidth);
        return newLayout;
    }
    private float cachedWrapWidth;
    private bool wrapMetricsDirty = true;
    // Above this many dirty lines a full rebuild is cheaper than many incremental patches.
    private const int IncrementalWrapRemeasureLimit = 64;
    // Above this line length, estimate the wrapped row count instead of laying the whole line out (a
    // multi-megabyte line would otherwise create a giant measurement layout).
    private const int LongLineRowEstimateThreshold = 20_000;
    // Above this line count, whole-document measurement delegates to row-count estimation
    // to avoid UI freezes during window resizing (a wrapping line takes about 0.03ms to measure).
    private const int LargeDocumentWrapEstimateThreshold = 2_000;
    // Lines whose row count is only estimated (large documents). They are measured exactly once they get visible,
    // see EnsureExactWrapRows, because line numbers, caret and selection are placed with these counts.
    private bool[] _estimatedWrapRows = Array.Empty<bool>();

    // ── Wrapped-line virtualization (a single line so long it wraps to more rows than fit) ──────────
    // At/above LongLineRowEstimateThreshold a single wrapped line can span tens of thousands of rows, so
    // laying the whole line out is prohibitive. When such a line is the only visible one we render just the
    // visible slice of its rows (estimated char-per-row grid) and map caret/click within it.
    /// <summary>True when the current frame renders a single very-long wrapped line as a row slice.</summary>
    public bool IsVirtualizedWrappedLine { get; internal set; }
    /// <summary>Line index of the virtualized wrapped line, or -1 when none is virtualized.</summary>
    public int VirtualizedLineIndex { get; internal set; } = -1;
    /// <summary>Rows of the virtualized line materialized this frame.</summary>
    public int VirtualizedWrappedRowsToRender { get; internal set; }
    /// <summary>Document char offset where the rendered row slice starts.</summary>
    public int VirtualizedLineSliceStart { get; internal set; }
    /// <summary>Estimated characters per wrapped row for the virtualized line.</summary>
    public int VirtualizedLineCharsPerRow { get; internal set; }
    private int _virtualizedSliceTextLength = 0;
    // Rows of a second virtualized line that begins below the first one and ends the frame, 0 when there is none
    private int _trailingVirtualizedRows = 0;
    private const int VirtualizedWrappedLinePaddingRows = 2;



    private CursorManager cursorManager;
    private TextManager textManager;
    public int LinesCount => textManager?.LinesCount ?? 0;
    private ScrollManager scrollManager;
    private LineNumberRenderer lineNumberRenderer;
    private TextLayoutManager textLayoutManager;
    private DesignHelper designHelper;
    private Grid scrollGrid;
    private LongestLineManager longestLineManager;
    private SearchManager searchManager;
    private CoreTextControlBox coreTextbox;
    private CanvasUpdateManager canvasUpdateManager;
    private ZoomManager zoomManager;
    private WhitespaceCharactersRenderer invisibleCharactersRenderer;
    private LinkRenderer linkRenderer;
    private LinkHighlightManager linkHighlightManager;

    public void Init(
        CursorManager cursorManager,
        DesignHelper designHelper,
        TextLayoutManager textLayoutManager,
        TextManager textManager,
        ScrollManager scrollManager,
        LineNumberRenderer lineNumberRenderer,
        LongestLineManager longestLineManager,
        CoreTextControlBox textbox,
        SearchManager searchManager,
        CanvasUpdateManager canvasUpdateManager,
        ZoomManager zoomManager,
        WhitespaceCharactersRenderer invisibleCharactersRenderer,
        LinkRenderer linkRenderer,
        LinkHighlightManager linkHighlightManager)
    {
        this.cursorManager = cursorManager;
        this.textManager = textManager;
        this.designHelper = designHelper;
        this.textLayoutManager = textLayoutManager;
        this.scrollManager = scrollManager;
        this.lineNumberRenderer = lineNumberRenderer;
        this.longestLineManager = longestLineManager;
        this.searchManager = searchManager;
        this.coreTextbox = textbox;
        this.scrollGrid = textbox.scrollGrid;
        this.canvasUpdateManager = canvasUpdateManager;
        this.zoomManager = zoomManager;
        this.invisibleCharactersRenderer = invisibleCharactersRenderer;
        this.linkRenderer = linkRenderer;
        this.linkHighlightManager = linkHighlightManager;

        if (coreTextbox?.eventsManager != null)
        {
            coreTextbox.eventsManager.TextChanged += () =>
            {
                MarkLineWrapDirty(cursorManager.LineNumber);
            };
        }
    }

    public void CheckDispose()
    {
        TextFormat?.Dispose();
        DrawnTextLayout?.Dispose();
        ClearLineLayoutCache();
        InvalidateCurrentLineLayout();
        invisibleCharactersRenderer.CheckDispose();
    }

    //Check whether the line is outside the bounds of the visible area. NumberOfRenderedLines can not be used here,
    //it contains buffer lines that are drawn below the viewport.
    public bool OutOfRenderedArea(int line)
    {
        float lineHeight = Math.Max(1, SingleLineHeight);
        if (IsWordWrapEnabled)
            EnsureWrapMetrics(coreTextbox.canvasText);

        double offset = scrollManager.OffsetSource.VerticalOffset;
        double top = GetLineVisualStartRow(line) * (double)lineHeight;
        double bottom = top + GetRenderedVisualRowCount(line, 1) * (double)lineHeight;
        return bottom < offset + lineHeight - 0.5 || top + lineHeight > offset + VisibleTextHeight + 0.5;
    }

    /// <summary>Height of the text area, with fallbacks for a control that was not laid out yet.</summary>
    internal float ViewportHeight
    {
        get
        {
            if (coreTextbox?.canvasText != null && coreTextbox.canvasText.ActualHeight > 10)
                return (float)coreTextbox.canvasText.ActualHeight;
            if (coreTextbox != null && coreTextbox.ActualHeight > 10)
                return (float)coreTextbox.ActualHeight;
            return scrollGrid != null && scrollGrid.ActualHeight > 10 ? (float)scrollGrid.ActualHeight : 600f;
        }
    }

    /// <summary>The part of the viewport that rows are placed in, the first one starts at <see cref="TopInset"/>.</summary>
    internal float VisibleTextHeight => Math.Max(SingleLineHeight, ViewportHeight - TopInset);

    /// <summary>Number of rows that fit completely into the viewport. Scrolling and paging have to use this one,
    /// <see cref="NumberOfRenderedLines"/> also counts the buffer lines below the viewport.</summary>
    internal int FullyVisibleRows => Math.Max(1, (int)(VisibleTextHeight / Math.Max(1, SingleLineHeight)));

    /// <summary>Scroll range for the current text, in scrollbar units.</summary>
    internal double GetVerticalScrollMaximum()
    {
        int rows = IsWordWrapEnabled ? wrapMetrics.TotalVisualRows + WrappedBottomBufferRows : textManager.LinesCount + 1;
        return Math.Max(0, (rows * (double)SingleLineHeight - ViewportHeight) / scrollManager.DefaultVerticalScrollSensitivity);
    }

    /// <summary>Visual row of a document position, independent of what is currently drawn.</summary>
    internal int GetVisualRowOfPosition(CanvasControl canvasText, int lineIndex, int characterPosition)
    {
        if (!IsWordWrapEnabled)
            return lineIndex;

        EnsureWrapMetrics(canvasText);
        int startRow = GetLineVisualStartRow(lineIndex);
        characterPosition = Math.Clamp(characterPosition, 0, textManager.GetLineLength(lineIndex));
        if (ShouldVirtualizeWrappedLine(lineIndex))
            return startRow + characterPosition / Math.Max(1, EstimateWrappedCharsPerRow(canvasText));

        CanvasTextLayout layout = GetOrCreateWrappedLineLayout(canvasText, lineIndex);
        if (layout == null)
            return startRow;

        float baseRowY = layout.GetCaretPosition(0, false).Y;
        var caret = GetWrappedCaretPosition(layout, characterPosition, false);
        return startRow + Math.Max(0, (int)Math.Round((caret.Y - baseRowY) / Math.Max(1, SingleLineHeight)));
    }

    /// <summary>Large documents start with estimated row counts. Measures the lines that can be on screen together
    /// with <paramref name="lineIndex"/>, so a scroll target calculated from them is exact.</summary>
    internal void EnsureExactWrapRowsAround(CanvasControl canvasText, int lineIndex)
    {
        if (!IsWordWrapEnabled)
            return;

        EnsureWrapMetrics(canvasText);
        int rows = FullyVisibleRows;
        int last = Math.Min(textManager.LinesCount - 1, lineIndex + rows);
        for (int i = Math.Max(0, lineIndex - rows); i <= last; i++)
            EnsureExactWrapRows(canvasText, i, 1);
    }

    /// <summary>Measures estimated lines from the first visible one on. Lines above stay as they are, so the view does not move.</summary>
    internal void EnsureExactVisibleWrapRows(CanvasControl canvasText)
    {
        if (!IsWordWrapEnabled)
            return;

        EnsureWrapMetrics(canvasText);
        int row = GetStartVisualRowFromScroll();
        int line = GetDocumentLineFromVisualRow(row);
        int rowsIntoLine = Math.Max(0, row - GetLineVisualStartRow(line));
        EnsureExactWrapRows(canvasText, line, GetVisibleVisualRowCount(canvasText, 2) + rowsIntoLine);
    }

    public void UpdateCurrentLineTextLayout(CanvasControl canvasText)
    {
        if (cursorManager.LineNumber >= textManager.LinesCount || cursorManager.LineNumber < 0)
        {
            InvalidateCurrentLineLayout();
            return;
        }

        EnsureTextFormat();
        if (IsWordWrapEnabled)
            EnsureWrapMetrics(canvasText);

        float wrapWidth = GetWrapWidth(canvasText);
        string currentLineText = textManager.GetLineText(cursorManager.LineNumber);
        bool shouldVirtualize = ShouldVirtualizeWrappedLine(cursorManager.LineNumber);
        (int sliceStartChar, int sliceRows) = shouldVirtualize ? GetVirtualizedRowSlice(canvasText, cursorManager.LineNumber) : (0, 0);

        // Check if current cached layout is still valid
        if (CurrentLineTextLayout != null &&
            !NeedsTextFormatUpdate &&
            !_renderedTextDirty &&
            _currentLineLayoutLineIndex == cursorManager.LineNumber &&
            _currentLineLayoutIsWrapped == IsWordWrapEnabled &&
            _currentLineLayoutText == currentLineText &&
            (!IsWordWrapEnabled || Math.Abs(_currentLineLayoutWrapWidth - wrapWidth) < 0.5f) &&
            (!shouldVirtualize || (_currentLineLayoutSliceStart == sliceStartChar && _currentLineLayoutSliceLength == sliceRows)) &&
            (IsWordWrapEnabled || (!IsHorizontallyVirtualized && _currentLineLayoutSliceStart == -1) ||
             (IsHorizontallyVirtualized && _currentLineLayoutSliceStart == HorizontalSliceStart && _currentLineLayoutSliceLength == HorizontalSliceLength)))
        {
            return;
        }

        // A very-long wrapped line backs its caret/click with a virtualized row-slice layout
        if (shouldVirtualize)
        {
            InvalidateCurrentLineLayout();
            //Only the first visible line can start at the scrolled row. For every other line the state of the drawn
            //frame has to stay as it is, otherwise the text and the selection are mapped to the wrong line.
            if (cursorManager.LineNumber == NumberOfStartLine && (_renderedTextDirty || !IsVirtualizedWrappedLine))
            {
                BuildVirtualizedWrappedLineRenderData(canvasText, cursorManager.LineNumber);
                (sliceStartChar, sliceRows) = GetVirtualizedRowSlice(canvasText, cursorManager.LineNumber);
            }

            var sliceBuilder = new StringBuilder();
            AppendRowSlice(sliceBuilder, currentLineText, EstimateWrappedCharsPerRow(canvasText), sliceStartChar, sliceRows);

            CurrentLineTextLayout = textLayoutManager.CreateTextLayout(
                canvasText,
                TextFormat,
                sliceBuilder.ToString(),
                GetWrapWidth(canvasText),
                (float)Math.Max(canvasText.Size.Height, (sliceRows + 1) * Math.Max(1, SingleLineHeight)));
            _currentLineLayoutLineIndex = cursorManager.LineNumber;
            _currentLineLayoutText = currentLineText;
            _currentLineLayoutWrapWidth = wrapWidth;
            _currentLineLayoutIsWrapped = true;
            _currentLineLayoutSliceStart = sliceStartChar;
            _currentLineLayoutSliceLength = sliceRows;
            return;
        }

        if (IsWordWrapEnabled)
        {
            CanvasTextLayout cachedLayout = GetOrCreateWrappedLineLayout(canvasText, cursorManager.LineNumber);
            if (CurrentLineTextLayout != cachedLayout)
            {
                bool oldInCache = false;
                foreach (var entry in _lineLayoutCache.Values)
                {
                    if (entry.layout == CurrentLineTextLayout)
                    {
                        oldInCache = true;
                        break;
                    }
                }
                if (!oldInCache)
                    CurrentLineTextLayout?.Dispose();

                CurrentLineTextLayout = cachedLayout;
            }
            _currentLineLayoutLineIndex = cursorManager.LineNumber;
            _currentLineLayoutText = currentLineText;
            _currentLineLayoutWrapWidth = wrapWidth;
            _currentLineLayoutIsWrapped = true;
            return;
        }

        // Non-wrapped mode
        InvalidateCurrentLineLayout();
        string lineText = currentLineText + "|";

        // Slice the current line to the SAME horizontal window as the main text (non-wrap only) so the caret
        // and click hit-testing line up with the sliced layout: the caret's rendered index is
        // (documentChar - HorizontalSliceStart) and its x adds HorizontalSlicePixelOffset. A window computed
        // independently here would misplace the caret.
        int sliceStartVal = -1;
        int sliceLenVal = -1;
        if (IsHorizontallyVirtualized && !IsWordWrapEnabled && HorizontalSliceLength > 0)
        {
            int sliceStart = Math.Min(HorizontalSliceStart, lineText.Length);
            int len = Math.Min(HorizontalSliceLength, lineText.Length - sliceStart);
            lineText = len > 0 ? lineText.Substring(sliceStart, len) : string.Empty;
            sliceStartVal = HorizontalSliceStart;
            sliceLenVal = HorizontalSliceLength;
        }

        CurrentLineTextLayout = textLayoutManager.CreateTextLayout(
            canvasText,
            TextFormat,
            lineText,
            canvasText.Size);
        _currentLineLayoutLineIndex = cursorManager.LineNumber;
        _currentLineLayoutText = currentLineText;
        _currentLineLayoutWrapWidth = wrapWidth;
        _currentLineLayoutIsWrapped = false;
        _currentLineLayoutSliceStart = sliceStartVal;
        _currentLineLayoutSliceLength = sliceLenVal;
    }

    private bool IsVirtualizedFrameLine(int lineIndex)
        => IsVirtualizedWrappedLine && lineIndex == (VirtualizedLineIndex >= 0 ? VirtualizedLineIndex : NumberOfStartLine);

    /// <summary>First character and number of rows that the layout of a virtualized line contains.</summary>
    private (int startChar, int rows) GetVirtualizedRowSlice(CanvasControl canvasText, int lineIndex)
    {
        if (IsVirtualizedFrameLine(lineIndex))
            return (VirtualizedLineSliceStart, VirtualizedWrappedRowsToRender);
        return (0, _trailingVirtualizedRows > 0 ? _trailingVirtualizedRows : GetVisibleVisualRowCount(canvasText, VirtualizedWrappedLinePaddingRows));
    }

    /// <summary>Appends rows of a very long line on the estimated char-per-row grid. Returns the number of rows.</summary>
    private int AppendRowSlice(StringBuilder builder, string lineText, int charsPerRow, int startChar, int maxRows)
    {
        int rows = 0;
        for (int offset = startChar; rows < maxRows && offset < lineText.Length; offset += charsPerRow, rows++)
        {
            if (rows > 0)
                builder.Append(textManager.NewLineCharacter);
            builder.Append(lineText, offset, Math.Min(charsPerRow, lineText.Length - offset));
        }
        return Math.Max(1, rows);
    }

    // ── Horizontal virtualization helpers ──────────────────────────────────────────────

    /// <summary>Rendered index (inside the current line's sliced layout) for a document column, clamped to
    /// this line's sliced length. When not sliced the rendered index equals the document column, so the
    /// caret/click paths can call this unconditionally.</summary>
    public int GetRenderedCharacterIndexForDocumentCharacter(int lineIndex, int characterPosition)
    {
        // Virtualized wrapped line: the layout is a row slice on an estimated char-per-row grid, so map the
        // document column into that grid (row * (charsPerRow + newline) + column). -1 = outside the slice.
        int vLine = VirtualizedLineIndex >= 0 ? VirtualizedLineIndex : NumberOfStartLine;
        if (IsVirtualizedWrappedLine && lineIndex == vLine && VirtualizedLineCharsPerRow > 0)
        {
            int relative = characterPosition - VirtualizedLineSliceStart;
            if (relative < 0)
                return -1;
            int maxDocumentChars = VirtualizedWrappedRowsToRender * VirtualizedLineCharsPerRow;
            if (relative > maxDocumentChars)
                return -1;
            int row = Math.Min(relative / VirtualizedLineCharsPerRow, Math.Max(0, VirtualizedWrappedRowsToRender - 1));
            return relative + row * textManager.NewLineCharacter.Length;
        }
        if (ShouldVirtualizeWrappedLine(lineIndex))
        {
            int charsPerRow = EstimateWrappedCharsPerRow(coreTextbox.canvasText);
            int rows = GetVirtualizedRowSlice(coreTextbox.canvasText, lineIndex).rows;
            if (characterPosition > rows * charsPerRow)
                return -1;
            return characterPosition + Math.Min(characterPosition / charsPerRow, rows - 1) * textManager.NewLineCharacter.Length;
        }
        if (IsHorizontallyVirtualized)
            return HorizontalSliceMath.RenderedIndexForColumn(characterPosition, HorizontalSliceStart, SlicedLineLength(lineIndex));
        return characterPosition;
    }

    /// <summary>Document column for a rendered index inside the current line's sliced layout, clamped to the
    /// document line length (or line length + 1 when allowNewline is true). When not sliced the document column equals the rendered index.</summary>
    public int GetDocumentCharacterIndexFromRenderedIndex(int lineIndex, int renderedIndex, bool allowNewline = false)
    {
        int maxLen = textManager.GetLineLength(lineIndex) + (allowNewline && lineIndex < textManager.LinesCount - 1 ? 1 : 0);
        int vLine = VirtualizedLineIndex >= 0 ? VirtualizedLineIndex : NumberOfStartLine;
        if (IsVirtualizedWrappedLine && lineIndex == vLine && VirtualizedLineCharsPerRow > 0)
        {
            int rowStride = VirtualizedLineCharsPerRow + textManager.NewLineCharacter.Length;
            int row = Math.Max(0, renderedIndex / rowStride);
            int column = Math.Clamp(renderedIndex % rowStride, 0, VirtualizedLineCharsPerRow);
            int characterPosition = VirtualizedLineSliceStart + row * VirtualizedLineCharsPerRow + column;
            return Math.Clamp(characterPosition, 0, maxLen);
        }
        if (ShouldVirtualizeWrappedLine(lineIndex))
        {
            int charsPerRow = EstimateWrappedCharsPerRow(coreTextbox.canvasText);
            int rowStride = charsPerRow + textManager.NewLineCharacter.Length;
            return Math.Clamp(renderedIndex / rowStride * charsPerRow + Math.Min(renderedIndex % rowStride, charsPerRow), 0, maxLen);
        }
        if (IsHorizontallyVirtualized)
            return Math.Clamp(renderedIndex + HorizontalSliceStart, 0, maxLen);
        return Math.Clamp(renderedIndex, 0, maxLen);
    }

    /// <summary>Chars line <paramref name="lineIndex"/> contributes to the current slice: its length past
    /// <see cref="HorizontalSliceStart"/>, capped at the window width. 0 when the line ends before the
    /// window (nothing of it is visible at this scroll position).</summary>
    private int SlicedLineLength(int lineIndex)
    {
        if (HorizontalSliceLength <= 0 || lineIndex < 0 || lineIndex >= textManager.LinesCount)
            return 0;
        return HorizontalSliceMath.SlicedLineLength(textManager.GetLineLength(lineIndex), HorizontalSliceStart, HorizontalSliceLength);
    }

    /// <summary>Maps a document position (line, char) to its character index inside the multi-line sliced
    /// <see cref="DrawnTextLayout"/> via the per-line prefix offsets built by
    /// <see cref="BuildHorizontallySlicedText"/>. Returns -1 when the line is outside the rendered range.
    /// Used by selection rendering, which can span multiple rendered lines.</summary>
    public int GetRenderedLayoutIndexForDocument(int lineIndex, int characterPosition)
    {
        int ordinal = lineIndex - NumberOfStartLine;
        if (ordinal < 0 || ordinal >= _renderedLineSlicePrefix.Count)
            return -1;
        int inLine = HorizontalSliceMath.RenderedIndexForColumn(characterPosition, HorizontalSliceStart, SlicedLineLength(lineIndex));
        return _renderedLineSlicePrefix[ordinal] + inLine;
    }

    /// <summary>Maps a document character position inside a virtualized wrapped line to its character index
    /// inside <see cref="DrawnTextLayout"/> via row-stride arithmetic. Clamps to slice bounds.</summary>
    public int GetRenderedLayoutIndexForVirtualizedWrappedLine(int characterPosition)
        => GetRenderedLayoutIndexForVirtualizedWrappedLine(VirtualizedLineIndex >= 0 ? VirtualizedLineIndex : NumberOfStartLine, characterPosition);

    /// <summary>Maps a document position (lineIndex, characterPosition) in a frame containing a virtualized
    /// wrapped line to its character index inside <see cref="DrawnTextLayout"/>, correctly handling preceding
    /// lines, row-stride slicing on the virtual line, and clamping.</summary>
    public int GetRenderedLayoutIndexForVirtualizedWrappedLine(int lineIndex, int characterPosition)
    {
        if (!IsVirtualizedWrappedLine || VirtualizedLineCharsPerRow <= 0)
            return -1;

        int vLine = VirtualizedLineIndex >= 0 ? VirtualizedLineIndex : NumberOfStartLine;
        int newlineLen = textManager.NewLineCharacter.Length;
        int renderedTextLen = RenderedText?.Length ?? 0;

        if (lineIndex < NumberOfStartLine)
            return 0;

        if (lineIndex < vLine)
        {
            int prefix = 0;
            for (int i = NumberOfStartLine; i < lineIndex && i < textManager.LinesCount; i++)
            {
                prefix += textManager.GetLineLength(i) + newlineLen;
            }
            int inLine = Math.Clamp(characterPosition, 0, textManager.GetLineLength(lineIndex));
            return Math.Clamp(prefix + inLine, 0, renderedTextLen);
        }
        else if (lineIndex == vLine)
        {
            int prefix = 0;
            for (int i = NumberOfStartLine; i < vLine && i < textManager.LinesCount; i++)
            {
                prefix += textManager.GetLineLength(i) + newlineLen;
            }

            int lineLen = textManager.GetLineLength(vLine);
            int clampedChar = Math.Clamp(characterPosition, 0, lineLen);
            int offsetInSlice = clampedChar - VirtualizedLineSliceStart;
            if (offsetInSlice <= 0)
                return Math.Clamp(prefix, 0, renderedTextLen);

            if (VirtualizedWrappedRowsToRender > 0)
            {
                int maxSliceChars = VirtualizedWrappedRowsToRender * VirtualizedLineCharsPerRow;
                if (offsetInSlice > maxSliceChars)
                    offsetInSlice = maxSliceChars;
            }

            int row = offsetInSlice / VirtualizedLineCharsPerRow;
            int col = offsetInSlice % VirtualizedLineCharsPerRow;
            int rowStride = VirtualizedLineCharsPerRow + newlineLen;
            int indexInVirtual = row * rowStride + col;
            return Math.Clamp(prefix + indexInVirtual, 0, renderedTextLen);
        }
        else
        {
            int offset = _virtualizedSliceTextLength;
            for (int i = vLine + 1; i < lineIndex && i < textManager.LinesCount; i++)
            {
                offset += newlineLen + textManager.GetLineLength(i);
            }
            int inLine = Math.Clamp(characterPosition, 0, textManager.GetLineLength(lineIndex));
            if (_trailingVirtualizedRows > 0 && ShouldVirtualizeWrappedLine(lineIndex))
                inLine += inLine / VirtualizedLineCharsPerRow * newlineLen;
            offset += newlineLen + inLine;
            return Math.Clamp(offset, 0, renderedTextLen);
        }
    }

    /// <summary>Decides whether to horizontally virtualize this frame and, if so, the slice window
    /// [<paramref name="sliceStart"/>, sliceStart + <paramref name="sliceLen"/>). Only triggers when at least
    /// one visible line exceeds <see cref="HorizontalVirtualizationThreshold"/>, so ordinary files keep the
    /// normal (untouched) render path. Reuses the previous window while the viewport stays inside its
    /// buffered safe zone so small horizontal scrolls don't re-slice.</summary>
    private bool ShouldHorizontallySlice(CanvasControl canvasText, out int sliceStart, out int sliceLen)
    {
        sliceStart = 0;
        sliceLen = 0;
        if (NumberOfRenderedLines <= 0)
            return false;

        int end = Math.Min(NumberOfStartLine + NumberOfRenderedLines, textManager.LinesCount);
        int maxLen = 0;
        long totalLength = 0;
        for (int i = NumberOfStartLine; i < end; i++)
        {
            int len = textManager.GetLineLength(i);
            totalLength += len;
            if (len > maxLen)
                maxLen = len;
        }
        if (maxLen <= HorizontalVirtualizationThreshold && (totalLength <= HorizontalVirtualizationTotalThreshold || !VisibleLinesArePlain(end)))
            return false;

        float charWidth = CachedCharWidth;
        float viewportWidth = (float)canvasText.Size.Width;
        float hScroll = (float)scrollManager.HorizontalScroll;
        (int visibleStartChar, int visibleEndChar) = HorizontalSliceMath.VisibleCharRange(hScroll, viewportWidth, charWidth);

        // Reuse the current window while the viewport is still inside its buffered safe zone.
        if (IsHorizontallyVirtualized && HorizontalSliceLength > 0
            && HorizontalSliceMath.CanReuseWindow(visibleStartChar, visibleEndChar, _hSliceVisibleStart, _hSliceVisibleEnd))
        {
            sliceStart = HorizontalSliceStart;
            sliceLen = HorizontalSliceLength;
            return true;
        }

        (sliceStart, sliceLen, _hSliceVisibleStart, _hSliceVisibleEnd) = HorizontalSliceMath.ComputeWindow(visibleStartChar, visibleEndChar);
        return true;
    }

    // Many long lines together are as expensive as a single very long one. The slice is placed by column, which is only
    // exact for a monospace font without tabs and wide characters, so for a line below the limit that is required.
    private bool VisibleLinesArePlain(int end)
    {
        if (MonospaceCharWidth <= 0)
            return false;
        for (int i = NumberOfStartLine; i < end; i++)
        {
            if (textManager.GetLineText(i).AsSpan().ContainsAnyExceptInRange(' ', '~'))
                return false;
        }
        return true;
    }

    /// <summary>Builds the visible text with every line sliced to the same horizontal window, joined with the
    /// newline character, and (re)builds <see cref="_renderedLineSlicePrefix"/> so document positions can be
    /// mapped back into the resulting layout. Never materializes a full (multi-megabyte) line.</summary>
    private string BuildHorizontallySlicedText(int sliceStart, int sliceLen)
    {
        _renderedLineSlicePrefix.Clear();
        string newline = textManager.NewLineCharacter;
        int newlineLen = newline.Length;
        int end = Math.Min(NumberOfStartLine + NumberOfRenderedLines, textManager.LinesCount);

        int capacity = Math.Min(Math.Max(1, NumberOfRenderedLines) * (sliceLen + newlineLen), 1 << 21);
        var builder = new StringBuilder(capacity);
        int offset = 0;
        bool first = true;
        for (int i = NumberOfStartLine; i < end; i++)
        {
            if (!first)
            {
                builder.Append(newline);
                offset += newlineLen;
            }
            first = false;

            _renderedLineSlicePrefix.Add(offset); // rendered-layout offset of this line's text start

            string lineText = textManager.GetLineText(i);
            if (lineText.Length > sliceStart)
            {
                int len = Math.Min(sliceLen, lineText.Length - sliceStart);
                builder.Append(lineText, sliceStart, len);
                offset += len;
            }
        }
        return builder.ToString();
    }

    // ── Word-wrap visual-row metrics ─────────────────────────────────────────────────────

    private float GetWrapWidth(CanvasControl canvasText)
    {
        if (canvasText != null && canvasText.ActualWidth > 10)
            return (float)canvasText.ActualWidth;
        if (coreTextbox != null && coreTextbox.ActualWidth > 10)
            return (float)coreTextbox.ActualWidth;
        if (coreTextbox != null && coreTextbox.Width > 10)
            return (float)coreTextbox.Width;
        if (canvasText != null && canvasText.Width > 10)
            return (float)canvasText.Width;
        return 800f;
    }

    /// <summary>Forces a full wrap-metrics rebuild on the next <see cref="EnsureWrapMetrics"/>.</summary>
    public void InvalidateWrapMetrics()
    {
        wrapMetricsDirty = true;
        _renderedTextDirty = true;
        dirtyWrapLines.Clear();
        ClearLineLayoutCache();
        InvalidateCurrentLineLayout();
    }

    /// <summary>Ensures the document-line ↔ visual-row mapping is current for the wrap width. Rebuilds on a
    /// width change or when the line count changed; otherwise re-measures dirty lines incrementally.</summary>
    public void EnsureWrapMetrics(CanvasControl canvasText)
    {
        EnsureTextFormat();
        if (!IsWordWrapEnabled || canvasText == null || TextFormat == null)
            return;

        float wrapWidth = GetWrapWidth(canvasText);
        if (Math.Abs(cachedWrapWidth - wrapWidth) >= 0.5f)
        {
            cachedWrapWidth = wrapWidth;
            wrapMetricsDirty = true;
            NeedsUpdateTextLayout = true;
            lineNumberRenderer.NeedsUpdateLineNumbers();
            ClearLineLayoutCache();
            InvalidateCurrentLineLayout();
        }

        if (wrapMetricsDirty || !wrapMetrics.IsValidFor(textManager.LinesCount))
        {
            RebuildWrapMetrics(canvasText);
            dirtyWrapLines.Clear();
            ClearLineLayoutCache();
            InvalidateCurrentLineLayout();
            return;
        }

        if (dirtyWrapLines.Count > 0)
        {
            int charsPerRow = EstimateWrappedCharsPerRow(canvasText);
            bool isLargeDoc = textManager.LinesCount >= LargeDocumentWrapEstimateThreshold;

            bool patched = wrapMetrics.ApplyIncremental(
                textManager.LinesCount, dirtyWrapLines, dirtyWrapLines.Count, IncrementalWrapRemeasureLimit,
                i => MeasureWrappedRowCount(canvasText, i, charsPerRow, isLargeDoc));
            if (patched)
            {
                foreach (int line in dirtyWrapLines)
                {
                    if (line < _measuredLines.Length && line < textManager.LinesCount)
                        _measuredLines[line] = textManager.GetLineText(line);
                }
            }
            else
            {
                RebuildWrapMetrics(canvasText);
                ClearLineLayoutCache();
                InvalidateCurrentLineLayout();
            }
            dirtyWrapLines.Clear();
        }
    }

    // The lines the current row counts belong to, and what they were measured with. An edit leaves all other lines as the
    // same string objects, so a rebuild after an inserted or removed line only has to measure the lines that changed.
    private string[] _measuredLines = Array.Empty<string>();
    private (CanvasTextFormat format, float wrapWidth, int charsPerRow) _measuredWith;

    private void RebuildWrapMetrics(CanvasControl canvasText)
    {
        int lineCount = textManager.LinesCount;
        int charsPerRow = EstimateWrappedCharsPerRow(canvasText);
        bool isLargeDoc = lineCount >= LargeDocumentWrapEstimateThreshold;

        var measureWith = (TextFormat, cachedWrapWidth, charsPerRow);
        string[] oldLines = _measuredWith == measureWith && wrapMetrics.IsValidFor(_measuredLines.Length) ? _measuredLines : Array.Empty<string>();
        bool[] oldEstimated = _estimatedWrapRows;
        var oldRows = new int[oldLines.Length];
        for (int i = 0; i < oldRows.Length; i++)
            oldRows[i] = wrapMetrics.GetRowCount(i);

        string[] newLines = textManager.totalLines.Span.ToArray();
        int sameAtStart = 0;
        int maxSame = Math.Min(oldLines.Length, newLines.Length);
        while (sameAtStart < maxSame && ReferenceEquals(oldLines[sameAtStart], newLines[sameAtStart]))
            sameAtStart++;
        int moved = newLines.Length - oldLines.Length;
        int sameAtEnd = 0;
        while (sameAtEnd < maxSame - sameAtStart && ReferenceEquals(oldLines[^(sameAtEnd + 1)], newLines[^(sameAtEnd + 1)]))
            sameAtEnd++;

        _estimatedWrapRows = new bool[lineCount];
        wrapMetrics.Rebuild(lineCount, i =>
        {
            int old = i < newLines.Length - sameAtEnd ? i : i - moved;
            if (old < oldLines.Length && ReferenceEquals(oldLines[old], newLines[i]))
            {
                _estimatedWrapRows[i] = old < oldEstimated.Length && oldEstimated[old];
                return oldRows[old];
            }
            return MeasureWrappedRowCount(canvasText, i, charsPerRow, isLargeDoc);
        });

        _measuredLines = newLines;
        _measuredWith = measureWith;
        wrapMetricsDirty = false;
    }

    private static bool MayContainWideOrSpecialCharacters(string text)
    {
        if (string.IsNullOrEmpty(text))
            return false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c > 127 || c == '\t' || char.IsSurrogate(c))
                return true;
        }
        return false;
    }

    private int MeasureWrappedRowCount(CanvasControl canvasText, int lineIndex, int charsPerRow = 0, bool isLargeDoc = false)
    {
        if (lineIndex < 0 || lineIndex >= textManager.LinesCount)
            return 1;

        int lineLength = textManager.GetLineLength(lineIndex);
        if (lineLength == 0)
            return 1;

        if (charsPerRow <= 0)
            charsPerRow = EstimateWrappedCharsPerRow(canvasText);

        string lineText = textManager.GetLineText(lineIndex);
        SetWrapRowsEstimated(lineIndex, false);

        // Fast path: for pure ASCII text without tabs in monospace fonts, if the line length is
        // <= charsPerRow, it is mathematically impossible for the line to wrap.
        // Emojis, surrogates, wide CJK characters or tabs take more space and must be measured.
        if (lineLength <= charsPerRow && !MayContainWideOrSpecialCharacters(lineText))
            return 1;

        // Very long lines are rendered on an estimated char-per-row grid (wrapped-line virtualization), so the
        // estimate is what is drawn.
        if (lineLength >= LongLineRowEstimateThreshold)
            return EstimateWrappedRowCount(canvasText, lineLength, charsPerRow);

        // Indentation tabs are the usual reason a short line gets here. In a monospace font a line of plain characters
        // and tabs is measured by arithmetic, only lines that really wrap need a layout. One character of margin keeps
        // lines right at the edge on the measured path.
        float fitWidth = (cachedWrapWidth > 1 ? cachedWrapWidth : GetWrapWidth(canvasText)) - MonospaceCharWidth;
        float monospaceWidth = GetMonospaceLineWidth(lineText);
        if (monospaceWidth >= 0 && monospaceWidth <= fitWidth)
            return 1;

        // Measuring every wrapping line of a huge document would freeze resizing, so they start as an estimate
        if (isLargeDoc)
        {
            SetWrapRowsEstimated(lineIndex, true);
            return EstimateWrappedRowCount(canvasText, lineLength, charsPerRow);
        }

        return MeasureWrappedRowCountWithLayout(canvasText, lineText);
    }

    private void SetWrapRowsEstimated(int lineIndex, bool estimated)
    {
        if (lineIndex >= 0 && lineIndex < _estimatedWrapRows.Length)
            _estimatedWrapRows[lineIndex] = estimated;
    }

    /// <summary>Measures the estimated lines from <paramref name="startLine"/> on exactly, until they cover
    /// <paramref name="rowsToCover"/> visual rows. Returns true when a row count changed.</summary>
    internal bool EnsureExactWrapRows(CanvasControl canvasText, int startLine, int rowsToCover)
    {
        bool changed = false;
        int lineCount = textManager.LinesCount;
        for (int i = Math.Max(0, startLine); i < lineCount && rowsToCover > 0; i++)
        {
            if (i < _estimatedWrapRows.Length && _estimatedWrapRows[i])
            {
                _estimatedWrapRows[i] = false;
                int rows = MeasureWrappedRowCountWithLayout(canvasText, textManager.GetLineText(i));
                changed |= wrapMetrics.SetRowCount(i, rows, lineCount) != 0;
            }
            rowsToCover -= GetWrappedRowCount(i);
        }
        return changed;
    }

    /// <summary>Visual rows of a line measured with a DirectWrite layout at the current wrap width.</summary>
    internal int MeasureWrappedRowCountWithLayout(CanvasControl canvasText, string lineText)
    {
        float singleLineHeight = Math.Max(1, SingleLineHeight);
        float wrapWidth = cachedWrapWidth > 1 ? cachedWrapWidth : GetWrapWidth(canvasText);
        float layoutHeight = Math.Max(singleLineHeight, (lineText.Length + 1) * singleLineHeight);
        using CanvasTextLayout lineLayout = textLayoutManager.CreateTextLayout(canvasText, TextFormat, lineText, wrapWidth, layoutHeight);
        // Avoid CanvasTextLayout.LineMetrics (CanvasLineMetrics is non-blittable and throws
        // NotSupportedException on newer .NET). Also avoid lineLayout.LayoutBounds.Height / singleLineHeight
        // because DirectWrite LayoutBounds.Height reflects font ascent/descent leading rather than LineSpacing,
        // which rounds up and incorrectly measures 1-row lines as 2 rows.
        // The distance between the last character's caret Y and the first character's caret Y is an exact
        // multiple of SingleLineHeight (LineSpacing).
        float baseRowY = lineLayout.GetCaretPosition(0, false).Y;
        float endRowY = lineLayout.GetCaretPosition(lineText.Length, false).Y;
        if (lineText.Length > 0)
        {
            float lastCharTrailingY = lineLayout.GetCaretPosition(lineText.Length - 1, true).Y;
            if (lastCharTrailingY > endRowY)
                endRowY = lastCharTrailingY;
        }

        int rowCountFromCaret = 1 + (int)Math.Round(Math.Max(0, endRowY - baseRowY) / singleLineHeight);
        int rowCountFromBounds = Math.Max(1, (int)Math.Round(lineLayout.LayoutBounds.Height / singleLineHeight));
        int rowCount = Math.Max(rowCountFromCaret, rowCountFromBounds);

        // Trailing whitespace hangs past the wrap width instead of wrapping, so the spaces that overflow the last
        // row still need their own visual rows for the caret to step through.
        int hangingRows = WrapGeometry.CalculateHangingRows(lineLayout.GetCaretPosition(lineText.Length, false).X, wrapWidth);
        return Math.Max(1, rowCount) + hangingRows;
    }

    /// <summary>Wrap width the current-line layouts are built with, or 0 when word wrap is off.</summary>
    public float WrapLayoutWidth => IsWordWrapEnabled && cachedWrapWidth > 1 ? cachedWrapWidth : 0;

    /// <summary>
    /// Caret of a character in a wrapped layout, with hanging trailing whitespace folded onto its visual row
    /// (see <see cref="WrapGeometry.MapHangingCaret"/>). Identical to <c>layout.GetCaretPosition</c> when word wrap is off.
    /// </summary>
    public System.Numerics.Vector2 GetWrappedCaretPosition(CanvasTextLayout layout, int index, bool trailing)
    {
        var caret = layout.GetCaretPosition(index, trailing);
        float wrapWidth = WrapLayoutWidth;
        if (wrapWidth <= 0)
            return caret;
        var mapped = WrapGeometry.MapHangingCaret(caret.X, caret.Y, wrapWidth, Math.Max(1, SingleLineHeight));
        return new System.Numerics.Vector2(mapped.X, mapped.Y);
    }

    /// <summary>
    /// Character index to place the caret at when a vertical move or click lands on a visual row made only of hanging
    /// trailing whitespace (rows that DirectWrite's hit test cannot address). Returns false for every other row, so the
    /// caller keeps its normal hit test. The character whose mapped caret is nearest <paramref name="x"/> on that row wins.
    /// </summary>
    public bool TryFindHangingIndexOnRow(CanvasTextLayout layout, int lineLength, int row, float x, out int index)
    {
        index = 0;
        float wrapWidth = WrapLayoutWidth;
        if (wrapWidth <= 0 || layout == null || lineLength <= 0 || row <= 0)
            return false;
        if (layout.GetCaretPosition(lineLength, false).X <= wrapWidth)
            return false;

        float singleLineHeight = Math.Max(1, SingleLineHeight);
        float rawTopY = layout.GetCaretPosition(0, false).Y;

        // First caret position past the wrap width; the character before it may straddle the edge and is the hang's anchor.
        int first = lineLength;
        while (first > 0 && layout.GetCaretPosition(first - 1, false).X > wrapWidth)
            first--;
        int anchor = Math.Max(0, first - 1);

        // Rows up to and including the anchor's row are real text rows that DirectWrite hit-tests correctly.
        int anchorRow = (int)Math.Round((layout.GetCaretPosition(anchor, false).Y - rawTopY) / singleLineHeight);
        if (row <= anchorRow)
            return false;

        bool found = false;
        float bestDistance = float.MaxValue;
        for (int p = anchor; p <= lineLength; p++)
        {
            var raw = layout.GetCaretPosition(p, false);
            var mapped = WrapGeometry.MapHangingCaret(raw.X, raw.Y, wrapWidth, singleLineHeight);
            if ((int)Math.Round((mapped.Y - rawTopY) / singleLineHeight) != row)
                continue;

            float distance = Math.Abs(mapped.X - x);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                index = p;
                found = true;
            }
        }
        return found;
    }

    // ── Wrapped-line virtualization helpers ──────────────────────────────────────────────

    private void ResetVirtualizedWrappedLineState()
    {
        IsVirtualizedWrappedLine = false;
        VirtualizedWrappedRowsToRender = 0;
        VirtualizedLineSliceStart = 0;
        VirtualizedLineCharsPerRow = 0;
        VirtualizedLineIndex = -1;
        _virtualizedSliceTextLength = 0;
        _trailingVirtualizedRows = 0;
    }

    internal bool ShouldVirtualizeWrappedLine(int lineIndex)
        => IsWordWrapEnabled
           && lineIndex >= 0
           && lineIndex < textManager.LinesCount
           && textManager.GetLineLength(lineIndex) >= LongLineRowEstimateThreshold;

    private bool HasVirtualizedLineInRenderRange(int startLine, int lineCount, out int virtualLineIndex)
    {
        for (int i = startLine; i < startLine + lineCount && i < textManager.LinesCount; i++)
        {
            if (ShouldVirtualizeWrappedLine(i))
            {
                virtualLineIndex = i;
                return true;
            }
        }
        virtualLineIndex = -1;
        return false;
    }

    private LineSliceResult BuildMultiLineWithVirtualizedWrappedLineRenderData(CanvasControl canvasText, int startLine, int lineCount, int virtualLineIndex)
    {
        var builder = new StringBuilder();
        int rowsRenderedSoFar = 0;

        for (int i = startLine; i < virtualLineIndex; i++)
        {
            if (i > startLine)
                builder.Append(textManager.NewLineCharacter);
            builder.Append(textManager.GetLineText(i));
            rowsRenderedSoFar += GetWrappedRowCount(i);
        }

        if (virtualLineIndex > startLine)
            builder.Append(textManager.NewLineCharacter);

        string virtualLineText = textManager.GetLineText(virtualLineIndex);
        int charsPerRow = EstimateWrappedCharsPerRow(canvasText);
        int totalVirtualRows = Math.Max(1, (int)Math.Ceiling(virtualLineText.Length / (double)charsPerRow));
        int remainingVisibleRows = Math.Max(1, GetVisibleVisualRowCount(canvasText, VirtualizedWrappedLinePaddingRows) + WrappedStartRowOffset - rowsRenderedSoFar);
        int rowsRendered = AppendRowSlice(builder, virtualLineText, charsPerRow, 0, Math.Min(totalVirtualRows, remainingVisibleRows));

        IsVirtualizedWrappedLine = true;
        VirtualizedLineIndex = virtualLineIndex;
        VirtualizedWrappedRowsToRender = rowsRenderedSoFar + rowsRendered;
        VirtualizedLineSliceStart = 0;
        VirtualizedLineCharsPerRow = charsPerRow;
        return new LineSliceResult(builder.ToString(), ReadOnlySpan<string>.Empty);
    }

    internal int EstimateWrappedCharsPerRow(CanvasControl canvasText)
    {
        float wrapWidth = cachedWrapWidth > 1 ? cachedWrapWidth : GetWrapWidth(canvasText);
        float charWidth = CachedCharWidth;
        return Math.Max(1, (int)Math.Floor(wrapWidth / charWidth));
    }

    private int EstimateWrappedRowCount(CanvasControl canvasText, int textLength, int charsPerRow = 0)
    {
        if (charsPerRow <= 0)
            charsPerRow = EstimateWrappedCharsPerRow(canvasText);
        return Math.Max(1, (int)Math.Ceiling(textLength / (double)charsPerRow));
    }

    /// <summary>Builds the visible ROW slice of a very-long wrapped line (never materializing the whole
    /// multi-megabyte line): starting at <see cref="WrappedStartRowOffset"/>, laid out on an estimated
    /// char-per-row grid and joined by the newline. Records the slice metrics for caret/click mapping.</summary>
    private LineSliceResult BuildVirtualizedWrappedLineRenderData(CanvasControl canvasText, int lineIndex, int lineCount = 1)
    {
        string lineText = textManager.GetLineText(lineIndex);
        int charsPerRow = EstimateWrappedCharsPerRow(canvasText);
        int totalRows = Math.Max(1, (int)Math.Ceiling(lineText.Length / (double)charsPerRow));
        int startRow = Math.Clamp(WrappedStartRowOffset, 0, totalRows - 1);
        int rowsToRender = Math.Min(totalRows - startRow, GetVisibleVisualRowCount(canvasText, VirtualizedWrappedLinePaddingRows));
        int sliceStart = Math.Min(lineText.Length, startRow * charsPerRow);
        int newlineLength = textManager.NewLineCharacter.Length;

        var builder = new StringBuilder(Math.Min(lineText.Length - sliceStart, rowsToRender * (charsPerRow + newlineLength)));
        int virtualizedRows = AppendRowSlice(builder, lineText, charsPerRow, sliceStart, rowsToRender);
        _virtualizedSliceTextLength = builder.Length;
        _trailingVirtualizedRows = 0;
        int rowsSoFar = virtualizedRows;

        for (int i = lineIndex + 1; i < lineIndex + lineCount && i < textManager.LinesCount; i++)
        {
            builder.Append(textManager.NewLineCharacter);
            if (ShouldVirtualizeWrappedLine(i))
            {
                //always the last line of the frame, only its rows on screen are needed
                int visibleRows = Math.Max(1, GetVisibleVisualRowCount(canvasText, VirtualizedWrappedLinePaddingRows) - rowsSoFar);
                _trailingVirtualizedRows = AppendRowSlice(builder, textManager.GetLineText(i), charsPerRow, 0, visibleRows);
                break;
            }
            builder.Append(textManager.GetLineText(i));
            rowsSoFar += GetWrappedRowCount(i);
        }

        IsVirtualizedWrappedLine = true;
        VirtualizedLineIndex = lineIndex;
        VirtualizedWrappedRowsToRender = virtualizedRows;
        VirtualizedLineSliceStart = sliceStart;
        VirtualizedLineCharsPerRow = charsPerRow;
        return new LineSliceResult(builder.ToString(), ReadOnlySpan<string>.Empty);
    }

    private CanvasTextLayout CreateWrappedLineTextLayout(CanvasControl canvasText, int lineIndex)
    {
        EnsureTextFormat();
        string lineText = textManager.GetLineText(lineIndex);

        float singleLineHeight = Math.Max(1, SingleLineHeight);
        int rowCount = GetWrappedRowCount(lineIndex);
        float layoutHeight = (float)Math.Max(Math.Max(singleLineHeight, (float)canvasText.Size.Height), (rowCount + 1) * singleLineHeight);
        float wrapWidth = cachedWrapWidth > 1 ? cachedWrapWidth : GetWrapWidth(canvasText);

        return textLayoutManager.CreateTextLayout(canvasText, TextFormat, lineText, wrapWidth, layoutHeight);
    }

    /// <summary>Visual rows document line <paramref name="lineIndex"/> occupies (1 when wrap is off).</summary>
    public int GetWrappedRowCount(int lineIndex)
    {
        if (!IsWordWrapEnabled || lineIndex < 0 || lineIndex >= textManager.LinesCount)
            return 1;
        return wrapMetrics.GetRowCount(lineIndex);
    }

    /// <summary>First visual row of document line <paramref name="lineIndex"/> (the line index itself when off).</summary>
    public int GetLineVisualStartRow(int lineIndex)
    {
        if (!IsWordWrapEnabled)
            return Math.Clamp(lineIndex, 0, Math.Max(0, textManager.LinesCount - 1));
        return wrapMetrics.GetLineStartRow(lineIndex, textManager.LinesCount);
    }

    /// <summary>Document line that owns <paramref name="visualRow"/>.</summary>
    public int GetDocumentLineFromVisualRow(int visualRow)
    {
        if (!IsWordWrapEnabled)
            return Math.Clamp(visualRow, 0, Math.Max(0, textManager.LinesCount - 1));
        return wrapMetrics.GetDocumentLineFromVisualRow(visualRow, textManager.LinesCount);
    }

    public int GetStartVisualRowFromScroll()
    {
        if (!IsWordWrapEnabled)
            return NumberOfStartLine;
        int visualRow = (int)Math.Floor((scrollManager.VerticalScroll * scrollManager.DefaultVerticalScrollSensitivity) / Math.Max(1, SingleLineHeight));
        return Math.Clamp(visualRow, 0, Math.Max(0, wrapMetrics.TotalVisualRows - 1));
    }

    public int GetVisibleVisualRowCount(CanvasControl canvasText, int extraRows = 0)
    {
        float height = canvasText != null && canvasText.ActualHeight > 10
            ? (float)canvasText.ActualHeight
            : (coreTextbox != null && coreTextbox.ActualHeight > 10
                ? (float)coreTextbox.ActualHeight
                : (scrollGrid != null && scrollGrid.ActualHeight > 10 ? (float)scrollGrid.ActualHeight : 600f));
        return Math.Max(1, (int)Math.Ceiling(height / Math.Max(1, SingleLineHeight))) + extraRows;
    }

    public int GetRenderedVisualRowCount(int startLine, int lineCount)
    {
        if (!IsWordWrapEnabled)
            return lineCount;
        return wrapMetrics.GetRenderedVisualRowCount(startLine, lineCount, textManager.LinesCount);
    }

    public int GetVisualRowFromPointY(double y)
        => WrapGeometry.CalculateVisualRowFromPointY(y, StartVisualRow, SingleLineHeight, scrollManager.DefaultVerticalScrollSensitivity, TopInset, VerticalSubLineOffset);

    public float GetWrappedLineHitTestYFromPointY(int lineIndex, double y)
    {
        // A virtualized wrapped line renders pinned to the viewport top when it's the start line,
        // or below preceding lines when multi-line. Hit-test relative to its visual line top.
        int vLine = VirtualizedLineIndex >= 0 ? VirtualizedLineIndex : NumberOfStartLine;
        if (IsVirtualizedWrappedLine && lineIndex == vLine)
        {
            float lineTopY = GetCurrentLineLayoutTopY(lineIndex);
            return WrapGeometry.CalculateWrappedLineHitTestYFromPointY(y, lineTopY, SingleLineHeight, scrollManager.DefaultVerticalScrollSensitivity, Math.Max(1, VirtualizedWrappedRowsToRender), TopInset);
        }
        return WrapGeometry.CalculateWrappedLineHitTestYFromPointY(y, GetLineTopY(lineIndex), SingleLineHeight, scrollManager.DefaultVerticalScrollSensitivity, GetWrappedRowCount(lineIndex), TopInset);
    }

    /// <summary>
    /// Gets the Y offset of the layout used to render the current line (or hit-test it).
    /// For normal lines this is <see cref="GetLineTopY(int)"/>.
    /// For a virtualized wrapped line, the layout is sliced to the visible rows, so when it is
    /// the start line, the layout starts at the viewport top (Y = 0).
    /// </summary>
    public float GetCurrentLineLayoutTopY(int lineIndex)
    {
        int vLine = VirtualizedLineIndex >= 0 ? VirtualizedLineIndex : NumberOfStartLine;
        if (IsWordWrapEnabled && IsVirtualizedWrappedLine && lineIndex == vLine)
        {
            return (lineIndex == NumberOfStartLine ? -VerticalSubLineOffset : GetLineTopY(lineIndex));
        }
        return GetLineTopY(lineIndex);
    }

    /// <summary>Y (relative to the viewport top) of document line <paramref name="lineIndex"/>'s first row.</summary>
    public float GetLineTopY(int lineIndex)
    {
        if (!IsWordWrapEnabled)
            return (lineIndex - NumberOfStartLine) * SingleLineHeight - VerticalSubLineOffset;

        return (GetLineVisualStartRow(lineIndex) - StartVisualRow) * SingleLineHeight - VerticalSubLineOffset;
    }


    /// <summary>Moves <paramref name="cursorPosition"/> up/down by <paramref name="rowDelta"/> VISUAL rows,
    /// preserving the target column via hit-testing the wrapped layout. Returns false when wrap is off (the
    /// caller should fall back to plain line movement).</summary>
    public bool MoveCursorByVisualRows(CanvasControl canvasText, CursorPosition cursorPosition, int rowDelta)
    {
        if (!IsWordWrapEnabled || cursorPosition == null || textManager.LinesCount == 0)
            return false;

        EnsureWrapMetrics(canvasText);
        int lineIndex = Math.Clamp(cursorPosition.LineNumber, 0, textManager.LinesCount - 1);
        int characterPosition = Math.Clamp(cursorPosition.CharacterPosition, 0, textManager.GetLineLength(lineIndex));

        // A virtualized (very-long) wrapped line can't be laid out to hit-test, so navigate on the estimated
        // char-per-row grid instead of building a giant layout.
        if (ShouldVirtualizeWrappedLine(lineIndex))
        {
            int charsPerRow = EstimateWrappedCharsPerRow(canvasText);
            if (!cursorManager.PreferredCharacterPosition.HasValue)
                cursorManager.PreferredCharacterPosition = characterPosition % charsPerRow;

            int currentColumn = cursorManager.PreferredCharacterPosition.Value;
            if (!cursorManager.PreferredCaretX.HasValue)
                cursorManager.PreferredCaretX = currentColumn * _cachedCharWidth;

            int virtualCurrentVisualRow = GetLineVisualStartRow(lineIndex) + characterPosition / charsPerRow;
            int virtualTargetVisualRow = Math.Clamp(virtualCurrentVisualRow + rowDelta, 0, Math.Max(0, wrapMetrics.TotalVisualRows - 1));
            if (virtualTargetVisualRow == virtualCurrentVisualRow)
            {
                if (rowDelta > 0)
                {
                    int lastLine = Math.Max(0, textManager.LinesCount - 1);
                    int lastLength = textManager.GetLineLength(lastLine);
                    if (cursorPosition.LineNumber != lastLine || cursorPosition.CharacterPosition < lastLength)
                    {
                        cursorPosition.LineNumber = lastLine;
                        cursorPosition.CharacterPosition = lastLength;
                        cursorPosition.IsTrailing = false;
                        cursorManager.ResetPreferredPosition();
                        return true;
                    }
                }
                else if (rowDelta < 0)
                {
                    if (cursorPosition.LineNumber != 0 || cursorPosition.CharacterPosition > 0)
                    {
                        cursorPosition.LineNumber = 0;
                        cursorPosition.CharacterPosition = 0;
                        cursorPosition.IsTrailing = false;
                        cursorManager.ResetPreferredPosition();
                        return true;
                    }
                }
                return false;
            }

            int virtualTargetLine = GetDocumentLineFromVisualRow(virtualTargetVisualRow);
            int virtualTargetRowOffset = virtualTargetVisualRow - GetLineVisualStartRow(virtualTargetLine);
            int targetLength = textManager.GetLineLength(virtualTargetLine);
            int targetCharsPerRow = ShouldVirtualizeWrappedLine(virtualTargetLine) ? EstimateWrappedCharsPerRow(canvasText) : charsPerRow;

            cursorPosition.LineNumber = virtualTargetLine;
            cursorPosition.CharacterPosition = Math.Clamp(virtualTargetRowOffset * targetCharsPerRow + currentColumn, 0, targetLength);
            return true;
        }

        CanvasTextLayout currentLayout = GetOrCreateWrappedLineLayout(canvasText, lineIndex);
        if (currentLayout == null)
            return false;

        float baseRowY = currentLayout.GetCaretPosition(0, false).Y;
        var currentCaret = GetWrappedCaretPosition(currentLayout, characterPosition, false);
        int withinLineRow = (int)Math.Round((currentCaret.Y - baseRowY) / Math.Max(1, SingleLineHeight));
        withinLineRow = Math.Clamp(withinLineRow, 0, Math.Max(0, GetWrappedRowCount(lineIndex) - 1));
        int currentVisualRow = GetLineVisualStartRow(lineIndex) + withinLineRow;
        int targetVisualRow = Math.Clamp(currentVisualRow + rowDelta, 0, Math.Max(0, wrapMetrics.TotalVisualRows - 1));
        if (targetVisualRow == currentVisualRow)
        {
            if (rowDelta > 0)
            {
                int lastLine = Math.Max(0, textManager.LinesCount - 1);
                int lastLength = textManager.GetLineLength(lastLine);
                if (cursorPosition.LineNumber != lastLine || cursorPosition.CharacterPosition < lastLength)
                {
                    cursorPosition.LineNumber = lastLine;
                    cursorPosition.CharacterPosition = lastLength;
                    cursorPosition.IsTrailing = false;
                    cursorManager.ResetPreferredPosition();
                    return true;
                }
            }
            else if (rowDelta < 0)
            {
                if (cursorPosition.LineNumber != 0 || cursorPosition.CharacterPosition > 0)
                {
                    cursorPosition.LineNumber = 0;
                    cursorPosition.CharacterPosition = 0;
                    cursorPosition.IsTrailing = false;
                    cursorManager.ResetPreferredPosition();
                    return true;
                }
            }
            return false;
        }

        // Remember the preferred X position for vertical navigation
        if (!cursorManager.PreferredCaretX.HasValue)
            cursorManager.PreferredCaretX = currentCaret.X;

        float targetCaretX = cursorManager.PreferredCaretX.Value;

        int targetLine = GetDocumentLineFromVisualRow(targetVisualRow);
        int targetRowOffset = targetVisualRow - GetLineVisualStartRow(targetLine);
        targetRowOffset = Math.Clamp(targetRowOffset, 0, Math.Max(0, GetWrappedRowCount(targetLine) - 1));

        if (ShouldVirtualizeWrappedLine(targetLine))
        {
            int targetCharsPerRow = EstimateWrappedCharsPerRow(canvasText);
            int targetLength = textManager.GetLineLength(targetLine);
            int targetCol = (int)Math.Round(targetCaretX / Math.Max(1, _cachedCharWidth));
            string targetLineText = textManager.GetLineText(targetLine);
            cursorPosition.LineNumber = targetLine;
            cursorPosition.CharacterPosition = TextElementHelper.SnapToTextElementStart(targetLineText, Math.Clamp(targetRowOffset * targetCharsPerRow + targetCol, 0, targetLength));
            return true;
        }

        CanvasTextLayout targetLayout = (targetLine == lineIndex)
            ? currentLayout
            : GetOrCreateWrappedLineLayout(canvasText, targetLine);
        if (targetLayout == null)
            return false;

        int targetCharIndex;
        if (TryFindHangingIndexOnRow(targetLayout, textManager.GetLineLength(targetLine), targetRowOffset, targetCaretX, out int hangingIndex))
        {
            targetCharIndex = hangingIndex;
        }
        else
        {
            float targetHitY = (targetRowOffset + 0.5f) * Math.Max(1, SingleLineHeight);
            targetLayout.HitTest(targetCaretX, targetHitY, out var targetRegion, out bool isTrailingHit);

            targetCharIndex = targetRegion.CharacterIndex + (isTrailingHit ? targetRegion.CharacterCount : 0);
            if (targetCharIndex > targetRegion.CharacterIndex)
            {
                float baseRowYTarget = targetLayout.GetCaretPosition(0, false).Y;
                var caretPos = targetLayout.GetCaretPosition(Math.Min(targetCharIndex, textManager.GetLineLength(targetLine)), false);
                int resolvedRow = (int)Math.Round((caretPos.Y - baseRowYTarget) / Math.Max(1, SingleLineHeight));
                if (resolvedRow > targetRowOffset)
                {
                    // Trailing hit crossed to the next visual row; keep cursor on targetRowOffset
                    targetCharIndex = targetRegion.CharacterIndex;
                }
            }
        }

        string finalLineText = textManager.GetLineText(targetLine);
        cursorPosition.LineNumber = targetLine;
        cursorPosition.CharacterPosition = TextElementHelper.SnapToTextElementStart(finalLineText, Math.Clamp(targetCharIndex, 0, finalLineText.Length));
        return true;
    }

    public void UpdateRenderedLineRange(CanvasControl canvasText)
    {
        (NumberOfStartLine, NumberOfRenderedLines) = CalculateLinesToRender();
    }

    public (int startLine, int linesToRender) CalculateLinesToRender()
    {
        var singleLineHeight = SingleLineHeight;

        if (IsWordWrapEnabled)
            return CalculateWrappedLinesToRender(coreTextbox.canvasText, singleLineHeight);

        float viewportHeight = ViewportHeight;

        //Measure text position and apply the value to the scrollbar
        scrollManager.verticalScrollBar.Maximum = Math.Max(0, ((textManager.LinesCount + 1) * singleLineHeight - viewportHeight) / scrollManager.DefaultVerticalScrollSensitivity);
        scrollManager.verticalScrollBar.ViewportSize = viewportHeight;

        //Calculate number of lines that need to be rendered
        int linesToRenderCount = (int)Math.Ceiling(viewportHeight / singleLineHeight) + 2;
        linesToRenderCount = Math.Min(linesToRenderCount, textManager.LinesCount);

        int startLine;
        if (zoomManager.ZoomAnchorLine.HasValue)
        {
            startLine = Math.Clamp(zoomManager.ZoomAnchorLine.Value, 0, Math.Max(0, textManager.LinesCount - 1));
            double targetScrollValue = (startLine * singleLineHeight) / scrollManager.DefaultVerticalScrollSensitivity;
            scrollManager.verticalScrollBar.Value = Math.Clamp(targetScrollValue, 0, scrollManager.verticalScrollBar.Maximum);
            startLine = (int)((scrollManager.verticalScrollBar.Value * scrollManager.DefaultVerticalScrollSensitivity) / singleLineHeight);
            startLine = Math.Min(startLine, textManager.LinesCount);
        }
        else
        {
            startLine = (int)((scrollManager.VerticalScroll * scrollManager.DefaultVerticalScrollSensitivity) / singleLineHeight);
            startLine = Math.Min(startLine, textManager.LinesCount);
        }

        if (zoomManager.ZoomAnchorLine.HasValue && zoomManager.ZoomAnchorHorizontalRatio > 0 && scrollManager.horizontalScrollBar != null)
        {
            scrollManager.horizontalScrollBar.Value = Math.Clamp(zoomManager.ZoomAnchorHorizontalRatio * zoomManager.ZoomedFontSize, scrollManager.horizontalScrollBar.Minimum, scrollManager.horizontalScrollBar.Maximum);
        }

        int linesToRender = Math.Min(linesToRenderCount, textManager.LinesCount - startLine);

        return (startLine, linesToRender);
    }

    public const int WrappedBottomBufferRows = 2;

    private (int startLine, int linesToRender) CalculateWrappedLinesToRender(CanvasControl canvasText, float singleLineHeight)
    {
        EnsureWrapMetrics(canvasText);
        int totalVisualRows = wrapMetrics.TotalVisualRows;

        double viewportHeight = canvasText != null && canvasText.ActualHeight > 0 ? canvasText.ActualHeight : scrollGrid.ActualHeight;

        // In word-wrap mode, the layout is drawn with a top offset of SingleLineHeight.
        // Adding WrappedBottomBufferRows (5) visual rows to the scroll extent ensures:
        // 1) The SingleLineHeight draw offset is accounted for so the final visual row is fully visible.
        // 2) The fractional sub-line remainder (viewportHeight % singleLineHeight) is absorbed across any window height.
        // 3) A generous bottom buffer (3-4 visual rows) is provided below the last line so the final row
        //    can always be scrolled completely into view with clear breathing room.
        scrollManager.verticalScrollBar.Maximum = Math.Max(0, ((totalVisualRows + WrappedBottomBufferRows) * singleLineHeight - viewportHeight) / scrollManager.DefaultVerticalScrollSensitivity);
        scrollManager.verticalScrollBar.ViewportSize = viewportHeight;

        if (zoomManager.ZoomAnchorLine.HasValue)
        {
            int anchorDocLine = Math.Clamp(zoomManager.ZoomAnchorLine.Value, 0, Math.Max(0, textManager.LinesCount - 1));
            int targetVisualRow = GetLineVisualStartRow(anchorDocLine);
            double targetScrollValue = (targetVisualRow * singleLineHeight) / scrollManager.DefaultVerticalScrollSensitivity;
            scrollManager.verticalScrollBar.Value = Math.Clamp(targetScrollValue, 0, scrollManager.verticalScrollBar.Maximum);
        }

        // Large documents start with estimated row counts. Measure the lines on screen exactly before anything is
        // placed, otherwise line numbers, caret and selection drift away from the drawn text. Only lines from the
        // first visible one on change, so the top of the view stays where it is.
        int rowsToMeasure = GetVisibleVisualRowCount(canvasText, 2);
        for (int pass = 0; pass < 3; pass++)
        {
            int row = GetStartVisualRowFromScroll();
            int line = GetDocumentLineFromVisualRow(row);
            int rowsIntoLine = Math.Max(0, row - GetLineVisualStartRow(line));
            if (!EnsureExactWrapRows(canvasText, line, rowsToMeasure + rowsIntoLine))
                break;
        }
        if (wrapMetrics.TotalVisualRows != totalVisualRows)
        {
            totalVisualRows = wrapMetrics.TotalVisualRows;
            scrollManager.verticalScrollBar.Maximum = Math.Max(0, ((totalVisualRows + WrappedBottomBufferRows) * singleLineHeight - viewportHeight) / scrollManager.DefaultVerticalScrollSensitivity);
        }

        StartVisualRow = GetStartVisualRowFromScroll();

        int startLine = GetDocumentLineFromVisualRow(StartVisualRow);
        int startLineVisualRow = GetLineVisualStartRow(startLine);
        WrappedStartRowOffset = Math.Max(0, StartVisualRow - startLineVisualRow);

        int visibleRows = GetVisibleVisualRowCount(canvasText, 2);
        if (ShouldVirtualizeWrappedLine(startLine))
        {
            int startLineRowCount = GetWrappedRowCount(startLine);
            int remainingRowsInStartLine = Math.Max(0, startLineRowCount - WrappedStartRowOffset);
            if (remainingRowsInStartLine >= visibleRows)
            {
                return (startLine, 1);
            }

            int rowsToCover = visibleRows - remainingRowsInStartLine;
            int linesToRender = 1;
            for (int i = startLine + 1; i < textManager.LinesCount && rowsToCover > 0; i++)
            {
                rowsToCover -= GetWrappedRowCount(i);
                linesToRender++;
                if (ShouldVirtualizeWrappedLine(i))
                    break;
            }
            return (startLine, linesToRender);
        }

        int rowsToCoverFromStart = visibleRows + WrappedStartRowOffset;
        int normalLinesToRender = 0;
        for (int i = startLine; i < textManager.LinesCount && rowsToCoverFromStart > 0; i++)
        {
            if (i > startLine && ShouldVirtualizeWrappedLine(i))
            {
                normalLinesToRender++;
                break;
            }
            rowsToCoverFromStart -= GetWrappedRowCount(i);
            normalLinesToRender++;
        }

        return (startLine, Math.Max(0, normalLinesToRender));
    }

    // Set when there was too much to highlight and only the visible part has its colors. The range is in columns, or
    // in rows of the layout with word wrap.
    private bool _highlightIsPartial;
    private double _highlightedFrom, _highlightedTo;
    /// <summary>Colors of the current layout, which can not be read back from it.</summary>
    internal List<SyntaxHighlightingRenderer.HighlightRun> AppliedHighlightRuns { get; private set; }

    private (double from, double to) GetVisibleHighlightRange(CanvasControl canvasText)
    {
        if (IsWordWrapEnabled)
            return (LayoutStartRowOffset, LayoutStartRowOffset + GetVisibleVisualRowCount(canvasText, 1));

        double start = scrollManager.HorizontalScroll / CachedCharWidth;
        return (start, start + GetWrapWidth(canvasText) / CachedCharWidth + 1);
    }

    private bool IsInsideHighlightedRange(CanvasControl canvasText)
    {
        var (from, to) = GetVisibleHighlightRange(canvasText);
        return from >= _highlightedFrom && to <= _highlightedTo;
    }

    internal void UpdateSyntaxHighlighting(CanvasControl canvasText, LineSliceResult renderTextData)
    {
        _highlightIsPartial = false;
        AppliedHighlightRuns = null;
        var language = textManager._SyntaxHighlighting;
        if (!coreTextbox.EnableSyntaxHighlighting || language == null || DrawnTextLayout == null || string.IsNullOrEmpty(RenderedText))
            return;

        bool isLight = designHelper._AppTheme == Microsoft.UI.Xaml.ApplicationTheme.Light;
        string newLine = textManager.NewLineCharacter;

        List<SyntaxHighlightingRenderer.HighlightRun> runs = null;
        if (IsWordWrapEnabled || (!IsHorizontallyVirtualized && RenderedText.Length <= SyntaxHighlightingRenderer.MaxHighlightTextLength))
        {
            runs = SyntaxHighlightingRenderer.ComputeHighlightRuns(language, RenderedText, renderTextData.Lines, newLine, isLight, int.MaxValue);
            if (runs.Count <= SyntaxHighlightingRenderer.MaxHighlightsPerFrame)
            {
                AppliedHighlightRuns = runs;
                SyntaxHighlightingRenderer.ApplyHighlightRuns(DrawnTextLayout, runs);
                return;
            }
        }

        //Too much for a frame. Most of it is off screen then, so color what is visible and a bit around it.
        var (from, to) = GetVisibleHighlightRange(canvasText);
        double margin = Math.Max(10, (to - from) / 4);
        _highlightIsPartial = true;
        _highlightedFrom = Math.Floor(from - margin);
        _highlightedTo = Math.Ceiling(to + margin);

        if (IsWordWrapEnabled)
        {
            float rowHeight = Math.Max(1, SingleLineHeight);
            DrawnTextLayout.HitTest(0, (float)((Math.Max(0, _highlightedFrom) + 0.5) * rowHeight), out var first);
            DrawnTextLayout.HitTest(GetWrapWidth(canvasText), (float)((_highlightedTo + 0.5) * rowHeight), out var last);
            runs = SyntaxHighlightingRenderer.ClipRuns(runs, first.CharacterIndex, last.CharacterIndex + last.CharacterCount);
        }
        else
        {
            bool monospace = MonospaceCharWidth > 0;
            int columnStart = (int)Math.Max(0, _highlightedFrom);
            //the narrow letters of a proportional font need less space than the measured "M"
            int columnEnd = (int)(monospace ? _highlightedTo : _highlightedTo * 4);
            int first = Math.Clamp(NumberOfStartLine, 0, textManager.LinesCount);
            int count = Math.Clamp(NumberOfRenderedLines, 0, textManager.LinesCount - first);
            runs = SyntaxHighlightingRenderer.ComputeHighlightRunsInColumns(language, textManager.totalLines.Span.Slice(first, count), newLine, isLight,
                columnStart, columnEnd, IsHorizontallyVirtualized ? HorizontalSliceStart : 0, IsHorizontallyVirtualized ? HorizontalSliceLength : int.MaxValue, monospace);
        }
        AppliedHighlightRuns = runs;
        SyntaxHighlightingRenderer.ApplyHighlightRuns(DrawnTextLayout, runs);
    }

    public void Draw(CanvasControl canvasText, CanvasDrawEventArgs args)
    {
        //Create resources and layouts:
        if (NeedsTextFormatUpdate || TextFormat == null || lineNumberRenderer.LineNumberTextFormat == null)
        {
            EnsureTextFormat();
        }

        if (_needsCharWidthUpdate || _cachedCharWidth <= 0)
        {
            _needsCharWidthUpdate = false;
            // Measure the actual character width (monospace assumption) for the horizontal-virtualization
            // slice-to-pixel offset. Re-measured whenever the format is rebuilt (font/zoom change).
            using (var measureLayout = new CanvasTextLayout(args.DrawingSession, "M", TextFormat, 0, 0))
            {
                var regions = measureLayout.GetCharacterRegions(0, 1);
                _cachedCharWidth = Math.Max(1, (float)(regions.Length > 0 ? regions[0].LayoutBounds.Width : measureLayout.LayoutBounds.Width));
            }
        }

        designHelper.CreateColorResources(args.DrawingSession);

        (NumberOfStartLine, NumberOfRenderedLines) = CalculateLinesToRender();
        coreTextbox.SyncScrollTrackerToOffsetNow();

        scrollManager.EnsureHorizontalScrollBounds(canvasText, longestLineManager, false, zoomManager.ZoomNeedsRecalculateLongestLine);
        if (zoomManager.ZoomNeedsRecalculateLongestLine)
            zoomManager.ZoomNeedsRecalculateLongestLine = false;

        // Decide horizontal virtualization BEFORE materializing the visible text. Joining many very long
        // lines (megabytes) into one string every frame — then laying it out — is the actual scroll-stutter
        // cost on files like JSONL logs (hundreds of 50k+ char lines). When any visible line is very long we
        // build ONLY the sliced text (a few KB) instead of the full join, and record a per-line prefix so the
        // caret/selection can still map document positions into the sliced multi-line layout.
        LineSliceResult renderTextData;
        ResetVirtualizedWrappedLineState();
        if (IsWordWrapEnabled && ShouldVirtualizeWrappedLine(NumberOfStartLine))
        {
            // A wrapped line so long it is virtualized: render only its visible ROW
            // slice (a few KB) instead of laying out the whole multi-megabyte line.
            renderTextData = BuildVirtualizedWrappedLineRenderData(canvasText, NumberOfStartLine, NumberOfRenderedLines);
            RenderedText = renderTextData.Text;
            IsHorizontallyVirtualized = false;
            HorizontalSliceStart = 0;
            HorizontalSliceLength = 0;
            _hSliceVisibleStart = 0;
            _hSliceVisibleEnd = 0;
        }
        else if (IsWordWrapEnabled && HasVirtualizedLineInRenderRange(NumberOfStartLine, NumberOfRenderedLines, out int virtualLineIndex))
        {
            renderTextData = BuildMultiLineWithVirtualizedWrappedLineRenderData(canvasText, NumberOfStartLine, NumberOfRenderedLines, virtualLineIndex);
            RenderedText = renderTextData.Text;
            IsHorizontallyVirtualized = false;
            HorizontalSliceStart = 0;
            HorizontalSliceLength = 0;
            _hSliceVisibleStart = 0;
            _hSliceVisibleEnd = 0;
        }
        else if (!IsWordWrapEnabled && ShouldHorizontallySlice(canvasText, out int hSliceStart, out int hSliceLen))
        {
            RenderedText = BuildHorizontallySlicedText(hSliceStart, hSliceLen);
            HorizontalSliceStart = hSliceStart;
            HorizontalSliceLength = hSliceLen;
            IsHorizontallyVirtualized = true;
            // The highlighting of a sliced layout is computed from the document lines, see UpdateSyntaxHighlighting.
            renderTextData = new LineSliceResult(RenderedText, ReadOnlySpan<string>.Empty);
        }
        else
        {
            renderTextData = textManager.GetLinesForRendering(NumberOfStartLine, NumberOfRenderedLines);
            RenderedText = renderTextData.Text;
            IsHorizontallyVirtualized = false;
            HorizontalSliceStart = 0;
            HorizontalSliceLength = 0;
            _hSliceVisibleStart = 0;
            _hSliceVisibleEnd = 0;
        }

        // Draw offsets. In wrap mode there is no horizontal scroll and the layout is nudged up by the rows of
        // the first visible line that are scrolled above the viewport top; a virtualized single line already
        // renders from its own row slice so it sits at the top. Both reduce to the non-wrap values when wrap
        // is off, so the normal render path is unchanged.
        float textVerticalAdjustment = TextVerticalAdjustment;

        float drawTextOffsetX = IsWordWrapEnabled ? 0 : HorizontalOffset;
        float drawTextOffsetY = (IsWordWrapEnabled
            ? SingleLineHeight - (LayoutStartRowOffset * SingleLineHeight)
            : SingleLineHeight) - textVerticalAdjustment - VerticalSubLineOffset;
        float searchHighlightOffsetY = GetSelectionTopMargin();

        int renderedVisualRows = IsVirtualizedWrappedLine
            ? VirtualizedWrappedRowsToRender + (NumberOfRenderedLines > 1 ? GetRenderedVisualRowCount(NumberOfStartLine + 1, NumberOfRenderedLines - 1) : 0)
            : GetRenderedVisualRowCount(NumberOfStartLine, NumberOfRenderedLines);
        float computedLayoutHeight = IsVirtualizedWrappedLine
            ? Math.Max((float)canvasText.Size.Height + (VirtualizedWrappedLinePaddingRows * SingleLineHeight), (renderedVisualRows + 2) * SingleLineHeight)
            : Math.Max((float)canvasText.Size.Height + (WrappedStartRowOffset + 2) * SingleLineHeight, (renderedVisualRows + 2) * SingleLineHeight);
        computedLayoutHeight = Math.Min(16000f, computedLayoutHeight);

        Size layoutSize = IsWordWrapEnabled
            ? new Size
            {
                Height = computedLayoutHeight,
                Width = GetWrapWidth(canvasText)
            }
            : new Size { Height = canvasText.Size.Height, Width = coreTextbox.ActualWidth };

        //check rendering and calculation updates
        lineNumberRenderer.CheckGenerateLineNumberText();

        if (_highlightIsPartial && !IsInsideHighlightedRange(canvasText))
            NeedsUpdateTextLayout = true;

        using CanvasCommandList canvasCommandList = new CanvasCommandList(args.DrawingSession);
        if ((OldRenderedText != null && OldRenderedText.Length != RenderedText.Length)
            || !RenderedText.Equals(OldRenderedText, StringComparison.Ordinal)
            || NeedsUpdateTextLayout
        )
        {
            NeedsUpdateTextLayout = false;
            OldRenderedText = RenderedText;

            DrawnTextLayout = textLayoutManager.CreateTextResource(canvasText, DrawnTextLayout, TextFormat, RenderedText, layoutSize);
            UpdateSyntaxHighlighting(canvasText, renderTextData);

            //part of the layout like the colors, so only needed when it was rebuilt
            linkHighlightManager.links.Clear();
            if (linkHighlightManager.HighlightLinks)
            {
                linkHighlightManager.FindLinks();
                linkRenderer.HighlightLinks();
            }
            if (IsVirtualizedWrappedLine && _currentLineLayoutLineIndex == NumberOfStartLine)
            {
                InvalidateCurrentLineLayout();
            }
        }

        using (var ccls = canvasCommandList.CreateDrawingSession())
        {
            //Only update the textformat when the text changes:
            //render the search highlights
            if (searchManager.IsSearchOpen)
                SearchHighlightsRenderer.RenderHighlights(
                    args,
                    ccls,
                    DrawnTextLayout,
                    RenderedText,
                    searchManager.MatchingSearchLines,
                    searchManager.searchParameter.Regex,
                    drawTextOffsetX,
                    searchHighlightOffsetY,
                    designHelper._Design.SearchHighlightColor
                    );

            ccls.DrawTextLayout(DrawnTextLayout, drawTextOffsetX, drawTextOffsetY, designHelper.TextColorBrush);

            invisibleCharactersRenderer.DrawTabsAndSpaces(args, ccls, RenderedText, DrawnTextLayout, drawTextOffsetX, drawTextOffsetY, TextFormat);
        }
        args.DrawingSession.DrawImage(canvasCommandList);

        //Only update if needed, to reduce updates when scrolling
        if (lineNumberRenderer.CanUpdateCanvas())
        {
            canvasUpdateManager.UpdateLineNumbers();
        }
    }
}
