using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI.Xaml.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.AppContainer;
using TextControlBoxNS;
using TextControlBoxNS.Core;
using TextControlBoxNS.Helper;
using Windows.System;

namespace TextControlBox.Tests.RegressionTests;

[TestClass]
public class AuditFixTests
{
    private static CoreTextControlBox MakeCore(IEnumerable<string> lines, bool wordWrap = false)
    {
        var core = TestHelper.MakeCoreTextbox(0);
        core.LoadLines(lines);
        core.WordWrap = wordWrap;
        core.SetCursorPosition(0, 0, scrollIntoView: false);
        core.scrollManager.OffsetSource.VerticalOffset = 0;
        SimulateFrame(core);
        return core;
    }

    //What a draw does with the scroll state
    private static void SimulateFrame(CoreTextControlBox core) => core.textRenderer.UpdateRenderedLineRange(core.canvasText);

    private static void AssertCaretVisible(CoreTextControlBox core, string message)
    {
        var renderer = core.textRenderer;
        int row = renderer.GetVisualRowOfPosition(core.canvasText, core.cursorManager.LineNumber, core.cursorManager.CharacterPosition);
        double top = row * (double)renderer.SingleLineHeight + renderer.TopInset - core.scrollManager.OffsetSource.VerticalOffset;
        double bottom = top + renderer.SingleLineHeight;
        Assert.IsTrue(top >= 0 && bottom <= renderer.ViewportHeight + 1,
            $"{message}: caret at {top}..{bottom}, viewport height {renderer.ViewportHeight}");
    }

    private static List<string> WrappingLines(int count)
        => Enumerable.Range(0, count).Select(i => i + " " + string.Concat(Enumerable.Repeat("word ", 80))).ToList();

    // ── 1: caret below the viewport ─────────────────────────────────────────────

    [UITestMethod]
    public void ArrowDown_PastBottomEdge_KeepsCaretVisible()
    {
        var core = MakeCore(TestHelper.MakeLines(300));
        for (int i = 0; i < 120; i++)
        {
            core.HandleKeyDown(VirtualKey.Down);
            SimulateFrame(core);
            AssertCaretVisible(core, "line " + core.cursorManager.LineNumber);
        }
    }

    [UITestMethod]
    public void Enter_PastBottomEdge_KeepsCaretVisible()
    {
        var core = MakeCore(TestHelper.MakeLines(300));
        for (int i = 0; i < 80; i++)
        {
            core.textActionManager.AddNewLine();
            SimulateFrame(core);
            AssertCaretVisible(core, "enter " + i);
        }
    }

    [UITestMethod]
    public void DuplicateLine_PastBottomEdge_KeepsCaretVisible()
    {
        var core = MakeCore(TestHelper.MakeLines(300));
        for (int i = 0; i < 80; i++)
        {
            core.textActionManager.DuplicateLine(core.cursorManager.LineNumber);
            SimulateFrame(core);
            AssertCaretVisible(core, "duplicate " + i);
        }
    }

    [UITestMethod]
    public void PageDownAndUp_KeepsCaretVisible_AndSkipsNoLine()
    {
        var core = MakeCore(TestHelper.MakeLines(500));
        for (int i = 0; i < 5; i++)
        {
            int before = core.cursorManager.LineNumber;
            core.HandleKeyDown(VirtualKey.PageDown);
            SimulateFrame(core);
            AssertCaretVisible(core, "page down " + i);
            Assert.IsTrue(core.cursorManager.LineNumber - before <= core.textRenderer.FullyVisibleRows, "lines were skipped");
        }
        for (int i = 0; i < 5; i++)
        {
            core.HandleKeyDown(VirtualKey.PageUp);
            SimulateFrame(core);
            AssertCaretVisible(core, "page up " + i);
        }
        Assert.AreEqual(0, core.cursorManager.LineNumber);
    }

    // ── 6: scrolling in wrapped documents ───────────────────────────────────────

    [UITestMethod]
    public void WordWrap_ScrollLineIntoView_ShowsTheLine()
    {
        var core = MakeCore(WrappingLines(200), wordWrap: true);
        Assert.IsTrue(core.textRenderer.GetWrappedRowCount(150) > 1, "test needs wrapped lines");

        core.SetCursorPosition(150, 0, scrollIntoView: false);
        core.ScrollLineIntoView(150);
        SimulateFrame(core);

        AssertCaretVisible(core, "line 150");
    }

    [UITestMethod]
    public void WordWrap_FindNext_ShowsTheMatch()
    {
        var lines = WrappingLines(200);
        lines[150] += "needle";
        var core = MakeCore(lines, wordWrap: true);

        core.BeginSearch("needle", false, true);
        Assert.AreEqual(SearchResult.Found, core.FindNext());
        SimulateFrame(core);

        Assert.AreEqual(150, core.cursorManager.LineNumber);
        AssertCaretVisible(core, "match");
    }

