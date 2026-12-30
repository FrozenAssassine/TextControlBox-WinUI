using Collections.Pooled;
using Microsoft.Graphics.Canvas;
using System;
using TextControlBoxNS.Core.Renderer;
using TextControlBoxNS.Core.Selection;
using TextControlBoxNS.Core.Text;
using TextControlBoxNS.Helper;
using Windows.Foundation;

namespace TextControlBoxNS.Core;

internal class LongestLineManager
{
    public int longestLineLength = 0;

    private int _longestIndex = 0;
    public int longestIndex
    {
        get => _longestIndex;
        set
        {
            _longestIndex = value;
            Recalculate(value);
        }
    }
    public bool needsRecalculation = true;

    public Size longestLineWidth { get; private set; }

    public bool HasLongestLineChanged = false;
    private SelectionManager selManager;
    private TextManager textManager;
    private TextRenderer textRenderer;

    public void Init(SelectionManager selManager, TextManager textManager, TextRenderer textRenderer)
    {
        this.selManager = selManager;
        this.textManager = textManager;
        this.textRenderer = textRenderer;
    }

    //Get the longest line in the textbox
    public int GetLongestLineIndex(PooledList<string> totalLines)
    {
        var span = totalLines.Span;
        int longestIndex = 0;
        double oldWidth = 0;

        for (int i = 0; i < span.Length; i++)
        {
            //a line is at most MaxColumnsPerChar times wider than its length, most lines are ruled out by that
            if (span[i].Length * MaxColumnsPerChar <= oldWidth)
                continue;

            double width = GetWidthInColumns(span[i]);
            if (width > oldWidth)
            {
                longestIndex = i;
                oldWidth = width;
            }
        }
        return longestIndex;
    }
    //the tab stop is 3 times the font size, that is about 5.5 characters in a monospace font
    private const double TabColumns = 5.5;
    private const double MaxColumnsPerChar = TabColumns;

    /// <summary>Approximate width of a line in characters, tabs and east asian characters are wider than one.</summary>
    internal static double GetWidthInColumns(string line)
    {
        if (!line.AsSpan().ContainsAnyExceptInRange(' ', '~'))
            return line.Length;

        double width = 0;
        foreach (char c in line)
        {
            if (c == '\t')
                width = (Math.Floor(width / TabColumns + 0.001) + 1) * TabColumns;
            else if (c is >= '\u1100' and <= '\u115F' or >= '\u2E80' and <= '\uA4CF' or >= '\uAC00' and <= '\uD7A3' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFF60')
                width += 1.82;
            else
                width++;
        }
        return width;
    }

    /// <summary>Has to be called when one line changed, measures it when it is the widest one now.</summary>
    public void CheckChangedLine(int index)
    {
        if (index < 0 || index >= textManager.LinesCount || longestIndex >= textManager.LinesCount)
        {
            needsRecalculation = true;
            return;
        }
        if (index == longestIndex || GetWidthInColumns(textManager.GetLineText(index)) > GetWidthInColumns(textManager.GetLineText(longestIndex)))
            longestIndex = index;
    }

    public int GetLongestLineLength(string text)
    {
        int maxLength = 0;
        int currentLength = 0;
        ReadOnlySpan<char> spanText = text.AsSpan();
        foreach (char c in spanText)
        {
            if (c == '\n' ||c == '\r')
            {
                if (currentLength > maxLength)
                    maxLength = currentLength;
                currentLength = 0;
            }
            else
            {
                currentLength++;
            }
        }
        if (currentLength > maxLength)
            maxLength = currentLength;
        return maxLength;
    }

    public void MeasureActualLineLength()
    {
        if (textManager.LinesCount == 0)
        {
            _longestIndex = 0;
            longestLineLength = 0;
            longestLineWidth = new Size(0, textRenderer?.SingleLineHeight ?? 0);
            return;
        }

        if (_longestIndex >= textManager.LinesCount)
        {
            _longestIndex = GetLongestLineIndex(textManager.totalLines);
        }

        longestLineLength = textManager.totalLines[_longestIndex].Length;
        textRenderer?.EnsureTextFormat();
        if (textRenderer?.TextFormat != null)
        {
            if (longestLineLength >= TextRenderer.HorizontalVirtualizationThreshold)
            {
                float charWidth = textRenderer.CachedCharWidth;
                longestLineWidth = new Size(longestLineLength * charWidth, textRenderer.SingleLineHeight);
            }
            else
            {
                //typing at the end of the longest line measures it on every key, a layout of a long line takes milliseconds
                string line = textManager.totalLines[_longestIndex];
                float monospaceWidth = textRenderer.GetMonospaceLineWidth(line);
                longestLineWidth = monospaceWidth >= 0
                    ? new Size(monospaceWidth, textRenderer.SingleLineHeight)
                    : Utils.MeasureLineLenght(CanvasDevice.GetSharedDevice(), line, textRenderer.TextFormat);
            }
        }
    }

    public void Recalculate(int index = -1)
    {
        needsRecalculation = false;
        if (index == -1 || index >= textManager.LinesCount)
            _longestIndex = GetLongestLineIndex(textManager.totalLines);
        else
            _longestIndex = index;

        MeasureActualLineLength();
        HasLongestLineChanged = true;
    }

    public void CheckRecalculateLongestLine(string text)
    {
        int lengt = GetLongestLineLength(text);
        if (lengt > longestLineLength)
        {
            Recalculate();
        }
    }

    public void CheckRecalculateLongestLine(bool force = false)
    {
        if (needsRecalculation || force || _longestIndex >= textManager.LinesCount)
        {
            Recalculate();
        }
    }
    public void CheckSelection()
    {
        if (!selManager.HasSelection)
            return;

        var sel = selManager.OrderTextSelectionSeparated();
        if (sel.startLine != sel.endLine ||
            selManager.currentTextSelection.IsLineInSelection(_longestIndex) ||
            sel.startLine <= _longestIndex ||
            _longestIndex >= textManager.LinesCount)
        {
            needsRecalculation = true;
        }
    }
}
