using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.VisualStudio.TestTools.UnitTesting.AppContainer;
using TextControlBoxNS;
using TextControlBoxNS.Core;

namespace TextControlBox.Tests.RegressionTests;

[TestClass]
public class ApiFixTests
{
    private static CoreTextControlBox MakeCore(string text)
    {
        var core = TestHelper.MakeCoreTextbox(0);
        core.LoadText(text, autodetectTabsSpaces: false);
        core.SetCursorPosition(0, 0, scrollIntoView: false);
        return core;
    }

    [UITestMethod]
    public void PublicApi_BeforeLoad_DoesNotThrow()
    {
        var textbox = new TextControlBoxNS.TextControlBox();
        Assert.AreEqual(1, textbox.NumberOfLines);
        textbox.SelectAll();
        textbox.SetCursorPosition(5, 5, scrollIntoView: false);
        Assert.AreEqual("", textbox.GetText());
    }

    [UITestMethod]
    public void CursorPosition_SetBeforeLoad_IsKept()
    {
        var core = new CoreTextControlBox();
        core.LoadLines(["a", "bcd"]);
        core.SetCursorPosition(1, 2, scrollIntoView: false);

        core.InitialiseOnStart();

        Assert.AreEqual(1, core.cursorManager.LineNumber);
        Assert.AreEqual(2, core.cursorManager.CharacterPosition);
    }

    [UITestMethod]
    public void SetCursorPosition_ClearsSelection()
    {
        var core = MakeCore("hello world");
        core.SetSelection(0, 5);
        core.SetCursorPosition(0, 11, scrollIntoView: false);

        core.textActionManager.AddCharacter("!");

        Assert.AreEqual("hello world!", core.GetText());
    }

    [UITestMethod]
    public void CursorPosition_Getter_ReturnsASnapshot()
    {
        var textbox = TestHelper.MakeTextbox(10);
        textbox.SetCursorPosition(1, 1, scrollIntoView: false);
        var saved = textbox.CursorPosition;
        textbox.SetCursorPosition(5, 2, scrollIntoView: false);

        textbox.CursorPosition = saved;

        Assert.AreEqual(1, textbox.CursorPosition.LineNumber);
        Assert.AreEqual(1, textbox.CursorPosition.CharacterPosition);
    }

    // ── Paste ───────────────────────────────────────────────────────────────────

    [UITestMethod]
    public void Paste_ForeignTextWithLineBreak_InsertsAtCursor()
    {
        var core = MakeCore("abcd");
        core.SetCursorPosition(0, 2, scrollIntoView: false);

        core.textActionManager.PasteText("X\n", lineCopyText: null);

        CollectionAssert.AreEqual(new[] { "abX", "cd" }, core.Lines.ToArray());
    }

    [UITestMethod]
    public void Paste_OwnLineCopy_InsertsAWholeLine()
    {
        var core = MakeCore("abcd");
        core.SetCursorPosition(0, 2, scrollIntoView: false);

        core.textActionManager.PasteText("abcd\n", lineCopyText: "abcd\n");

        CollectionAssert.AreEqual(new[] { "abcd", "abcd" }, core.Lines.ToArray());
    }

