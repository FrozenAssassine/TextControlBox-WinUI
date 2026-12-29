using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using TextControlBoxNS.Core.Renderer;
using TextControlBoxNS.Core.Text;
using TextControlBoxNS.Extensions;
using TextControlBoxNS.Helper;
using TextControlBoxNS.Models;

namespace TextControlBoxNS.Core.Selection;

internal class SelectionManager
{
    private TextManager textManager;
    private CursorManager cursorManager;
    private EventsManager eventsManager;

    private readonly ReplaceSelectionManager replaceSelectionManager = new ReplaceSelectionManager();
    private readonly RemoveSelectionManager removeSelectionManager = new RemoveSelectionManager();

    public readonly TextSelection OldTextSelection = new TextSelection();
    public readonly TextSelection currentTextSelection = new TextSelection();

    public readonly CursorPosition selectionStart;
    public readonly CursorPosition selectionEnd;

    public bool IsSelectingOverLinenumbers { get; set; } = false;
    public bool IsSelecting { get; set; } = false;
    public bool HasSelection { get; set; } = false;
    
    public SelectionManager()
    {
        selectionStart = currentTextSelection.StartPosition;
        selectionEnd = currentTextSelection.EndPosition;
    }

    public void Init(
        TextManager textManager, 
        CursorManager cursorManager, 
        EventsManager eventsManager
        )
    {
        this.textManager = textManager;
        this.cursorManager = cursorManager;
        this.eventsManager = eventsManager;

        replaceSelectionManager.Init(textManager, cursorManager);
        removeSelectionManager.Init(cursorManager, textManager);
    }

