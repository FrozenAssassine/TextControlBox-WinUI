using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.AppContainer;
using TextControlBoxNS;
using TextControlBoxNS.Core;
using TextControlBoxNS.Core.Renderer;
using Windows.Foundation;

namespace TextControlBox.Tests.RegressionTests;

[TestClass]
public class LongLineFixTests
{
    private static CoreTextControlBox MakeCore(IEnumerable<string> lines, bool wordWrap = false, SyntaxHighlightID language = SyntaxHighlightID.None)
    {
        var core = TestHelper.MakeCoreTextbox(0);
        core.LoadLines(lines, autodetectTabsSpaces: false);
        core.WordWrap = wordWrap;
        if (language != SyntaxHighlightID.None)
            core.SyntaxHighlighting = TextControlBoxNS.TextControlBox.GetSyntaxHighlightingFromID(language);
        core.SetCursorPosition(0, 0, scrollIntoView: false);
        return core;
    }

    //runs the real drawing code against an offscreen target
    private static void DrawFrame(CoreTextControlBox core)
    {
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), 800, 600, 96);
        using var session = target.CreateDrawingSession();
        core.textRenderer.Draw(core.canvasText, new CanvasDrawEventArgs(session));
    }

    private static string JsonLine(int length)
    {
        var builder = new System.Text.StringBuilder();
        for (int i = 0; builder.Length < length; i++)
            builder.Append("{\"id\":").Append(i).Append(",\"ok\":true},");
        return builder.ToString(0, length);
    }

    private static int ColoredChars(CoreTextControlBox core, int start, int length)
        => core.textRenderer.AppliedHighlightRuns.Take(SyntaxHighlightingRenderer.MaxHighlightsPerFrame)
            .Sum(run => Math.Max(0, Math.Min(run.Start + run.Length, start + length) - Math.Max(run.Start, start)));

    // ── Highlighting limits ─────────────────────────────────────────────────────

    [UITestMethod]
    public void Highlighting_WideLines_AreColoredEverywhereOnScreen()
    {
        //far more than the 20.000 characters after which the highlighting used to be switched off
        var core = MakeCore(Enumerable.Range(0, 60).Select(_ => JsonLine(1_500)), language: SyntaxHighlightID.Json);

        foreach (double scroll in new[] { 0d, 4_000d, 2_000d })
        {
            core.scrollManager.OffsetSource.HorizontalOffset = scroll;
            DrawFrame(core);

            int column = (int)(core.scrollManager.HorizontalScroll / core.textRenderer.CachedCharWidth);
            foreach (int line in new[] { 0, core.textRenderer.NumberOfRenderedLines - 1 })
            {
                int index = line * (1_500 + core.textManager.NewLineCharacter.Length) + column;
                Assert.IsGreaterThan(20, ColoredChars(core, index, 60), $"scroll {scroll}, line {line}");
            }
        }
    }

    [UITestMethod]
    [DataRow(45_000)]
    [DataRow(120_000)]
    public void Highlighting_SlicedLines_AreColoredEverywhereOnScreen(int length)
    {
        var core = MakeCore(Enumerable.Range(0, 60).Select(_ => JsonLine(length)), language: SyntaxHighlightID.Json);
        foreach (double scroll in new[] { 0d, 100_000d })
        {
            core.scrollManager.horizontalScrollBar.Maximum = 1_000_000;
            core.scrollManager.OffsetSource.HorizontalOffset = scroll;
            DrawFrame(core);
            Assert.IsTrue(core.textRenderer.IsHorizontallyVirtualized);

            int column = (int)(core.scrollManager.HorizontalScroll / core.textRenderer.CachedCharWidth);
            foreach (int line in new[] { 0, core.textRenderer.NumberOfRenderedLines - 1 })
            {
                int index = core.textRenderer.GetRenderedLayoutIndexForDocument(line, column);
                Assert.IsGreaterThan(20, ColoredChars(core, index, 60), $"scroll {scroll}, line {line}");
            }
        }
    }

    [UITestMethod]
    public void Highlighting_WrappedLongLines_AreColoredAtEveryScrollPosition()
    {
        var core = MakeCore(Enumerable.Range(0, 5).Select(_ => JsonLine(19_000)), wordWrap: true, language: SyntaxHighlightID.Json);
        DrawFrame(core);
        var renderer = core.textRenderer;
        for (int row = 0; row < 300; row += 37)
        {
            core.scrollManager.OffsetSource.VerticalOffset = row * renderer.SingleLineHeight;
            DrawFrame(core);
            foreach (int visibleRow in new[] { 1, 15, 28 })
            {
                renderer.DrawnTextLayout.HitTest(0, (renderer.LayoutStartRowOffset + visibleRow + 0.5f) * renderer.SingleLineHeight, out var region);
                Assert.IsGreaterThan(20, ColoredChars(core, region.CharacterIndex, 60), $"scrolled to row {row}, visible row {visibleRow}");
            }
        }
    }

    [TestMethod]
    [DataRow(0, 40)]
    [DataRow(25, 60)]
    public void HighlightRunsInColumns_MatchTheFullResult(int columnStart, int columnEnd)
    {
        string[] lines = ["int a = 1; /* comment starts here and is long enough", "goes on over this line until", "here */ string text = \"some text in quotes\"; int b = 2;", "", "short"];
        var language = TextControlBoxNS.TextControlBox.GetSyntaxHighlightingFromID(SyntaxHighlightID.CSharp);
        language.CompileAllRegex();
        string text = string.Join("\n", lines);

        var full = Paint(SyntaxHighlightingRenderer.ComputeHighlightRuns(language, text, lines, "\n", false, int.MaxValue, int.MaxValue), text.Length);
        var part = Paint(SyntaxHighlightingRenderer.ComputeHighlightRunsInColumns(language, lines, "\n", false, columnStart, columnEnd), text.Length);

        int start = 0;
        foreach (string line in lines)
        {
            for (int column = columnStart; column < Math.Min(line.Length, columnEnd); column++)
                Assert.AreEqual(full[start + column], part[start + column], $"'{line}' column {column}");
            start += line.Length + 1;
        }

        static Windows.UI.Color?[] Paint(List<SyntaxHighlightingRenderer.HighlightRun> runs, int length)
        {
            var result = new Windows.UI.Color?[length];
            foreach (var run in runs)
                Array.Fill(result, run.Color, run.Start, run.Length);
            return result;
        }
    }

    // ── Horizontal scrolling ────────────────────────────────────────────────────

    [UITestMethod]
    public void HorizontalScroll_InAVeryLongLine_StaysWhereTheUserScrolled()
    {
        var core = MakeCore([new string('x', 200_000)]);
        core.SetCursorPosition(0, 500, scrollIntoView: false);
        DrawFrame(core);

        for (double offset = 5_000; offset < 100_000; offset += 7_000)
        {
            core.scrollManager.OffsetSource.HorizontalOffset = offset;
            DrawFrame(core);
            core.scrollManager.EnsureHorizontalScrollBounds(core.canvasText, core.longestLineManager, true);
            Assert.AreEqual(offset, core.scrollManager.OffsetSource.HorizontalOffset, 0.5);
        }
    }

    [UITestMethod]
    public void ManyLongLines_AreSliced_OnlyWhenTheColumnsAreExact()
    {
        var core = MakeCore(Enumerable.Repeat(new string('x', 45_000), 40));
        DrawFrame(core);
        Assert.IsTrue(core.textRenderer.IsHorizontallyVirtualized);
        Assert.IsLessThan(200_000, core.textRenderer.RenderedText.Length);

        core = MakeCore(Enumerable.Repeat("\t" + new string('x', 10_000), 40));
        DrawFrame(core);
        Assert.IsFalse(core.textRenderer.IsHorizontallyVirtualized);
    }

    // ── Virtualized wrapped lines ───────────────────────────────────────────────

    [UITestMethod]
    public void CaretInASecondVirtualizedLine_KeepsTheFrameState()
    {
        var core = MakeCore([JsonLine(30_000), "middle", JsonLine(30_000)], wordWrap: true);
        DrawFrame(core);
        var renderer = core.textRenderer;
        core.scrollManager.OffsetSource.VerticalOffset = (renderer.GetWrappedRowCount(0) - 5) * renderer.SingleLineHeight;
        DrawFrame(core);

        int sliceStart = renderer.VirtualizedLineSliceStart;
        Assert.AreEqual(0, renderer.VirtualizedLineIndex);
        Assert.IsLessThan(10_000, renderer.RenderedText.Length, "only the rows on screen of the second long line are needed");

        core.SetCursorPosition(2, 250, scrollIntoView: false);
        renderer.UpdateCurrentLineTextLayout(core.canvasText);

        Assert.AreEqual(0, renderer.VirtualizedLineIndex);
        Assert.AreEqual(sliceStart, renderer.VirtualizedLineSliceStart);

        //document position -> caret and selection index -> document position
        int index = renderer.GetRenderedCharacterIndexForDocumentCharacter(2, 250);
        Assert.AreEqual(250, renderer.GetDocumentCharacterIndexFromRenderedIndex(2, index));
        int layoutIndex = renderer.GetRenderedLayoutIndexForVirtualizedWrappedLine(2, 250);
        Assert.AreEqual(core.GetLineText(2).Substring(250, 5), renderer.RenderedText.Substring(layoutIndex, 5));
    }

    [UITestMethod]
    public void NormalWrappedLineAboveAVirtualizedOne_IsDrawnAtItsScrolledRow()
    {
        var core = MakeCore([string.Concat(Enumerable.Repeat("word ", 1_000)), JsonLine(30_000)], wordWrap: true);
        DrawFrame(core);
        var renderer = core.textRenderer;
        int scrolledRows = renderer.GetWrappedRowCount(0) - 3;
        core.scrollManager.OffsetSource.VerticalOffset = scrolledRows * renderer.SingleLineHeight;
        DrawFrame(core);

        Assert.AreEqual(1, renderer.VirtualizedLineIndex);
        Assert.AreEqual(scrolledRows, renderer.LayoutStartRowOffset);
        Assert.IsGreaterThanOrEqualTo(renderer.FullyVisibleRows, renderer.VirtualizedWrappedRowsToRender - scrolledRows);
    }

    // ── Links ───────────────────────────────────────────────────────────────────

    [UITestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void Links_AreFoundWhereTheyAreDrawn_WhenScrolled(bool wordWrap)
    {
        const string url = "https://example.com/page";
        string filler = string.Concat(Enumerable.Repeat("some text ", 300));
        var core = MakeCore([filler + url + " " + filler], wordWrap);
        DrawFrame(core);
        var renderer = core.textRenderer;

        var caret = renderer.DrawnTextLayout.GetCaretPosition(filler.Length + 5, false);
        if (wordWrap)
            core.scrollManager.OffsetSource.VerticalOffset = Math.Floor(caret.Y / renderer.SingleLineHeight - 3) * renderer.SingleLineHeight;
        else
            core.scrollManager.OffsetSource.HorizontalOffset = caret.X - 300;
        DrawFrame(core);

        double row = Math.Round((caret.Y - renderer.DrawnTextLayout.GetCaretPosition(0, false).Y) / renderer.SingleLineHeight);
        double x = caret.X + 2 - (wordWrap ? 0 : core.scrollManager.HorizontalScroll);
        double y = renderer.GetSelectionTopMargin() + renderer.SingleLineHeight / 2 + row * renderer.SingleLineHeight;
        Assert.IsTrue(x is > 0 and < 800 && y is > 0 and < 600, $"{x}/{y} is on screen");
        Assert.AreEqual(url, core.linkHighlightManager.GetLinkAt(new Point(x, y)));
        Assert.IsNull(core.linkHighlightManager.GetLinkAt(new Point(x, y + renderer.SingleLineHeight * 2)));
    }
}
