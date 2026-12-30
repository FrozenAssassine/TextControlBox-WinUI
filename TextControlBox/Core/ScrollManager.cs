using Microsoft.UI.Dispatching;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using System;
using TextControlBoxNS.Core.Renderer;
using TextControlBoxNS.Core.Text;
using TextControlBoxNS.Helper;

namespace TextControlBoxNS.Core;

internal class ScrollManager
{

    public double _HorizontalScrollSensitivity = 1;
    public double _VerticalScrollSensitivity = 1;
    public int DefaultVerticalScrollSensitivity = 4;
    // The caret position that was scrolled into view last. Not compared by pixels: in a sliced long line the pixel position
    // is only estimated and changes while scrolling, which pulled the view back to the caret.
    private (int line, int character, float fontSize)? _revealedCaret = null;
    private (int, int, float) CurrentCaret => (cursorManager.LineNumber, cursorManager.CharacterPosition, zoomManager.ZoomedFontSize);

    // The single pixel-based scroll-position seam (see IScrollOffsetSource). Phase 1 backs it with the
    // two ScrollBar primitives; VerticalScroll / HorizontalScroll below keep their legacy scrollbar-unit /
    // pixel API semantics for the public surface but store through the pixel offset source.
    public IScrollOffsetSource OffsetSource { get; private set; }

    public double VerticalScroll { get => OffsetSource.VerticalOffset / DefaultVerticalScrollSensitivity; set { CancelSmoothScroll(); zoomManager.ResetZoomAnchors(); OffsetSource.VerticalOffset = (value < 0 ? 0 : value) * DefaultVerticalScrollSensitivity; canvasHelper.UpdateAll(); } }
    public double HorizontalScroll { get => OffsetSource.HorizontalOffset; set { CancelSmoothScroll(); zoomManager.ResetZoomAnchors(); OffsetSource.HorizontalOffset = value < 0 ? 0 : value; canvasHelper.UpdateAll(); } }

    public ScrollBar verticalScrollBar;
    public ScrollBar horizontalScrollBar;
    private CanvasUpdateManager canvasHelper;
    private TextRenderer textRenderer;
    private CursorManager cursorManager;
    private TextManager textManager;
    private CoreTextControlBox coreTextbox;
    private Grid scrollGrid;
    private ZoomManager zoomManager;
    public void Init(CoreTextControlBox coreTextbox, CanvasUpdateManager canvasHelper, TextManager textManager, TextRenderer textRenderer, CursorManager cursorManager, ZoomManager zoomManager, ScrollBar verticalScrollBar, ScrollBar horizontalScrollBar)
    {
        this.verticalScrollBar = coreTextbox.verticalScrollBar;
        this.horizontalScrollBar = coreTextbox.horizontalScrollBar;
        scrollGrid = coreTextbox.scrollGrid;
        this.canvasHelper = canvasHelper;
        this.textRenderer = textRenderer;
        this.cursorManager = cursorManager;
        this.textManager = textManager;
        this.coreTextbox = coreTextbox;
        this.zoomManager = zoomManager;
        OffsetSource = new ScrollBarOffsetSource(this.verticalScrollBar, this.horizontalScrollBar, DefaultVerticalScrollSensitivity);
        verticalScrollBar.Loaded += VerticalScrollbar_Loaded;
        verticalScrollBar.Scroll += VerticalScrollBar_Scroll;
        horizontalScrollBar.Scroll += HorizontalScrollBar_Scroll;
    }

    internal void VerticalScrollbar_Loaded(object sender, RoutedEventArgs e)
    {
        if (textRenderer.IsWordWrapEnabled)
        {
            textRenderer.CalculateLinesToRender();
            return;
        }
        verticalScrollBar.Maximum = ((textManager.LinesCount + 1) * textRenderer.SingleLineHeight - scrollGrid.ActualHeight) / DefaultVerticalScrollSensitivity;
        verticalScrollBar.ViewportSize = coreTextbox.ActualHeight;
    }
    internal void VerticalScrollBar_Scroll(object sender, ScrollEventArgs e)
    {
        zoomManager.ResetZoomAnchors();
        CancelSmoothScroll();
        canvasHelper.UpdateAll();
    }