    public void SetSelection(TextSelection selection)
    {
        SetSelection(selection.StartPosition, selection.EndPosition);
    }
    public void SetSelection(int startLine, int startChar, int endLine, int endChar)
    {
        IsSelecting = true;
        selectionStart.SetChangeValues(startLine, startChar);
        selectionEnd.SetChangeValues(endLine, endChar);

        selectionEnd.IsNull = false;
        selectionStart.IsNull = false;

        IsSelecting = false;
        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);
    }

    public void SetSelection(CursorPosition startPosition, CursorPosition endPosition)
    {
        IsSelecting = true;
        selectionStart.SetChangeValues(startPosition);
        selectionEnd.SetChangeValues(endPosition);

        IsSelecting = false;
        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);
    }
    public void SetSelectionStart(CursorPosition startPosition)
    {
        IsSelecting = true;
        selectionStart.SetChangeValues(startPosition);

        // Clear any existing end position so setting only the start doesn't create
        // an unintended selection that spans to a previously set end.
        selectionEnd.IsNull = true;

        IsSelecting = false;
        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);
    }
    public void SetSelectionEnd(CursorPosition endPosition)
    {
        IsSelecting = true;
        selectionEnd.SetChangeValues(endPosition);

        IsSelecting = false;
        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);
    }
    public void SetSelectionStart(int startPos, int characterPos)
    {
        selectionStart.CharacterPosition = characterPos;
        selectionStart.LineNumber = startPos;
        selectionStart.IsNull = false;

        // Ensure the end is cleared when only the start is explicitly set
        selectionEnd.IsNull = true;

        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);
    }
    public void SetSelectionEnd(int endPos, int characterPos)
    {
        selectionEnd.CharacterPosition = characterPos;
        selectionEnd.LineNumber = endPos;
        selectionEnd.IsNull = false;

        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);
    }

    public void ClearSelection()
    {
        HasSelection = false;
        IsSelecting = false;
        selectionEnd.IsNull = true;
        selectionStart.IsNull = true;

        eventsManager.CallSelectionChanged();
    }

    /// <summary>
    /// Forces the cursor and the selection back into the document. Edits through the API, undo/redo or a
    /// deleted line can leave them pointing to lines or columns that do not exist anymore, and every
    /// following edit would then read out of range.
    /// </summary>
    public void ClampToDocument()
    {
        int lastLine = textManager.LinesCount - 1;
        if (lastLine < 0)
            return;

        var cursor = cursorManager.currentCursorPosition;
        if (cursor.LineNumber < 0 || cursor.LineNumber > lastLine)
        {
            cursor.LineNumber = Math.Clamp(cursor.LineNumber, 0, lastLine);
            cursor.IsTrailing = false;
        }
        int cursorLineLength = textManager.GetLineLength(cursor.LineNumber);
        if (cursor.CharacterPosition < 0 || cursor.CharacterPosition > cursorLineLength)
        {
            cursor.CharacterPosition = Math.Clamp(cursor.CharacterPosition, 0, cursorLineLength);
            cursor.IsTrailing = false;
        }

        if (selectionStart.IsNull || selectionEnd.IsNull)
        {
            ClampSelectionPosition(selectionStart, lastLine);
            ClampSelectionPosition(selectionEnd, lastLine);
            return;
        }

        //a whole line selection is (line, 0) to (line, length + 1), keep that form when it is still valid
        bool endIsMax = GetMax(selectionStart, selectionEnd) == selectionEnd;
        CursorPosition min = endIsMax ? selectionStart : selectionEnd;
        CursorPosition max = endIsMax ? selectionEnd : selectionStart;

        ClampSelectionPosition(min, lastLine);

        max.LineNumber = Math.Clamp(max.LineNumber, 0, lastLine);
        int maxLineLength = textManager.GetLineLength(max.LineNumber);
        bool wholeLineForm = min.LineNumber == max.LineNumber && min.CharacterPosition == 0 && max.CharacterPosition == maxLineLength + 1;
        if (!wholeLineForm && max.CharacterPosition > maxLineLength)
        {
            //behind the line end means "including the line break"
            if (max.LineNumber != min.LineNumber && max.LineNumber < lastLine)
            {
                max.LineNumber += 1;
                max.CharacterPosition = 0;
            }
            else
                max.CharacterPosition = maxLineLength;
        }
        else if (max.CharacterPosition < 0)
            max.CharacterPosition = 0;

        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);
    }

    private void ClampSelectionPosition(CursorPosition position, int lastLine)
    {
        if (position.IsNull)
            return;

        position.LineNumber = Math.Clamp(position.LineNumber, 0, lastLine);
        position.CharacterPosition = Math.Clamp(position.CharacterPosition, 0, textManager.GetLineLength(position.LineNumber));
    }

    public void StartSelectionIfNeeded()
    {
        if (!HasSelection)
        {
            SetSelectionStart(cursorManager.currentCursorPosition.LineNumber, cursorManager.currentCursorPosition.CharacterPosition);
            SetSelectionEnd(cursorManager.currentCursorPosition.LineNumber, cursorManager.currentCursorPosition.CharacterPosition);
        }
    }

    public bool Equals(TextSelection sel1, TextSelection sel2)
    {
        return cursorManager.Equals(sel1.StartPosition, sel2.StartPosition) &&
            cursorManager.Equals(sel1.EndPosition, sel2.EndPosition);
    }

    //Order the selection that StartPosition is always smaller than EndPosition
    public (bool startNull, bool endNull, int startLine, int startChar, int endLine, int endChar) OrderTextSelectionSeparated()
    {
        return SelectionHelper.OrderTextSelectionSeparated(currentTextSelection, HasSelection);
    }
    //line was triple clicked, or completely selected including newline
    public bool WholeLineSelected()
    {
        var sel = OrderTextSelectionSeparated();
        if (sel.startNull || sel.endNull)
            return false;

        // Form 1: (line, 0) to (line, lineLength + 1)
        if (sel.startLine == sel.endLine && sel.startChar == 0 && sel.endChar == textManager.GetLineLength(sel.endLine) + 1)
            return true;

        // Form 2: (line, 0) to (line + 1, 0)
        if (sel.endLine == sel.startLine + 1 && sel.startChar == 0 && sel.endChar == 0)
            return true;

        return false;
    }
    public bool WholeTextSelected()
    {
        var sel = OrderTextSelectionSeparated();
        if (sel.startNull && sel.endNull)
            return false;

        return sel.startLine == 0 && sel.startChar == 0 && sel.endLine == textManager.LinesCount - 1 && sel.endChar == textManager.GetLineLength(-1);
    }

    public CursorPosition GetMax(CursorPosition pos1, CursorPosition pos2)
    {
        if (pos1.LineNumber == pos2.LineNumber)
            return pos1.CharacterPosition > pos2.CharacterPosition ? pos1 : pos2;
        return pos1.LineNumber > pos2.LineNumber ? pos1 : pos2;
    }
    public CursorPosition GetMin(CursorPosition pos1, CursorPosition pos2)
    {
        if (pos1.LineNumber == pos2.LineNumber)
            return pos1.CharacterPosition > pos2.CharacterPosition ? pos2 : pos1;
        return pos1.LineNumber > pos2.LineNumber ? pos2 : pos1;
    }
    public CursorPosition GetMin(TextSelection selection)
    {
        return GetMin(selection.StartPosition, selection.EndPosition);
    }
    public CursorPosition GetMax(TextSelection selection)
    {
        return GetMax(selection.StartPosition, selection.EndPosition);
    }

    public void InsertText(string text)
    {
        if (currentTextSelection.HasSelection)
        {
            Replace(text);
            return;
        }

        string curLine = textManager.GetLineText(cursorManager.LineNumber);
        string[] lines = text.Split(textManager.NewLineCharacter);

        //handle single line
        if (lines.Length == 1 && text != string.Empty)
        {
            textManager.SetLineText(cursorManager.LineNumber, curLine.AddText(text, cursorManager.CharacterPosition));
            cursorManager.CharacterPosition += text.Length;
            return;
        }

        //handle multi line:
        int curPos = cursorManager.CharacterPosition;
        if (curPos > curLine.Length)
            curPos = curLine.Length < 0 ? 0 : curLine.Length;

        string textInFrontOfCursor = curLine.Substring(0, curPos);
        string textBehindCursor = curLine.SafeRemove(0, curPos);

        textManager.DeleteAt(cursorManager.LineNumber);
        textManager.InsertOrAddRange(ListHelper.CreateLines(lines, 0, textInFrontOfCursor, textBehindCursor), cursorManager.LineNumber);

        //calculate the cursor position:
        int cursorLine = cursorManager.LineNumber + lines.Length - 1;
        int cursorChar = text.GetLastLine(textManager.NewLineCharacter).Length;
        cursorManager.SetCursorPosition(cursorLine, cursorChar);
    }
    /// <summary>True for a single line that is selected including its line break (triple click, line number).</summary>
    public bool WholeLineWithBreakSelected()
    {
        if (!HasSelection)
            return false;
        var selection = OrderTextSelectionSeparated();
        return selection.startLine == selection.endLine && selection.startLine >= 0 && selection.startLine < textManager.LinesCount &&
            selection.startChar == 0 && selection.endChar > textManager.GetLineLength(selection.startLine);
    }

    public void Remove()
    {
        var selection = OrderTextSelectionSeparated();
        int startLine = selection.startLine;
        int endLine = selection.endLine;
        int startPosition = selection.startChar;
        int endPosition = selection.endChar;

        if (startLine == endLine)
        {
            removeSelectionManager.HandleSingleLineRemoval(startLine, startPosition, endPosition);
        }
        else if (WholeTextSelected())
        {
            removeSelectionManager.HandleWholeTextRemoval();
        }
        else
        {
            removeSelectionManager.HandleMultiLineRemoval(startLine, endLine, startPosition, endPosition);
        }

        if (textManager.LinesCount == 0)
        {
            textManager.AddLine();
        }

        //removing a whole line at the end of the document leaves startLine behind the last line
        if (startLine >= textManager.LinesCount)
        {
            startLine = textManager.LinesCount - 1;
            startPosition = 0;
        }

        cursorManager.SetCursorPosition(startLine, startPosition);
    }
    public void Replace(string text)
    {
        //Just remove the text if the text to replace with is empty
        if (text.Length == 0)
        {
            Remove();
            return;
        }

        var selection = OrderTextSelectionSeparated();
        int startLine = selection.startLine;
        int endLine = selection.endLine;
        int startPosition = selection.startChar;
        int endPosition = selection.endChar;

        string[] lines = text.Split(textManager.NewLineCharacter);
        string start_Line = textManager.GetLineText(startLine);

        //Case1: singleline selection and singleline replacement text
        if (startLine == endLine && lines.Length == 1)
        {
            replaceSelectionManager.ReplaceSingleLineSelection(startLine, startPosition, endPosition, text, start_Line);
            return;
        }

        //Case2: singleline selection and multiline replacement text
        if (startLine == endLine && lines.Length > 1)
        {
            replaceSelectionManager.ReplaceSingleLineWithMultiLine(startLine, startPosition, endPosition, lines, start_Line);
            return;
        }

        if (WholeTextSelected())
        {
            replaceSelectionManager.ReplaceWholeText(lines);
            return;
        }

        //Case4: multiline selection
        replaceSelectionManager.ReplaceMultiLineSelection(startLine, endLine, startPosition, endPosition, lines, start_Line);
    }

    public TextSelection GetSelectionFromPosition(int startPosition, int length, int numberOfCharacters)
    {
        TextSelection returnValue = new TextSelection();

        //a negative length selects backwards from start; nothing may end up in front of the text.
        //long, so int.MaxValue / int.MinValue arguments can not overflow
        long start = startPosition, len = length;
        if (len < 0)
        {
            start += len;
            len = -len;
        }
        if (start < 0)
        {
            len = Math.Max(0, len + start);
            start = 0;
        }
        startPosition = (int)Math.Min(start, int.MaxValue);
        length = (int)Math.Min(len, int.MaxValue);

        if ((long)startPosition + length > numberOfCharacters)
        {
            if (startPosition > numberOfCharacters)
            {
                startPosition = numberOfCharacters;
                length = 0;
            }
            else
                length = numberOfCharacters - startPosition;
        }

        int lineEndingLength = LineEndings.LineEndingToString(textManager.LineEnding).Length;

        void GetIndexInLine(int currentIndex, int currentTotalLength)
        {
            int position = Math.Max(0, startPosition - currentTotalLength);

            returnValue.StartPosition.SetChangeValues(currentIndex, position);

            if (length == 0)
                returnValue.EndPosition.SetChangeValues(returnValue.StartPosition);
            else
            {
                int remainingLength = length;
                int currentLineLength = textManager.GetLineLength(currentIndex);
                int availableInFirstLine = Math.Max(0, currentLineLength - position);

                if (remainingLength <= availableInFirstLine)
                {
                    returnValue.EndPosition.SetChangeValues(currentIndex, position + remainingLength);
                }
                else
                {
                    remainingLength -= availableInFirstLine;
                    int endLine = currentIndex;
                    int endChar = currentLineLength;

                    for (int i = currentIndex; i < textManager.LinesCount; i++)
                    {
                        int lineEnding = (i < textManager.LinesCount - 1) ? lineEndingLength : 0;
                        if (i == currentIndex)
                        {
                            if (remainingLength <= lineEnding)
                            {
                                endLine = currentIndex + 1;
                                endChar = 0;
                                break;
                            }
                            remainingLength -= lineEnding;
                            continue;
                        }

                        int curLineLen = textManager.GetLineLength(i);
                        if (remainingLength <= curLineLen)
                        {
                            endLine = i;
                            endChar = remainingLength;
                            break;
                        }

                        remainingLength -= curLineLen;
                        if (remainingLength <= lineEnding)
                        {
                            endLine = i + 1;
                            endChar = 0;
                            break;
                        }
                        remainingLength -= lineEnding;
                    }

                    endLine = Math.Clamp(endLine, 0, Math.Max(0, textManager.LinesCount - 1));
                    endChar = Math.Clamp(endChar, 0, textManager.GetLineLength(endLine));
                    returnValue.EndPosition.SetChangeValues(endLine, endChar);
                }
            }
        }

        //Get the renderedLength
        int totalLength = 0;
        for (int i = 0; i < textManager.LinesCount; i++)
        {
            int lineEnding = (i < textManager.LinesCount - 1) ? lineEndingLength : 0;
            int lineLength = textManager.GetLineLength(i) + lineEnding;
            if (totalLength + lineLength > startPosition || i == textManager.LinesCount - 1)
            {
                GetIndexInLine(i, totalLength);
                break;
            }

            totalLength += lineLength;
        }
        return returnValue;
    }

    public string GetSelectedText(int currentLineIndex = 0)
    {
        //return empty string, if no text is selected:
        if (!HasSelection || !currentTextSelection.HasSelection)
            return string.Empty;

        //the start/end characters belong to their lines, min/max of both would mix them up on multiline selections
        var (_, _, startLine, startIndex, endLine, endIndex) = OrderTextSelectionSeparated();

        StringBuilder stringBuilder = new StringBuilder();

        string currentLine = textManager.GetLineText(endLine);

        //single line, whole line selected: indicated by the length + 1:
        if (startLine == endLine && startIndex == 0 && endIndex == currentLine.Length + 1)
        {
            stringBuilder.Append(currentLine);
            stringBuilder.Append(textManager.NewLineCharacter);
        }
        else if (startLine == endLine) //Singleline
        {
            string line = textManager.GetLineText(startLine < textManager.LinesCount ? startLine : textManager.LinesCount - 1);

            if (startIndex == 0 && endIndex != line.Length)
                stringBuilder.Append(line.SafeRemove(endIndex));
            else if (endIndex == line.Length && startIndex != 0)
                stringBuilder.Append(line.Safe_Substring(startIndex));
            else if (startIndex == 0 && endIndex == line.Length)
                stringBuilder.Append(line);
            else stringBuilder.Append(line.SafeRemove(endIndex).Substring(startIndex));
        }
        else if (WholeTextSelected())
        {
            stringBuilder.Append(textManager.GetLinesAsString());
        }
        else //Multiline
        {
            //StartLine
            stringBuilder.Append(textManager.GetLineText(startLine).Safe_Substring(startIndex) + textManager.NewLineCharacter);

            //Other lines
            if (endLine - startLine > 1)
                stringBuilder.Append(textManager.GetLinesAsString(startLine + 1, endLine - startLine - 1) + textManager.NewLineCharacter);

            //Endline
            stringBuilder.Append(endIndex >= currentLine.Length ? currentLine : currentLine.SafeRemove(endIndex));
        }
        return stringBuilder.ToString();
    }

    // Replaces the lines in TotalLines, starting by Start replacing Count number of items, with the string in SplittedText
    // All lines that can be replaced get replaced all lines that are needed additionally get added
    public void ReplaceLines(int start, int count, string[] splittedText)
    {
        if (splittedText.Length == 0)
        {
            textManager.RemoveRange(start, count);
            return;
        }

        //Same line-length -> check for any differences in the individual lines
        if (count == splittedText.Length)
        {
            for (int i = 0; i < count; i++)
            {
                if (!textManager.GetLineText(start + i).Equals(splittedText[i], StringComparison.Ordinal))
                {
                    textManager.SetLineText(start + i, splittedText[i]);
                }
            }
        }
        //Delete items from start to count; Insert splittedText at start
        else if (count > splittedText.Length)
        {
            for (int i = 0; i < count; i++)
            {
                if (i < splittedText.Length)
                {
                    textManager.SetLineText(start + i, splittedText[i]);
                }
                else
                {
                    textManager.RemoveRange(start + i, count - i);
                    break;
                }
            }
        }
        //Replace all items from start - count with existing (add more if out of range)
        else //SplittedText.renderedLength > Count:
        {
            for (int i = 0; i < splittedText.Length; i++)
            {
                //replace all possible lines
                if (i < count)
                {
                    textManager.SetLineText(start + i, splittedText[i]);
                }
                else //Add new lines
                {
                    textManager.InsertOrAddRange(splittedText.Skip(i), start + i);
                    break;
                }
            }
        }
    }

 
    public void ClearSelectionIfNeeded(CoreTextControlBox textbox)
    {
        //If the selection is visible, but is not getting set, clear the selection
        if (HasSelection && !IsSelecting)
        {
            textbox.ClearSelection();
        }
    }

    public void SelectSingleWord(CanvasUpdateManager canvashelper)
    {
        if (textManager.LinesCount == 0)
            return;

        int line = cursorManager.LineNumber;
        string lineText = textManager.GetLineText(line);
        var (start, end) = SelectionHelper.GetWordBoundaries(lineText, cursorManager.CharacterPosition);

        SetSelectionStart(line, start);
        SetSelectionEnd(line, end);

        cursorManager.CharacterPosition = selectionEnd.CharacterPosition;
        HasSelection = SelectionHelper.TextIsSelected(selectionStart, selectionEnd);

        canvashelper.UpdateSelection();
        canvashelper.UpdateCursor();
    }

    public (int start, int length) CalculateSelectionStartLength()
    {
        //order the selection and check if it's null
        var (startNull, endNull, startLine, startChar, endLine, endChar) = OrderTextSelectionSeparated();
        if (startNull && endNull)
            return (0, 0);

        int length = 0;
        int startIndex = 0;

        int lineEndingLength = LineEndings.LineEndingToString(textManager.LineEnding).Length;

        for (int i = 0; i < textManager.LinesCount; i++)
        {
            var currentLine = textManager.totalLines.Span[i];

            //calculate startIndex
            if (i < startLine)
                startIndex += currentLine.Length + lineEndingLength;
            else if (i == startLine)
                startIndex += startChar;

            if (endNull) //no end selected:
                continue;

            //calculate length
            if (i >= startLine && i <= endLine)
            {
                if (i == startLine && i == endLine)
                    length += endChar - startChar;
                else if (i == startLine)
                    length += currentLine.Length - startChar + lineEndingLength;
                else if (i == endLine)
                    length += endChar;
                else
                    length += currentLine.Length + lineEndingLength;
            }
        }
        return (startIndex, length);
    }
}
