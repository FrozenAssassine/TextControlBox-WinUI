using System;
using System.Diagnostics;
using TextControlBoxNS.Core.Selection;
using TextControlBoxNS.Extensions;

namespace TextControlBoxNS.Core.Text.TextActions;

internal class AddCharacterTextAction
{
    private TextManager textManager;
    private CoreTextControlBox coreTextbox;
    private UndoRedo undoRedo;
    private CurrentLineManager currentLineManager;
    private LongestLineManager longestLineManager;
    private CursorManager cursorManager;
    private SelectionManager selectionManager;
    private CanvasUpdateManager canvasUpdateManager;

    public void Init(
        TextManager textManager,
        CoreTextControlBox coreTextbox,
        UndoRedo undoRedo,
        CurrentLineManager currentLineManager,
        LongestLineManager longestLineManager,
        CursorManager cursorManager,
        SelectionManager selectionManager,
        CanvasUpdateManager canvasUpdateHelper)
    {
        this.textManager = textManager;
        this.coreTextbox = coreTextbox;
        this.undoRedo = undoRedo;
        this.currentLineManager = currentLineManager;
        this.longestLineManager = longestLineManager;
        this.cursorManager = cursorManager;
        this.selectionManager = selectionManager;
        this.canvasUpdateManager = canvasUpdateHelper;
    }

    public int CalculateSplitTextLength(string text)
    {
        return text.Contains(textManager.NewLineCharacter, StringComparison.Ordinal)
            ? text.CountLines(textManager.NewLineCharacter)
            : 1;
    }

    public void HandleSingleCharacterWithoutSelection(string text, bool autoPair = true)
    {
        var res = autoPair ? AutoPairing.AutoPair(coreTextbox, text) : (text, length: text.Length);
        text = res.text;

        undoRedo.RecordTypingAction(() =>
        {
            var characterPos = cursorManager.GetCurPosInLine();

            if (characterPos > currentLineManager.Length - 1)
                currentLineManager.AddToEnd(text);
            else
                currentLineManager.AddText(text, characterPos);

            cursorManager.CharacterPosition = res.length + characterPos;
        }, cursorManager.LineNumber, text, isAutoPaired: res.length < text.Length);

        if (currentLineManager.Length > longestLineManager.longestLineLength)
        {
            //the setter measures the line already
            longestLineManager.longestIndex = cursorManager.LineNumber;
        }
    }

    public void HandleMultiLineTextWithoutSelection(string text, int splittedTextLength)
    {
        undoRedo.RecordUndoAction(() =>
        {
            selectionManager.InsertText(text);
        }, cursorManager.LineNumber, 1, splittedTextLength);
        
        longestLineManager.Recalculate();
    }

    public void HandleTextWithSelection(string text, int splittedTextLength, bool autoPair = true)
    {
        if (autoPair)
            text = AutoPairing.AutoPairSelection(coreTextbox, text);
        if (text == null)
            return;

        undoRedo.RecordUndoAction(() =>
        {
            selectionManager.Replace(text);
            selectionManager.ClearSelection();
        }, selectionManager.currentTextSelection, splittedTextLength);
        
        longestLineManager.Recalculate();

        canvasUpdateManager.UpdateAll();
    }
}