    internal void HorizontalScrollBar_Scroll(object sender, ScrollEventArgs e)
    {
        zoomManager.ResetZoomAnchors();
        CancelSmoothScroll();
        canvasHelper.UpdateAll();
    }

    public void UpdateWhenScrolled()
    {
        canvasHelper.UpdateAll();
    }

    public void ScrollLineIntoViewIfOutside(int line, bool update = true)
    {
        if (textRenderer.OutOfRenderedArea(line))
            ScrollLineIntoView(line, update);
    }

    public void ScrollOneLineUp(bool update = true)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        OffsetSource.VerticalOffset -= textRenderer.SingleLineHeight;
        if(update)
            canvasHelper.UpdateAll();
    }
    public void ScrollOneLineDown(bool update = true)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        OffsetSource.VerticalOffset += textRenderer.SingleLineHeight;
        if(update)
            canvasHelper.UpdateAll();
    }

    public void ScrollLineIntoView(int line, bool update = true)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        if (textManager.LinesCount > 0)
        {
            line = Math.Clamp(line, 0, textManager.LinesCount - 1);
            textRenderer.EnsureExactWrapRowsAround(coreTextbox.canvasText, line);
            //a wrapped line can be higher than the viewport, so aim for the row of the cursor when it is in this line
            int row = line == cursorManager.LineNumber
                ? textRenderer.GetVisualRowOfPosition(coreTextbox.canvasText, line, cursorManager.CharacterPosition)
                : textRenderer.GetLineVisualStartRow(line);
            ExtendVerticalScrollRange();
            OffsetSource.VerticalOffset = (row - textRenderer.FullyVisibleRows / 2) * (double)textRenderer.SingleLineHeight;
        }

        if(update)
            canvasHelper.UpdateAll();
    }

    /// <summary>Places the line at the top of the viewport, without a redraw.</summary>
    internal void ScrollLineToTop(int line)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        textRenderer.EnsureTextFormat();
        textRenderer.EnsureWrapMetrics(coreTextbox.canvasText);
        ExtendVerticalScrollRange();
        OffsetSource.VerticalOffset = textRenderer.GetLineVisualStartRow(line) * (double)textRenderer.SingleLineHeight;
    }

    public void ScrollTopIntoView(bool update = true)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        OffsetSource.VerticalOffset = (GetCursorVisualRow() - 1) * (double)textRenderer.SingleLineHeight;
        if(update)
            canvasHelper.UpdateAll();
    }
    public void ScrollBottomIntoView(bool update = true)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        int cursorRow = GetCursorVisualRow();
        ExtendVerticalScrollRange();
        OffsetSource.VerticalOffset = (cursorRow + 1) * (double)textRenderer.SingleLineHeight - textRenderer.VisibleTextHeight;
        if(update)
            canvasHelper.UpdateAll();
    }

    public void ScrollPageUp() => ScrollPage(-1);

    public void ScrollPageDown() => ScrollPage(1);

    private void ScrollPage(int direction)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        if (textManager.LinesCount == 0)
            return;

        if (textRenderer.IsWordWrapEnabled)
        {
            int rows = direction * textRenderer.FullyVisibleRows;
            textRenderer.MoveCursorByVisualRows(coreTextbox.canvasText, cursorManager.currentCursorPosition, rows);
            OffsetSource.VerticalOffset += rows * (double)textRenderer.SingleLineHeight;
            canvasHelper.UpdateAll();
            return;
        }

        if (!cursorManager.PreferredCharacterPosition.HasValue)
            cursorManager.PreferredCharacterPosition = cursorManager.CharacterPosition;

        //the rendered lines contain buffer lines below the viewport, a page must not skip lines that were never visible
        int linesToScroll = direction * Math.Max(1, Math.Min(textRenderer.NumberOfRenderedLines, textRenderer.FullyVisibleRows));
        cursorManager.LineNumber = Math.Clamp(cursorManager.LineNumber + linesToScroll, 0, textManager.LinesCount - 1);

        SetCursorCharacterToPreferred();
        OffsetSource.VerticalOffset += linesToScroll * (double)textRenderer.SingleLineHeight;
        canvasHelper.UpdateAll();
    }

    private int GetCursorVisualRow()
    {
        if (textManager.LinesCount == 0)
            return 0;
        int line = Math.Clamp(cursorManager.LineNumber, 0, textManager.LinesCount - 1);
        return textRenderer.GetVisualRowOfPosition(coreTextbox.canvasText, line, cursorManager.CharacterPosition);
    }

    //The scrollbar range is updated while drawing. Text added since the last frame would otherwise not be reachable,
    //because the scrollbar clamps the new offset to its old range.
    private void ExtendVerticalScrollRange()
    {
        double maximum = textRenderer.GetVerticalScrollMaximum();
        if (verticalScrollBar.Maximum < maximum)
            verticalScrollBar.Maximum = maximum;
    }

    //like MoveUp / MoveDown: the column must not end up between the two halves of a surrogate pair (emoji)
    private void SetCursorCharacterToPreferred()
    {
        string line = textManager.GetLineText(cursorManager.LineNumber);
        int column = Math.Clamp(cursorManager.PreferredCharacterPosition.Value, 0, line.Length);
        cursorManager.CharacterPosition = TextElementHelper.SnapToTextElementStart(line, column);
    }

    public void UpdateScrollToShowCursor(bool update = true)
    {
        CancelSmoothScroll();
        zoomManager.ZoomAnchorLine = null;
        //calculated from the scroll offset and not from the last drawn frame, the offset can have changed since then
        double oldOffset = OffsetSource.VerticalOffset;
        double lineHeight = textRenderer.SingleLineHeight;
        if (lineHeight > 0)
        {
            textRenderer.EnsureExactVisibleWrapRows(coreTextbox.canvasText);
            double top = GetCursorVisualRow() * lineHeight;
            double visibleHeight = textRenderer.VisibleTextHeight;
            ExtendVerticalScrollRange();

            if (top + lineHeight > OffsetSource.VerticalOffset + visibleHeight + 0.5)
                OffsetSource.VerticalOffset = top + lineHeight - visibleHeight;
            else if (top < OffsetSource.VerticalOffset - 0.5)
                OffsetSource.VerticalOffset = top;
        }

        if (textRenderer.IsWordWrapEnabled)
        {
            //the caret position is read from this layout, also before the next frame is drawn
            textRenderer.UpdateCurrentLineTextLayout(coreTextbox.canvasText);
            if (!update)
                return;

            if (OffsetSource.VerticalOffset != oldOffset)
            {
                canvasHelper.UpdateAll();
                return;
            }

            //not scrolled: the text stays as it is, only the caret and the selection have to be drawn
            if (coreTextbox.selectionManager.HasSelection || coreTextbox.selectionRenderer.renderedSelectionLength > 0 || !coreTextbox.selectionManager.OldTextSelection.StartPosition.IsNull)
                canvasHelper.UpdateSelection();
            canvasHelper.UpdateCursor();
            return;
        }

        if (coreTextbox.canvasText != null && coreTextbox.longestLineManager != null)
        {
            EnsureHorizontalScrollBounds(coreTextbox.canvasText, coreTextbox.longestLineManager, false);
        }

        if (update)
            canvasHelper.UpdateAll();
    }

    public bool ScrollIntoViewHorizontal(CanvasControl canvasText, bool update = true)
    {
        if (coreTextbox.WordWrap)
            return false;

        float viewportWidth = canvasText != null && canvasText.ActualWidth > 10
            ? (float)canvasText.ActualWidth
            : (coreTextbox != null && coreTextbox.ActualWidth > 10 ? (float)coreTextbox.ActualWidth : 800f);

        if (_revealedCaret == CurrentCaret)
            return false;

        textRenderer.UpdateCurrentLineTextLayout(canvasText);
        float curPosInLine = GetCurrentCursorPixelPositionInLine();

        double visibleStart = OffsetSource.HorizontalOffset;
        double visibleEnd = visibleStart + viewportWidth;

        bool changed = false;
        if (curPosInLine < visibleStart + 3)
        {
            changed = true;
            OffsetSource.HorizontalOffset = Math.Max(curPosInLine - 3, horizontalScrollBar.Minimum);
        }
        else if (curPosInLine > visibleEnd)
        {
            changed = true;
            OffsetSource.HorizontalOffset = Math.Min(curPosInLine - viewportWidth + 5, horizontalScrollBar.Maximum + 5);
        }

        _revealedCaret = CurrentCaret;

        if (update)
            canvasHelper.UpdateAll();

        return changed;
    }

    /// <summary>
    /// Horizontally CENTERS the current cursor column in the viewport (NoWrap only). Unlike
    /// <see cref="ScrollIntoViewHorizontal"/> — which reveals the column at the nearest edge (so a match far
    /// to the right lands pinned against the right edge) — this places the column in the middle of the
    /// visible width, which is what "jump to a search match" wants. It records the resolved column in
    /// <see cref="_revealedCaret"/> so the per-draw <see cref="EnsureHorizontalScrollBounds"/> →
    /// <see cref="ScrollIntoViewHorizontal"/> pass sees the column as already handled and keeps the centered
    /// offset instead of re-revealing it at the edge.
    /// </summary>
    public bool ScrollCursorIntoViewHorizontallyCentered(CanvasControl canvasText, bool update = true)
    {
        if (coreTextbox.WordWrap)
        {
            if (OffsetSource.HorizontalOffset != 0)
                OffsetSource.HorizontalOffset = 0;
            _revealedCaret = null;
            return false;
        }

        float viewportWidth = canvasText != null && canvasText.ActualWidth > 10
            ? (float)canvasText.ActualWidth
            : (coreTextbox != null && coreTextbox.ActualWidth > 10 ? (float)coreTextbox.ActualWidth : 800f);

        textRenderer.UpdateCurrentLineTextLayout(canvasText);
        float curPosInLine = GetCurrentCursorPixelPositionInLine();

        double maxOffset = Math.Max(horizontalScrollBar.Minimum, horizontalScrollBar.Maximum);
        double target = Math.Clamp(curPosInLine - viewportWidth / 2, horizontalScrollBar.Minimum, maxOffset);

        bool changed = Math.Abs(target - OffsetSource.HorizontalOffset) > 0.5;
        if (changed)
            OffsetSource.HorizontalOffset = target;

        _revealedCaret = CurrentCaret;

        if (update)
            canvasHelper.UpdateAll();

        return changed;
    }

    /// <summary>
    /// Pixel X position of the current cursor column within its line, accounting for horizontal
    /// virtualization (long lines rendered as a moving slice). Shared by the edge-reveal
    /// <see cref="ScrollIntoViewHorizontal"/> and the centering
    /// <see cref="ScrollCursorIntoViewHorizontallyCentered"/> so both agree on where the column is.
    /// </summary>
    private float GetCurrentCursorPixelPositionInLine()
    {
        int charPosForLayout = cursorManager.currentCursorPosition.CharacterPosition;
        if (textRenderer.IsHorizontallyVirtualized)
            charPosForLayout -= textRenderer.HorizontalSliceStart;

        if (textRenderer.IsHorizontallyVirtualized && (charPosForLayout < 0 || textRenderer.CurrentLineTextLayout == null))
        {
            // Cursor is before the slice or the layout is unavailable; estimate the absolute position.
            return cursorManager.currentCursorPosition.CharacterPosition * textRenderer.CachedCharWidth;
        }

        if (textRenderer.IsHorizontallyVirtualized && charPosForLayout > textRenderer.RenderedText.Length)
        {
            // Cursor is beyond the slice; estimate the absolute position.
            return cursorManager.currentCursorPosition.CharacterPosition * textRenderer.CachedCharWidth;
        }

        if (textRenderer.CurrentLineTextLayout == null)
        {
            return cursorManager.currentCursorPosition.CharacterPosition * textRenderer.CachedCharWidth;
        }

        float pos = CursorHelper.GetCursorPositionInLine(
            textRenderer.CurrentLineTextLayout,
            new CursorPosition(charPosForLayout, cursorManager.currentCursorPosition.LineNumber),
            textRenderer.HorizontalSlicePixelOffset
        );

        if (pos <= 0 && cursorManager.currentCursorPosition.CharacterPosition > 0)
        {
            return cursorManager.currentCursorPosition.CharacterPosition * textRenderer.CachedCharWidth;
        }

        return pos;
    }

    public void EnsureHorizontalScrollBounds(CanvasControl canvasText, LongestLineManager longestLineManager, bool triggeredByCursor, bool forceRecalculateLongestLine = false)
    {
        float viewportWidth = canvasText != null && canvasText.ActualWidth > 10
            ? (float)canvasText.ActualWidth
            : (coreTextbox != null && coreTextbox.ActualWidth > 10 ? (float)coreTextbox.ActualWidth : 800f);

        if (textRenderer.IsWordWrapEnabled)
        {
            horizontalScrollBar.ViewportSize = viewportWidth;
            horizontalScrollBar.Maximum = 0;
            horizontalScrollBar.Value = 0;
            _revealedCaret = null;
            return;
        }

        longestLineManager.CheckRecalculateLongestLine(forceRecalculateLongestLine);

        //Apply longest width to scrollbar
        horizontalScrollBar.ViewportSize = viewportWidth;
        double maxScroll = longestLineManager.longestLineWidth.Width <= viewportWidth ? 0 : longestLineManager.longestLineWidth.Width - viewportWidth + (zoomManager.ZoomedFontSize / 2);
        horizontalScrollBar.Maximum = maxScroll;

        if (OffsetSource.HorizontalOffset > maxScroll)
        {
            OffsetSource.HorizontalOffset = maxScroll;
        }

        if(ScrollIntoViewHorizontal(canvasText, false))
        {
            if (triggeredByCursor)
                canvasHelper.UpdateText();
            else
                canvasHelper.UpdateCursor();
        }
    }

    public bool SmoothScrolling { get; set; } = true;

    // A XAML DispatcherTimer on purpose, see CaretBlinkManager.
    private DispatcherTimer _smoothScrollTimer;
    private double _targetVerticalOffset;
    private double _targetHorizontalOffset;
    private double _lastVerticalOffset;
    private double _lastHorizontalOffset;
    private bool _isSmoothScrollingVertical = false;
    private bool _isSmoothScrollingHorizontal = false;

    private void EnsureSmoothScrollTimer()
    {
        if (_smoothScrollTimer == null)
        {
            _smoothScrollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
            _smoothScrollTimer.Tick += OnSmoothScrollTimerTick;
        }

        if (!_smoothScrollTimer.IsEnabled)
        {
            _smoothScrollTimer.Start();
        }
    }

    internal void OnSmoothScrollTimerTick(object sender, object args)
    {
        bool stillScrolling = false;

        if (_isSmoothScrollingVertical)
        {
            double currentV = OffsetSource.VerticalOffset;
            double diffV = _targetVerticalOffset - currentV;
            //something else scrolled in the meantime (a key, the API), do not pull the view back
            if (Math.Abs(currentV - _lastVerticalOffset) > 0.01)
            {
                _isSmoothScrollingVertical = false;
            }
            else if (Math.Abs(diffV) <= 1.0)
            {
                OffsetSource.VerticalOffset = _targetVerticalOffset;
                _isSmoothScrollingVertical = false;
            }
            else
            {
                double stepV = diffV * 0.6;
                if (Math.Abs(stepV) < 1.0)
                    stepV = Math.Sign(diffV) * 1.0;

                OffsetSource.VerticalOffset = currentV + stepV;
                _lastVerticalOffset = OffsetSource.VerticalOffset;
                //the end of the document can be reached before the target, when the text got shorter
                if (_lastVerticalOffset == currentV)
                    _isSmoothScrollingVertical = false;
                else
                    stillScrolling = true;
            }
        }

        if (_isSmoothScrollingHorizontal)
        {
            double currentH = OffsetSource.HorizontalOffset;
            double diffH = _targetHorizontalOffset - currentH;
            if (Math.Abs(currentH - _lastHorizontalOffset) > 0.01)
            {
                _isSmoothScrollingHorizontal = false;
            }
            else if (Math.Abs(diffH) <= 1.0)
            {
                OffsetSource.HorizontalOffset = _targetHorizontalOffset;
                _isSmoothScrollingHorizontal = false;
            }
            else
            {
                double stepH = diffH * 0.6;
                if (Math.Abs(stepH) < 1.0)
                    stepH = Math.Sign(diffH) * 1.0;

                OffsetSource.HorizontalOffset = currentH + stepH;
                _lastHorizontalOffset = OffsetSource.HorizontalOffset;
                if (_lastHorizontalOffset == currentH)
                    _isSmoothScrollingHorizontal = false;
                else
                    stillScrolling = true;
            }
        }

        canvasHelper.UpdateAll();

        if (!stillScrolling)
        {
            _smoothScrollTimer?.Stop();
        }
    }

    public void CancelSmoothScroll()
    {
        _isSmoothScrollingVertical = false;
        _isSmoothScrollingHorizontal = false;
        if (_smoothScrollTimer != null && _smoothScrollTimer.IsEnabled)
        {
            _smoothScrollTimer.Stop();
        }
    }

    public void SmoothScrollVerticalBy(double deltaPixels)
    {
        if (verticalScrollBar == null)
            return;

        double maxOffset = Math.Max(0, verticalScrollBar.Maximum * DefaultVerticalScrollSensitivity);

        if (!SmoothScrolling)
        {
            CancelSmoothScroll();
            OffsetSource.VerticalOffset = Math.Clamp(OffsetSource.VerticalOffset + deltaPixels, 0, maxOffset);
            canvasHelper.UpdateAll();
            return;
        }

        if (!_isSmoothScrollingVertical)
        {
            _targetVerticalOffset = OffsetSource.VerticalOffset;
            _lastVerticalOffset = _targetVerticalOffset;
            _isSmoothScrollingVertical = true;
        }

        _targetVerticalOffset = Math.Clamp(_targetVerticalOffset + deltaPixels, 0, maxOffset);
        EnsureSmoothScrollTimer();
    }

    public void SmoothScrollHorizontalBy(double deltaPixels)
    {
        if (horizontalScrollBar == null)
            return;

        double maxOffset = Math.Max(0, horizontalScrollBar.Maximum);

        if (!SmoothScrolling)
        {
            CancelSmoothScroll();
            OffsetSource.HorizontalOffset = Math.Clamp(OffsetSource.HorizontalOffset + deltaPixels, 0, maxOffset);
            canvasHelper.UpdateAll();
            return;
        }

        if (!_isSmoothScrollingHorizontal)
        {
            _targetHorizontalOffset = OffsetSource.HorizontalOffset;
            _lastHorizontalOffset = _targetHorizontalOffset;
            _isSmoothScrollingHorizontal = true;
        }

        _targetHorizontalOffset = Math.Clamp(_targetHorizontalOffset + deltaPixels, 0, maxOffset);
        EnsureSmoothScrollTimer();
    }
}