    [UITestMethod]
    public void Paste_OverWholeSelectedLine_AddsNoEmptyLine()
    {
        var core = MakeCore("a\nb\nc");
        core.SelectLine(1);
        string copied = core.SelectedText;

        core.textActionManager.PasteText(copied, lineCopyText: null);

        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, core.Lines.ToArray());
    }

    [UITestMethod]
    public void Paste_Bracket_ReplacesSelection_TypingSurrounds()
    {
        var core = MakeCore("abc");
        core.SyntaxHighlighting = TextControlBoxNS.TextControlBox.GetSyntaxHighlightingFromID(SyntaxHighlightID.CSharp);
        core.DoAutoPairing = true;

        core.SetSelection(0, 3);
        core.textActionManager.PasteText("(", lineCopyText: null);
        Assert.AreEqual("(", core.GetText());

        core.SetText("abc");
        core.SetSelection(0, 3);
        core.textActionManager.AddCharacter("(");
        Assert.AreEqual("(abc)", core.GetText());
    }

    // ── Search ──────────────────────────────────────────────────────────────────

    [UITestMethod]
    [DataRow("C++", "use C++ here", true)]
    [DataRow("#include", "#include <a>", true)]
    [DataRow("foo()", "foo();", true)]
    [DataRow("foo", "foobar", false)]
    [DataRow("foo", "a foo b", true)]
    public void WholeWordSearch_WordsWithSymbols(string word, string text, bool found)
    {
        var core = MakeCore(text);
        Assert.AreEqual(found ? SearchResult.Found : SearchResult.NotFound, core.BeginSearch(word, true, true));
    }

    [UITestMethod]
    public void ReplaceAll_IgnoreCase_IsCultureInvariant()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var core = MakeCore("FILE");
            Assert.AreEqual(SearchResult.Found, core.ReplaceAll("file", "x", matchCase: false, wholeWord: false));
            Assert.AreEqual("x", core.GetText());
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [UITestMethod]
    public void ReplaceAll_NothingFound_RaisesNoTextChanged()
    {
        var core = MakeCore("abc");
        int raised = 0;
        core.eventsManager.TextChanged += () => raised++;

        Assert.AreEqual(SearchResult.NotFound, core.ReplaceAll("x", "y", true, false));

        Assert.AreEqual(0, raised);
    }

    // ── Action groups ───────────────────────────────────────────────────────────

    [UITestMethod]
    public void NestedActionGroups_AreOneUndoStep()
    {
        var core = MakeCore("a\nb\nc");
        string before = core.GetText();

        core.BeginActionGroup();
        core.SetLineText(0, "1");
        core.BeginActionGroup();
        core.SetLineText(1, "2");
        core.EndActionGroup();
        Assert.IsTrue(core.IsGroupingActions);
        core.SetLineText(2, "3");
        core.EndActionGroup();

        Assert.IsFalse(core.IsGroupingActions);
        core.Undo();
        Assert.AreEqual(before, core.GetText());
    }

    [UITestMethod]
    public void DisablingUndoInsideAGroup_EndsTheGroup()
    {
        var core = MakeCore("a\nb");
        core.BeginActionGroup();
        core.undoRedo.UndoRedoEnabled = false;
        core.EndActionGroup();
        core.undoRedo.UndoRedoEnabled = true;

        Assert.IsFalse(core.IsGroupingActions);
        core.SetLineText(0, "1");
        core.SetLineText(1, "2");
        core.Undo();
        CollectionAssert.AreEqual(new[] { "1", "b" }, core.Lines.ToArray());
    }

    // ── Others ──────────────────────────────────────────────────────────────────

    [UITestMethod]
    public void SurroundSelection_WorksInReadOnlyMode_AsDocumented()
    {
        var core = MakeCore("abc");
        core.SetSelection(0, 3);
        core.IsReadOnly = true;

        Assert.IsTrue(core.SurroundSelectionWith("<", ">"));
        Assert.AreEqual("<abc>", core.GetText());
    }

    [UITestMethod]
    public void DuplicateLine_BelowTheCursor_KeepsTheCursor()
    {
        var core = MakeCore("a\nb\nc");
        core.DuplicateLine(2);
        Assert.AreEqual(0, core.cursorManager.LineNumber);
    }

    [UITestMethod]
    public void LineEndingChanged_IsRaisedAfterTheChange()
    {
        var core = MakeCore("a\nb");
        string text = "";
        core.eventsManager.LineEndingChanged += _ => text = core.GetText();
        core.LineEnding = LineEnding.CRLF;
        Assert.AreEqual("a\r\nb", text);
    }

    [UITestMethod]
    public void JsonLanguage_WithInvalidPattern_Fails()
    {
        const string json = """{ "Name": "x", "Highlights": [ { "Pattern": "(", "ColorLight": "#ff0000", "ColorDark": "#ff0000" } ] }""";
        Assert.IsFalse(TextControlBoxNS.TextControlBox.GetSyntaxHighlightingFromJson(json).Succeed);
        Assert.IsTrue(TextControlBoxNS.TextControlBox.GetSyntaxHighlightingFromJson(json.Replace("\"(\"", "\"a\"")).Succeed);
    }

    [UITestMethod]
    public void TextColor_DoesNotChangeASharedDesign()
    {
        var first = TestHelper.MakeCoreTextbox(1);
        var design = new TextControlBoxDesign(first.designHelper.DarkDesign);
        first.Design = design;
        var original = design.TextColor;

        first.TextColor = Windows.UI.Color.FromArgb(255, 1, 2, 3);

        Assert.AreEqual(original, design.TextColor);
        Assert.AreEqual(Windows.UI.Color.FromArgb(255, 1, 2, 3), first.TextColor);
    }

    [UITestMethod]
    public void EnableSyntaxHighlighting_Toggle_RebuildsTheLayout()
    {
        var core = MakeCore("abc");
        core.textRenderer.NeedsUpdateTextLayout = false;
        core.EnableSyntaxHighlighting = false;
        Assert.IsTrue(core.textRenderer.NeedsUpdateTextLayout);
    }
}