    [UITestMethod]
    public void WordWrap_PageDownAndUp_MovesOnePage()
    {
        var core = MakeCore(WrappingLines(200), wordWrap: true);
        int page = core.textRenderer.FullyVisibleRows;
        int Row() => core.textRenderer.GetVisualRowOfPosition(core.canvasText, core.cursorManager.LineNumber, core.cursorManager.CharacterPosition);

        for (int i = 1; i <= 4; i++)
        {
            core.HandleKeyDown(VirtualKey.PageDown);
            SimulateFrame(core);
            Assert.AreEqual(i * page, Row());
            Assert.AreEqual(i * page * (double)core.textRenderer.SingleLineHeight, core.scrollManager.OffsetSource.VerticalOffset, 1);
            AssertCaretVisible(core, "page down " + i);
        }
        for (int i = 3; i >= 0; i--)
        {
            core.HandleKeyDown(VirtualKey.PageUp);
            SimulateFrame(core);
            Assert.AreEqual(i * page, Row());
            AssertCaretVisible(core, "page up " + i);
        }
    }

    // ── 2: indentation detection ────────────────────────────────────────────────

    [UITestMethod]
    [DataRow(2)]
    [DataRow(4)]
    public void DetectTabsSpaces_BlockComments_AreNoIndentation(int size)
    {
        string i1 = new(' ', size), i2 = new(' ', size * 2);
        string text = string.Join("\n",
            "/**", " * File", " */", "class A {",
            i1 + "/**", i1 + " * Doc", i1 + " */", i1 + "void B() {", i2 + "call();", i1 + "}",
            i1 + "/**", i1 + " * Doc", i1 + " */", i1 + "void C() {", i2 + "call();", i1 + "}", "}");

        Assert.AreEqual((true, size), TabsSpacesHelper.DetectTabsSpaces(text));

        var core = TestHelper.MakeCoreTextbox(0);
        core.LoadText(text);
        Assert.AreEqual(size, core.NumberOfSpacesForTab);
        Assert.AreEqual((true, size), TabsSpacesHelper.DetectTabsSpaces(core.textManager.totalLines));
    }

    // ── 3: missing TextChanged ──────────────────────────────────────────────────

    [UITestMethod]
    public void Delete_WithSelection_RaisesTextChangedOnce()
    {
        var core = MakeCore(["hello world"]);
        int raised = 0;
        core.eventsManager.TextChanged += () => raised++;

        core.SetSelection(0, 5);
        core.Delete();

        Assert.AreEqual(" world", core.GetText());
        Assert.AreEqual(1, raised);
    }

    [UITestMethod]
    public void MoveLine_RaisesTextChanged_OnlyWhenALineMoved()
    {
        var core = MakeCore(["a", "b"]);
        int raised = 0;
        core.eventsManager.TextChanged += () => raised++;

        core.HandleKeyDown(VirtualKey.Up, menu: true); //already the first line
        Assert.AreEqual(0, raised);

        core.HandleKeyDown(VirtualKey.Down, menu: true);
        Assert.AreEqual("b", core.GetLineText(0));
        Assert.AreEqual(1, raised);
    }

    // ── 4: LoadLines ────────────────────────────────────────────────────────────

