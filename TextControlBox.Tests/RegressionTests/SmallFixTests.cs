using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.AppContainer;
using TextControlBoxNS;
using TextControlBoxNS.Core;
using TextControlBoxNS.Core.Renderer;
using TextControlBox.Tests.SyntaxHighlighting;
using Windows.Foundation;

namespace TextControlBox.Tests.RegressionTests;

[TestClass]
public class SmallFixTests
{
    private static CoreTextControlBox MakeCore(string text, bool wordWrap = false)
    {
        var core = TestHelper.MakeCoreTextbox(0);
        core.LoadText(text, autodetectTabsSpaces: false);
        core.WordWrap = wordWrap;
        core.SetCursorPosition(0, 0, scrollIntoView: false);
        return core;
    }

    private static string Words(int seed, int count) => string.Join(" ", Enumerable.Range(0, count).Select(i => new string((char)('a' + (seed + i) % 26), 3 + (seed * 7 + i) % 9)));

    private static void AssertWrapRowsAreExact(CoreTextControlBox core, string step)
    {
        var renderer = core.textRenderer;
        renderer.EnsureWrapMetrics(core.canvasText);
        int start = 0;
        for (int i = 0; i < core.NumberOfLines; i++)
        {
            string line = core.GetLineText(i);
            int expected = line.Length == 0 ? 1 : renderer.MeasureWrappedRowCountWithLayout(core.canvasText, line);
            Assert.AreEqual(expected, renderer.GetWrappedRowCount(i), $"{step}: line {i}");
            Assert.AreEqual(start, renderer.GetLineVisualStartRow(i), $"{step}: start of line {i}");
            start += expected;
        }
    }

    // ── Word wrap rows after edits ──────────────────────────────────────────────

    [UITestMethod]
    public void WrapRows_StayExact_AfterEveryKindOfEdit()
    {
        var core = MakeCore(string.Join("\n", Enumerable.Range(0, 60).Select(i => Words(i, i % 40))), wordWrap: true);
        AssertWrapRowsAreExact(core, "loaded");
        var random = new Random(3);

        for (int i = 0; i < 80; i++)
        {
            int line = random.Next(core.NumberOfLines);
            int other = Math.Min(core.NumberOfLines - 1, line + random.Next(5));
            string step;
            switch (random.Next(9))
            {
                case 0: step = "enter"; core.SetCursorPosition(line, core.GetLineText(line).Length / 2, false); core.textActionManager.AddNewLine(); break;
                case 1: step = "delete line"; core.DeleteLine(line); break;
                case 2: step = "add line"; core.AddLine(line, Words(i, 30)); break;
                case 3: step = "add lines"; core.AddLines(line, [Words(i, 50), "", Words(i, 3)]); break;
                case 4: step = "set line"; core.SetLineText(line, Words(i, random.Next(60))); break;
                case 5:
                    step = "replace lines with as many lines";
                    core.selectionManager.SetSelection(line, 0, other, core.GetLineText(other).Length);
                    core.textActionManager.AddCharacter(string.Join("\n", Enumerable.Range(0, other - line + 1).Select(n => Words(n + i, (n * 13) % 50))));
                    break;
                case 6: step = "undo"; core.Undo(); break;
                case 7: step = "redo"; core.Redo(); break;
                default: step = "duplicate"; core.DuplicateLine(line); break;
            }
            AssertWrapRowsAreExact(core, $"{i} {step}");
        }
    }

    [UITestMethod]
    public void WrapRows_AreMeasuredAgain_WhenTheFontChanges()
    {
        var core = MakeCore(string.Join("\n", Enumerable.Range(0, 30).Select(i => Words(i, 30))), wordWrap: true);
        AssertWrapRowsAreExact(core, "loaded");
        core.FontSize = 30;
        AssertWrapRowsAreExact(core, "bigger font");
        core.ZoomFactor = 50;
        AssertWrapRowsAreExact(core, "zoomed");
    }

    // ── Undo ────────────────────────────────────────────────────────────────────

    [UITestMethod]
    public void Paste_IsItsOwnUndoStep()
    {
        var core = MakeCore("");
        core.textActionManager.AddCharacter("a");
        core.textActionManager.PasteText("word", null);
        core.textActionManager.AddCharacter("b");

        core.Undo();
        Assert.AreEqual("aword", core.GetText());
        core.Undo();
        Assert.AreEqual("a", core.GetText());
    }

    [UITestMethod]
    public void EnterOverASelection_RaisesOneTextChanged()
    {
        var core = MakeCore("hello world");
        int raised = 0;
        core.eventsManager.TextChanged += () => raised++;
        core.SetSelection(2, 3);
        core.textActionManager.AddNewLine();
        Assert.AreEqual(1, raised);
        Assert.AreEqual(2, core.NumberOfLines);
    }

    // ── Cursor ──────────────────────────────────────────────────────────────────

    [UITestMethod]
    public void HomeAndEnd_LeaveNoTrailingCursor()
    {
        var core = MakeCore("hello world");
        foreach (var key in new[] { Windows.System.VirtualKey.Home, Windows.System.VirtualKey.End })
        {
            core.cursorManager.CharacterPosition = 4;
            core.cursorManager.IsTrailing = true;
            core.currentLineManager.UpdateCurrentLine(0);
            core.HandleKeyDown(key);
            Assert.IsFalse(core.cursorManager.IsTrailing, key.ToString());
        }
    }

    [UITestMethod]
    public void MultiLineInsert_AtTheEndOfAWrappedRow_GoesBehindTheCharacter()
    {
        var core = MakeCore("abcdef");
        core.cursorManager.CharacterPosition = 2;
        core.cursorManager.IsTrailing = true; //the cursor is drawn behind the c

        core.textActionManager.AddCharacter("1" + core.textManager.NewLineCharacter + "2");

        CollectionAssert.AreEqual(new[] { "abc1", "2def" }, core.Lines.ToArray());
    }

    [UITestMethod]
    [DataRow("   aligned", "   ")]
    [DataRow("     * comment", "     ")]
    [DataRow("    block", "    ")]
    [DataRow("none", "")]
    public void Enter_KeepsTheIndentation(string line, string expected)
    {
        var core = MakeCore(line);
        core.UseSpacesInsteadTabs = true;
        core.NumberOfSpacesForTab = 4;
        core.LoadText(line, autodetectTabsSpaces: false);
        core.SetCursorPosition(0, line.Length, false);
        core.textActionManager.AddNewLine();
        Assert.AreEqual(expected, core.GetLineText(1));
    }

    // ── Longest line ────────────────────────────────────────────────────────────

    [UITestMethod]
    public void LongestLine_CountsTabsAndWideCharacters()
    {
        var core = MakeCore("0123456789012345678901234567890\n\t\t\t\t\t\t\t\t\t\tx\nabc");
        core.longestLineManager.Recalculate();
        Assert.AreEqual(1, core.longestLineManager.longestIndex);

        core = MakeCore("01234567890123456789\n日本語日本語日本語日本語日本語\nabc");
        core.longestLineManager.Recalculate();
        Assert.AreEqual(1, core.longestLineManager.longestIndex);

        core.SetCursorPosition(2, 3, false);
        core.textActionManager.AddCharacter(new string('m', 40));
        Assert.AreEqual(2, core.longestLineManager.longestIndex);
    }

    // ── Scrolling ───────────────────────────────────────────────────────────────

    [UITestMethod]
    public void SmoothScroll_StopsWhenTheTargetCanNotBeReachedOrSomethingElseScrolled()
    {
        var core = MakeCore(string.Join("\n", Enumerable.Repeat("x", 1_000)));
        core.textRenderer.CalculateLinesToRender();
        var scroll = core.scrollManager;

        scroll.SmoothScrollVerticalBy(3_000);
        scroll.OnSmoothScrollTimerTick(null!, null!);
        double before = scroll.OffsetSource.VerticalOffset;
        Assert.IsGreaterThan(0d, before);

        //a key scrolled somewhere else
        scroll.OffsetSource.VerticalOffset = 100;
        for (int i = 0; i < 5; i++)
            scroll.OnSmoothScrollTimerTick(null!, null!);
        Assert.AreEqual(100, scroll.OffsetSource.VerticalOffset, 0.01);
    }

    // ── Input ───────────────────────────────────────────────────────────────────

    [UITestMethod]
    public void TextWaitingInTheInputBox_IsInsertedBeforeTheNextKey_AndOnlyOnce()
    {
        var core = MakeCore("");
        //typed, but the TextChanged event of the box did not arrive yet
        core.InputHandler.isReadOnly = false;
        ((Microsoft.UI.Xaml.Controls.TextBox)core.InputHandler).Text = "a";

        core.FlushTypedText(modifierJustPressed: true);
        Assert.AreEqual("a", core.GetText());
        core.FlushTypedText(modifierJustPressed: false);
        Assert.AreEqual("a", core.GetText());
    }

    // ── Languages ───────────────────────────────────────────────────────────────

    [TestMethod]
    public void CSharp_CommentEndingWithTwoStars_EndsThere()
    {
        var language = TextControlBoxNS.TextControlBox.GetSyntaxHighlightingFromID(SyntaxHighlightID.CSharp);
        HighlightSimulator.AssertColor(language, "/** text **/ int a;", "/** text **/", "#646464");
        HighlightSimulator.AssertNotColor(language, "/** text **/ int a; /* b */", "int", "#646464");
    }

    [TestMethod]
    [DataRow("mov eax, ebx", "ebx")]
    [DataRow("mov eax,ebx", "ebx")]
    [DataRow("mov [esi+4], eax", "esi")]
    public void X86_RegistersAreHighlighted(string text, string register)
    {
        var language = TextControlBoxNS.TextControlBox.GetSyntaxHighlightingFromID(SyntaxHighlightID.x86Assembly);
        HighlightSimulator.AssertColor(language, text, register, "#c4aa00");
    }
}