    [UITestMethod]
    public void LoadLines_FromOwnLines_KeepsTheText()
    {
        var core = MakeCore(["a  ", "b  ", "c"]);

        core.LoadLines(core.Lines);
        CollectionAssert.AreEqual(new[] { "a  ", "b  ", "c" }, core.Lines.ToArray());

        core.LoadLines(core.Lines.Select(x => x.TrimEnd()));
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, core.Lines.ToArray());
    }

    [UITestMethod]
    public void LoadLines_SourceThrows_KeepsTextAndUndo()
    {
        static IEnumerable<string> Failing()
        {
            yield return "x";
            throw new InvalidOperationException("read error");
        }

        var core = MakeCore(["a", "b"]);
        core.SetLineText(0, "changed");

        Assert.ThrowsExactly<InvalidOperationException>(() => core.LoadLines(Failing()));

        CollectionAssert.AreEqual(new[] { "changed", "b" }, core.Lines.ToArray());
        Assert.IsTrue(core.CanUndo);
    }

    // ── 5: font changes ─────────────────────────────────────────────────────────

    [UITestMethod]
    public void FontSize_ChangedAtRuntime_UpdatesTextAndMetrics()
    {
        var core = MakeCore(TestHelper.MakeLines(300));
        core.textRenderer.EnsureTextFormat();
        core.textRenderer.NeedsUpdateTextLayout = false;
        core.longestLineManager.needsRecalculation = false;
        float oldHeight = core.textRenderer.SingleLineHeight;

        core.FontSize = core.FontSize + 10;
        core.textRenderer.EnsureTextFormat();

        Assert.AreEqual(core.RenderedFontSize, core.textRenderer.TextFormat.FontSize, 0.01f);
        Assert.IsTrue(core.textRenderer.SingleLineHeight > oldHeight);
        Assert.IsTrue(core.textRenderer.NeedsUpdateTextLayout, "the drawn layout has to be rebuilt");
        Assert.IsTrue(core.longestLineManager.needsRecalculation);
    }

    [UITestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void FontSize_ChangedWhileScrolled_KeepsTheTopLine(bool wordWrap)
    {
        var core = MakeCore(WrappingLines(300), wordWrap);
        core.scrollManager.ScrollLineToTop(100);
        SimulateFrame(core);
        Assert.AreEqual(100, core.textRenderer.NumberOfStartLine);

        core.FontSize = core.FontSize + 10;
        SimulateFrame(core);

        Assert.AreEqual(100, core.textRenderer.NumberOfStartLine);
    }

    [UITestMethod]
    public void FontFamily_ChangedAtRuntime_RebuildsTheLayout()
    {
        var core = MakeCore(TestHelper.MakeLines(10));
        core.textRenderer.EnsureTextFormat();
        core.textRenderer.NeedsUpdateTextLayout = false;

        core.FontFamily = new FontFamily("Courier New");
        core.textRenderer.EnsureTextFormat();

        Assert.AreEqual("Courier New", core.textRenderer.TextFormat.FontFamily);
        Assert.IsTrue(core.textRenderer.NeedsUpdateTextLayout);
    }

    //XAML attributes are set before the control is loaded
    [UITestMethod]
    public void Font_SetBeforeLoad_IsApplied()
    {
        var textbox = new TextControlBoxNS.TextControlBox { FontSize = 30, FontFamily = new FontFamily("Courier New") };
        Assert.AreEqual(30f, textbox.RenderedFontSize);

        textbox.LoadText("abc");
        Assert.AreEqual("abc", textbox.GetText());
    }

    // ── 7: ReplaceNext after FindNext ───────────────────────────────────────────

    [UITestMethod]
    public void ReplaceNext_AfterFindNext_ReplacesTheSelectedMatch()
    {
        var core = MakeCore(["foo foo foo"]);
        core.BeginSearch("foo", false, true);

        Assert.AreEqual(SearchResult.Found, core.FindNext());
        Assert.AreEqual(SearchResult.Found, core.ReplaceNext("bar"));
        Assert.AreEqual("bar foo foo", core.GetText());

        Assert.AreEqual(SearchResult.Found, core.ReplaceNext("bar"));
        Assert.AreEqual("bar bar foo", core.GetText());

        core.Undo();
        core.Undo();
        Assert.AreEqual("foo foo foo", core.GetText());
    }

    [UITestMethod]
    public void ReplaceNext_SelectionIsNoMatch_ReplacesTheNextMatch()
    {
        var core = MakeCore(["abc foo"]);
        core.BeginSearch("foo", false, true);
        core.SetSelection(0, 3);

        core.ReplaceNext("bar");

        Assert.AreEqual("abc bar", core.GetText());
    }

    // ── 8: exceptions in handlers of the host ───────────────────────────────────

    [UITestMethod]
    public void HostException_InTextChanged_KeepsUndoHistory()
    {
        if (System.Diagnostics.Debugger.IsAttached)
            Assert.Inconclusive("the safety net is off with a debugger attached");

        var core = MakeCore(["abc"]);
        core.eventsManager.TextChanged += () => throw new InvalidOperationException("bug in the host");

        try { core.textActionManager.AddCharacter("x"); Assert.Fail("the exception must reach the caller"); }
        catch (InvalidOperationException ex) when (core.HandleInternalError(ex)) { }

        Assert.AreEqual("xabc", core.GetText());
        Assert.IsTrue(core.CanUndo, "undo history was cleared");

        //an exception of the control itself still clears it
        core.HandleInternalError(new InvalidOperationException("internal"));
        Assert.IsFalse(core.CanUndo);
    }

    [UITestMethod]
    public void Undo_RaisesTextChanged_WithRestoredCursor()
    {
        var core = MakeCore(["a"]);
        core.textActionManager.AddCharacter(core.stringManager.CleanUpString("1\n2\n3\n4"));
        Assert.AreEqual(3, core.cursorManager.LineNumber);

        int line = -1;
        core.eventsManager.TextChanged += () => { line = core.cursorManager.LineNumber; core.GetLineText(line); };
        core.Undo();
        Assert.AreEqual(0, line);

        core.Redo();
        Assert.AreEqual(3, line);
    }

    [UITestMethod]
    public void SearchLines_FollowTheText_WithoutTextChangedSubscriber()
    {
        var core = MakeCore(["foo", "x"]);
        core.BeginSearch("foo", false, true);

        core.AddLine(0, "new");

        CollectionAssert.AreEqual(new[] { 1 }, core.searchManager.MatchingSearchLines);
    }
}
