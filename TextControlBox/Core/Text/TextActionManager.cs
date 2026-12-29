using Collections.Pooled;
using Microsoft.UI.Input;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TextControlBoxNS.Core.Renderer;
using TextControlBoxNS.Core.Selection;
using TextControlBoxNS.Core.Text.TextActions;
using TextControlBoxNS.Extensions;
using TextControlBoxNS.Helper;
using TextControlBoxNS.Models;
using Windows.ApplicationModel.DataTransfer;

namespace TextControlBoxNS.Core.Text
{
    internal class TextActionManager
    {
        private CanvasUpdateManager canvasUpdateManager;
        private TextManager textManager;
        private SelectionRenderer selectionRenderer;
        private SelectionManager selectionManager;
        private CursorManager cursorManager;
        private CoreTextControlBox coreTextbox;
        private UndoRedo undoRedo;
        private LongestLineManager longestLineManager;
        private CurrentLineManager currentLineManager;
        private ScrollManager scrollManager;
        private EventsManager eventsManager;
        private TextRenderer textRenderer;
        private StringManager stringManager;
        private AutoIndentionManager autoIndentionManager;

        private readonly AddCharacterTextAction addCharacterTextAction = new AddCharacterTextAction();
        private readonly DeleteTextAction deleteTextAction = new DeleteTextAction();
        private readonly AddNewLineTextAction addNewLineTextAction = new AddNewLineTextAction();
        private readonly RemoveTextAction removeTextAction = new RemoveTextAction();
        //text of the last line copy (Ctrl+C / Ctrl+X without selection); null if the last copy was a selection
        private static string _lineCopyText = null;

        public void Init(
            CoreTextControlBox coreTextbox,
            TextRenderer textRenderer,
            UndoRedo undoRedo,
            CurrentLineManager currentLineManager,
            LongestLineManager longestLineManager,
            CanvasUpdateManager canvasUpdateHelper,
            TextManager textManager,
            SelectionRenderer selectionRenderer,
            CursorManager cursorManager,
            ScrollManager scrollManager,
            EventsManager eventsManager,
            StringManager stringManager,
            SelectionManager selectionManager,
            AutoIndentionManager autoIndentationManager
            )
        {
            this.canvasUpdateManager = canvasUpdateHelper;
            this.textManager = textManager;
            this.selectionRenderer = selectionRenderer;
            this.cursorManager = cursorManager;
            this.coreTextbox = coreTextbox;
            this.undoRedo = undoRedo;
            this.longestLineManager = longestLineManager;
            this.currentLineManager = currentLineManager;
            this.scrollManager = scrollManager;
            this.eventsManager = eventsManager;
            this.textRenderer = textRenderer;
            this.stringManager = stringManager;
            this.selectionManager = selectionManager;
            this.autoIndentionManager = autoIndentationManager;

            removeTextAction.Init(textManager, undoRedo, currentLineManager, longestLineManager, cursorManager);
            deleteTextAction.Init(textManager, coreTextbox, undoRedo, currentLineManager, longestLineManager, cursorManager);
            addCharacterTextAction.Init(textManager, coreTextbox, undoRedo, currentLineManager, longestLineManager, cursorManager, selectionManager, canvasUpdateHelper);
            addNewLineTextAction.Init(textManager, undoRedo, currentLineManager, cursorManager, eventsManager, canvasUpdateManager, selectionManager, autoIndentionManager, this, longestLineManager);
        }

        public void SelectAll()
        {
            undoRedo.EndBatch();
            //No selection can be shown
            if (textManager.LinesCount == 1 && textManager.GetLineLength(0) == 0)
                return;

            selectionManager.SetSelection(0, 0, textManager.LinesCount - 1, textManager.GetLineLength(-1));
            cursorManager.SetCursorPositionCopyValues(selectionManager.selectionEnd);
            canvasUpdateManager.UpdateSelection();
            canvasUpdateManager.UpdateCursor();
        }

        private void ResetUndoRedoSelection(CursorPosition cursor, TextSelection selection)
        {
            if (cursor != null)
                cursorManager.SetCursorPositionCopyValues(cursor);

            if (selection != null)
                selectionManager.SetSelection(selection);
            else
                selectionManager.ClearSelection();

            //the stored positions can point behind the document, when other edits were not recorded the same way
            selectionManager.ClampToDocument();
        }

        public void Undo()
        {
            if (coreTextbox.IsReadOnly || !undoRedo.CanUndo)
                return;

            //Do the Undo
            coreTextbox.ChangeCursor(InputSystemCursorShape.Wait);
            var(cursor, selection) = undoRedo.Undo(stringManager);
            coreTextbox.ChangeCursor(InputSystemCursorShape.IBeam);

            longestLineManager.needsRecalculation = true;
            coreTextbox.textRenderer.InvalidateWrapMetrics();

            ResetUndoRedoSelection(cursor, selection);

            scrollManager.UpdateScrollToShowCursor(false);
            canvasUpdateManager.UpdateAll();

            //last, a handler must not see the new text together with the old cursor and selection
            eventsManager.CallTextChanged();
        }
        public void Redo()
        {
            if (coreTextbox.IsReadOnly || !undoRedo.CanRedo)
                return;

            //Do the Redo
            coreTextbox.ChangeCursor(InputSystemCursorShape.Wait);
            var (cursor, selection) = undoRedo.Redo(stringManager);
            coreTextbox.ChangeCursor(InputSystemCursorShape.IBeam);

            longestLineManager.needsRecalculation = true;
            coreTextbox.textRenderer.InvalidateWrapMetrics();

            ResetUndoRedoSelection(cursor, selection);

            scrollManager.UpdateScrollToShowCursor(false);
            canvasUpdateManager.UpdateAll();

            //last, a handler must not see the new text together with the old cursor and selection
            eventsManager.CallTextChanged();
        }

        //Trys running the code and clears the memory if OutOfMemoryException gets thrown
        public async void Safe_Paste(bool handleException = true)
        {
            undoRedo.EndBatch();
            if (textManager._IsReadOnly)
                return;

            try
            {
                DataPackageView dataPackageView;
                bool containsText;
                try
                {
                    dataPackageView = Clipboard.GetContent();
                    containsText = dataPackageView.Contains(StandardDataFormats.Text);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) //the clipboard can be locked by another application
                {
                    Debug.WriteLine("Clipboard exception: " + ex.Message);
                    return;
                }

                if (containsText)
                {
                    string text = null;
                    try
                    {
                        text = await dataPackageView.GetTextAsync();
                    }
                    catch (Exception ex) //When longer holding Ctrl + V the clipboard may throw an exception:
                    {
                        Debug.WriteLine("Clipboard exception: " + ex.Message);
                        return;
                    }

                    //the state can have changed while waiting for the clipboard
                    if (text == null || textManager._IsReadOnly || textManager.LinesCount == 0)
                        return;

                    PasteText(text, _lineCopyText);
                }
            }
            catch (OutOfMemoryException)
            {
                if (handleException)
                {
                    textManager.CleanUp();
                    Safe_Paste(false);
                    return;
                }
                throw new OutOfMemoryException();
            }
            catch (Exception ex) when (coreTextbox.HandleInternalError(ex))
            {
                //an exception after the await of an async void method would end the process
            }
        }

        /// <param name="lineCopyText">The line that was last copied without a selection, null when there is none.</param>
        internal void PasteText(string text, string lineCopyText)
        {
            selectionManager.ClampToDocument();
            string cleaned = stringManager.CleanUpString(text);

            //only treat the clipboard as a line copy, if it still holds the line that was copied here
            if (!selectionManager.HasSelection && lineCopyText != null &&
                string.Equals(cleaned, stringManager.CleanUpString(lineCopyText), StringComparison.Ordinal))
            {
                PasteLine(cleaned);
                return;
            }

            //A line selected by triple click or its line number is copied with its line break, but replacing it keeps the
            //line break in the document. Without this every paste would add an empty line.
            if (selectionManager.WholeLineWithBreakSelected() && cleaned.EndsWith(textManager.NewLineCharacter, StringComparison.Ordinal))
                cleaned = cleaned.Substring(0, cleaned.Length - textManager.NewLineCharacter.Length);

            //an own undo step, a single pasted word looks like typed text
            undoRedo.EndBatch();
            AddCharacter(cleaned, autoPair: false);
            undoRedo.EndBatch();
        }

        private static bool TrySetClipboard(DataPackage dataPackage)
        {
            try
            {
                Clipboard.SetContent(dataPackage);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) //the clipboard can be locked by another application
            {
                Debug.WriteLine("Clipboard exception: " + ex.Message);
                return false;
            }

            try
            {
                //otherwise the text is gone from the clipboard as soon as the app gets closed
                Clipboard.Flush();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Debug.WriteLine("Clipboard flush exception: " + ex.Message);
            }
            return true;
        }
        public void PasteLine(string text)
        {
            if (textManager._IsReadOnly || textManager.LinesCount == 0)
                return;

            selectionManager.ClampToDocument();
            cursorManager.ResetPreferredPosition();

            string cleaned = stringManager.CleanUpString(text);
            if (cleaned.EndsWith(textManager.NewLineCharacter, StringComparison.Ordinal))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - textManager.NewLineCharacter.Length);
            }
            string[] linesToInsert = cleaned.Split(textManager.NewLineCharacter);
            if (linesToInsert.Length == 0)
                return;

            int insertAtLine = Math.Clamp(cursorManager.LineNumber, 0, textManager.LinesCount);
            int cursorChar = cursorManager.CharacterPosition;

            longestLineManager.needsRecalculation = true;

            undoRedo.RecordUndoAction(() =>
            {
                textManager.InsertOrAddRange(linesToInsert, insertAtLine);
                cursorManager.SetCursorPosition(insertAtLine + linesToInsert.Length, cursorChar);
            }, insertAtLine, 0, linesToInsert.Length);

            currentLineManager.UpdateCurrentLine(cursorManager.LineNumber);
            eventsManager.CallTextChanged();
            coreTextbox.textRenderer.MarkLineWrapDirty(cursorManager.LineNumber);
            scrollManager.UpdateScrollToShowCursor(false);
            canvasUpdateManager.UpdateAll();
        }
        public string Safe_Gettext(bool handleException = true)
        {
            try
            {
                return textManager.GetLinesAsString();
            }
            catch (OutOfMemoryException)
            {
                if (handleException)
                {
                    textManager.CleanUp();
                    return Safe_Gettext(false);
                }
                throw new OutOfMemoryException();
            }
        }
        public void Safe_Cut(bool handleException = true)
        {
            undoRedo.EndBatch();
            if (textManager._IsReadOnly)
                return;

            try
            {
                selectionManager.ClampToDocument();
                DataPackage dataPackage = new DataPackage();
                bool isLineCopy = !selectionManager.HasSelection;
                string textToCut = !isLineCopy
                    ? coreTextbox.SelectedText
                    : (textManager.LinesCount > 0 && cursorManager.LineNumber >= 0 && cursorManager.LineNumber < textManager.LinesCount
                        ? textManager.GetLineText(cursorManager.LineNumber) + textManager.NewLineCharacter
                        : string.Empty);
                dataPackage.SetText(textToCut);
                dataPackage.RequestedOperation = DataPackageOperation.Move;

                //only remove the text, when it really made it to the clipboard
                if (!TrySetClipboard(dataPackage))
                    return;

                _lineCopyText = isLineCopy && !string.IsNullOrEmpty(textToCut) ? textToCut : null;
                if (!selectionManager.HasSelection)
                    DeleteLine(cursorManager.LineNumber); //Delete the line
                else
                    DeleteText(); //Delete the selected text

                selectionManager.ClearSelection();
                canvasUpdateManager.UpdateAll();
            }
            catch (OutOfMemoryException)
            {
                if (handleException)
                {
                    textManager.CleanUp();
                    Safe_Cut(false);
                    return;
                }
                throw new OutOfMemoryException();
            }
        }
        public void Safe_Copy(bool handleException = true)
        {
            try
            {
                selectionManager.ClampToDocument();
                DataPackage dataPackage = new DataPackage();
                bool isLineCopy = !selectionManager.HasSelection;
                string textToCopy = !isLineCopy
                    ? coreTextbox.SelectedText
                    : (textManager.LinesCount > 0 && cursorManager.LineNumber >= 0 && cursorManager.LineNumber < textManager.LinesCount
                        ? textManager.GetLineText(cursorManager.LineNumber) + textManager.NewLineCharacter
                        : string.Empty);
                dataPackage.SetText(textToCopy);
                dataPackage.RequestedOperation = DataPackageOperation.Copy;
                if (TrySetClipboard(dataPackage))
                    _lineCopyText = isLineCopy && !string.IsNullOrEmpty(textToCopy) ? textToCopy : null;
            }
            catch (OutOfMemoryException)
            {
                if (handleException)
                {
                    textManager.CleanUp();
                    Safe_Copy(false);
                    return;
                }
                throw new OutOfMemoryException();
            }
        }

        //LoadText, LoadLines and SetText do not raise TextChanged, so the search lines need a manual refresh
        private void UpdateSearchLinesIfNeeded()
        {
            if (coreTextbox.searchManager.IsSearchOpen)
                coreTextbox.searchManager.UpdateSearchLines();
        }

        PooledList<string> allLinesBuffer = new();

        private void LoadLines(IEnumerable<string> lines)
        {
             this.allLinesBuffer = new(lines);
        }

        public void Safe_LoadLines(IEnumerable<string> lines, bool autodetectTabsSpaces = true, LineEnding lineEnding = LineEnding.CRLF, bool HandleException = true)
        {
            undoRedo.EndBatch();
            try
            {
                if (lines == null)
                {
                    Safe_LoadLines([], false, lineEnding);
                    return;
                }

                //Copy before anything is cleared: the lines can come from the Lines property (the list that gets cleared),
                //and a source that throws while it is enumerated must not cost the current text
                var newLines = new PooledList<string>(lines);

                selectionManager.ClearSelection();
                undoRedo.ClearAll();

                textManager.ClearText();
                textManager.totalLines = newLines;
                if (textManager.LinesCount == 0)
                    textManager.AddLine();

                textManager.LineEnding = lineEnding;

                if (autodetectTabsSpaces)
                {
                    (bool useSpaces, int spaces) = TabsSpacesHelper.DetectTabsSpaces(textManager.totalLines);
                    coreTextbox.tabSpaceManager.UseSpacesInsteadTabs = useSpaces;
                    coreTextbox.tabSpaceManager.NumberOfSpaces = spaces;
                    coreTextbox.tabSpaceManager.SetDocumentVariables(spaces, useSpaces);
                }

                cursorManager.SetToTextEnd();
                UpdateSearchLinesIfNeeded();

                longestLineManager.needsRecalculation = true;
                coreTextbox.textRenderer.InvalidateWrapMetrics();
                coreTextbox.textRenderer.NeedsUpdateTextLayout = true;
                coreTextbox.textRenderer.OldRenderedText = null;
                coreTextbox.textRenderer.InvalidateRenderedText();
                canvasUpdateManager.UpdateAll();

                eventsManager.CallTextLoaded();
            }
            catch (OutOfMemoryException)
            {
                if (HandleException)
                {
                    textManager.CleanUp();
                    Safe_LoadLines(lines, autodetectTabsSpaces, lineEnding, false);
                    return;
                }
                throw new OutOfMemoryException();
            }
        }
        public void Safe_LoadText(string text, bool autodetectTabsSpaces = true, bool handleException = true)
        {
            undoRedo.EndBatch();
            try
            {
                if (text == null)
                {
                    Safe_LoadText("", false);
                    return;
                }

                //Get the LineEnding
                textManager.LineEnding = LineEndings.FindLineEnding(text);

                if (autodetectTabsSpaces)
                {
                    (bool useSpaces, int spaces) = TabsSpacesHelper.DetectTabsSpaces(text);
                    coreTextbox.tabSpaceManager.UseSpacesInsteadTabs = useSpaces;
                    coreTextbox.tabSpaceManager.NumberOfSpaces = spaces;
                    coreTextbox.tabSpaceManager.SetDocumentVariables(spaces, useSpaces);
                }

                selectionManager.ClearSelection();
                undoRedo.ClearAll();

                longestLineManager.needsRecalculation = true;
                coreTextbox.textRenderer.InvalidateWrapMetrics();
                coreTextbox.textRenderer.NeedsUpdateTextLayout = true;
                coreTextbox.textRenderer.OldRenderedText = null;
                coreTextbox.textRenderer.InvalidateRenderedText();

                if (text.Length == 0)
                    textManager.ClearText(true);
                else
                    selectionManager.ReplaceLines(0, textManager.LinesCount, stringManager.CleanUpString(text).Split(textManager.NewLineCharacter));

                cursorManager.SetToTextEnd();
                UpdateSearchLinesIfNeeded();

                canvasUpdateManager.UpdateAll();
                eventsManager.CallTextLoaded();
            }
            catch (OutOfMemoryException)
            {
                if (handleException)
                {
                    textManager.CleanUp();
                    Safe_LoadText(text, autodetectTabsSpaces, false);
                    return;
                }
                throw new OutOfMemoryException();
            }
        }
        public void Safe_SetText(string text, bool handleException = true)
        {
            undoRedo.EndBatch();
            try
            {
                if (text == null)
                {
                    Safe_SetText("");
                    return;
                }

                longestLineManager.needsRecalculation = true;
                coreTextbox.textRenderer.InvalidateWrapMetrics();
                coreTextbox.textRenderer.NeedsUpdateTextLayout = true;

                string cleanedText = stringManager.CleanUpString(text);
                int redoCount = cleanedText.CountLines(textManager.NewLineCharacter);

                undoRedo.RecordUndoAction(() =>
                {
                    selectionManager.ClearSelection();

                    var splitted = cleanedText.Split(textManager.NewLineCharacter);
                    selectionManager.ReplaceLines(0, textManager.LinesCount, splitted);

                    if (textManager.LinesCount == 0) 
                        textManager.AddLine();

                    cursorManager.SetToTextEnd();

                }, 0, textManager.LinesCount, redoCount);

                UpdateSearchLinesIfNeeded();
                canvasUpdateManager.UpdateAll();
            }
            catch (OutOfMemoryException)
            {
                if (handleException)
                {
                    textManager.CleanUp();
                    Safe_SetText(text, false);
                    return;
                }
                throw new OutOfMemoryException();
            }
        }

        public void DeleteSelection()
        {
            undoRedo.EndBatch();
            selectionManager.ClampToDocument();
            if (!selectionManager.HasSelection)
                return;

            //line gets deleted -> recalculate the longest line:
            longestLineManager.CheckSelection();
            coreTextbox.textRenderer.InvalidateWrapMetrics();

            bool wholeLineSelected = selectionManager.WholeLineSelected() && textManager.LinesCount > 1;

            undoRedo.RecordUndoAction(() =>
            {
                selectionManager.Remove();
                selectionManager.ClearSelection();
            }, selectionManager.currentTextSelection, wholeLineSelected ? 0 : 1, wholeLineSelected ? 1 : -1);

            canvasUpdateManager.UpdateText();
            canvasUpdateManager.UpdateSelection();
            canvasUpdateManager.UpdateCursor();
        }

        public void RemoveText(bool controlIsPressed = false)
        {
            undoRedo.EndBatch();
            selectionManager.ClampToDocument();
            cursorManager.ResetPreferredPosition();
            currentLineManager.UpdateCurrentLine(cursorManager.LineNumber);

            if (textManager._IsReadOnly)
                return;

            if (selectionManager.HasSelection)
            {
                DeleteSelection();
            }
            else
            {
                removeTextAction.HandleTextRemoval(controlIsPressed);
            }

            eventsManager.CallTextChanged();
            coreTextbox.textRenderer.MarkLineWrapDirty(cursorManager.LineNumber);

            scrollManager.UpdateScrollToShowCursor(false);
            canvasUpdateManager.UpdateText();
            canvasUpdateManager.UpdateCursor();
        }
        public void AddNewLine()
        {
            undoRedo.EndBatch();
            selectionManager.ClampToDocument();
            cursorManager.ResetPreferredPosition();
            currentLineManager.UpdateCurrentLine(cursorManager.LineNumber);

            if (textManager._IsReadOnly)
                return;

            if (addNewLineTextAction.HandleEmptyDocument())
                return;

            if (addNewLineTextAction.HandleFullTextSelection())
                return;

            if (!selectionManager.HasSelection)
            {
                addNewLineTextAction.ApplyLineSplitWithIndentation();
            }
            else
            {
                //does everything below already, a second TextChanged event would be raised for one edit
                addNewLineTextAction.ReplaceSelectionWithNewLine();
                return;
            }

            selectionManager.ClearSelection();
            scrollManager.UpdateScrollToShowCursor(false);

            eventsManager.CallTextChanged();
            canvasUpdateManager.UpdateAll();
        }
        public void DeleteText(bool controlIsPressed = false, bool shiftIsPressed = false)
        {
            undoRedo.EndBatch();
            selectionManager.ClampToDocument();
            cursorManager.ResetPreferredPosition();
            currentLineManager.UpdateCurrentLine(cursorManager.LineNumber);

            if (textManager._IsReadOnly)
                return;

            if (shiftIsPressed && !selectionManager.HasSelection)
            {
                deleteTextAction.DeleteCurrentLine();
            }
            else if (selectionManager.HasSelection)
            {
                DeleteSelection();
            }
            else
            {
                deleteTextAction.DeleteTextInLine(controlIsPressed);
            }

            eventsManager.CallTextChanged();
            coreTextbox.textRenderer.MarkLineWrapDirty(cursorManager.LineNumber);
            scrollManager.UpdateScrollToShowCursor();
            canvasUpdateManager.UpdateText();
            canvasUpdateManager.UpdateCursor();
        }

        public void AddCharacter(string text, bool ignoreSelection = false, bool ignoreIsReadOnly = false, bool autoPair = true)
        {
            if (text == null)
                return;

            cursorManager.ResetPreferredPosition();
            if (!ignoreIsReadOnly && textManager._IsReadOnly)
                return;

            selectionManager.ClampToDocument();
            currentLineManager.UpdateCurrentLine(cursorManager.LineNumber);

            if (ignoreSelection)
                selectionManager.ClearSelection();

            bool hasSelection = selectionManager.HasSelection;
            //more lines than the one of the cursor change
            if (hasSelection)
                coreTextbox.textRenderer.InvalidateWrapMetrics();
            if (!hasSelection && text.Length == 0)
                return;

            int splittedTextLength = addCharacterTextAction.CalculateSplitTextLength(text);

            if (!hasSelection && splittedTextLength == 1) //add single line text -> no selection
            {
                addCharacterTextAction.HandleSingleCharacterWithoutSelection(text, autoPair);
            }
            else if (!hasSelection && splittedTextLength > 1) //add multi line text -> no selection
            {
                addCharacterTextAction.HandleMultiLineTextWithoutSelection(text, splittedTextLength);
            }
            else if (selectionManager.HasSelection && text.Length == 0) //delete all text -> selection 
            {
                DeleteSelection();
            }
            else if (hasSelection) //add multiline text + selection
            {
                addCharacterTextAction.HandleTextWithSelection(text, splittedTextLength, autoPair);
            }

            eventsManager.CallTextChanged();
            coreTextbox.textRenderer.MarkLineWrapDirty(cursorManager.LineNumber);
            // Keep the caret visible after typing using the same helper every other edit
            // operation uses. Backspace, Delete, AddNewLine, Undo and Redo all call
            // UpdateScrollToShowCursor; AddCharacter was the only one still using the
            // line-granularity ScrollLineIntoViewIfOutside, which does not scroll while the
            // caret stays on the same (long) line, so a caret typed past the right edge could
            // fall outside the rendered area. Using the shared helper makes the caret follow
            // consistent with the rest of the edit operations.
            scrollManager.UpdateScrollToShowCursor(false);

            canvasUpdateManager.UpdateAll();
        }

        public bool DeleteLine(int line)
        {
            undoRedo.EndBatch();
            if (line >= textManager.LinesCount || line < 0)
                return false;

            longestLineManager.needsRecalculation = true;

            undoRedo.RecordUndoAction(() =>
            {
                if(textManager.LinesCount == 1)
                    textManager.SetLineText(0, "");
                else
                    textManager.totalLines.RemoveAt(line);

                //cursor and selection can point to the removed line or behind a now shorter line
                selectionManager.ClampToDocument();

            }, line, 1, textManager.LinesCount == 1 ? 1 : 0);


            if (cursorManager.LineNumber >= textManager.LinesCount)
            {
                cursorManager.LineNumber = Math.Max(0, textManager.LinesCount - 1);
                cursorManager.CharacterPosition = Math.Min(cursorManager.CharacterPosition, textManager.GetLineLength(cursorManager.LineNumber));
            }

            eventsManager.CallTextChanged();
            canvasUpdateManager.UpdateAll();
            return true;
        }

        public bool AddLine(int line, string text)
        {
            undoRedo.EndBatch();
            if (line > textManager.LinesCount || line < 0)
                return false;

            longestLineManager.needsRecalculation = true;

            if (stringManager.HasMultilineCharacters(text))
            {
                throw new ArgumentException(
                    "The text contains multiline characters, which are not allowed.");
            }

            undoRedo.RecordUndoAction(() =>
            {
                textManager.InsertOrAdd(line, stringManager.CleanUpString(text));
                selectionManager.ClampToDocument();

            }, line, 1, 2);

            eventsManager.CallTextChanged();
            canvasUpdateManager.UpdateText();
            return true;
        }

        public bool AddLines(int atLine, string[] lines)
        {
            undoRedo.EndBatch();
            if (lines == null || atLine > textManager.LinesCount || atLine < 0)
                return false;

            //same rules as AddLine: a line break inside a line or a null line breaks the line model
            for (int i = 0; i < lines.Length; i++)
            {
                if (stringManager.HasMultilineCharacters(lines[i]))
                    throw new ArgumentException("The text contains multiline characters, which are not allowed.");
            }
            string[] linesToAdd = Array.ConvertAll(lines, line => line ?? string.Empty);

            longestLineManager.needsRecalculation = true;

            undoRedo.RecordUndoAction(() =>
            {
                textManager.InsertOrAddRange(linesToAdd, atLine);
                selectionManager.ClampToDocument();

            }, atLine, 0, lines.Length);

            eventsManager.CallTextChanged();
            canvasUpdateManager.UpdateText();
            return true;
        }


        public bool SetLineText(int line, string text)
        {
            undoRedo.EndBatch();
            if (line >= textManager.LinesCount || line < 0)
                return false;

            longestLineManager.needsRecalculation = true;

            if (stringManager.HasMultilineCharacters(text))
            {
                throw new ArgumentException(
                    "text cannot contain newline characters (\r, \n, \r\n). Use AddLines or similar functions");
            }

            undoRedo.RecordUndoAction(() =>
            {
                textManager.SetLineText(line, stringManager.CleanUpString(text));
                selectionManager.ClampToDocument();
            }, line, 1, 1);

            coreTextbox.textRenderer.MarkLineWrapDirty(line);

            eventsManager.CallTextChanged();
            canvasUpdateManager.UpdateText();
            return true;
        }

        public void DuplicateLine(int line)
        {
            undoRedo.EndBatch();
            if (line >= textManager.LinesCount || line < 0)
                return;

            longestLineManager.needsRecalculation = true;
            undoRedo.RecordUndoAction(() =>
            {
                textManager.InsertOrAdd(line, textManager.GetLineText(line));
                //the text of the cursor only moves down, when the copy is inserted above it
                if (cursorManager.LineNumber >= line)
                    cursorManager.LineNumber += 1;
                selectionManager.ClampToDocument();
            }, line, 1, 2);

            //the cursor moved down with its line
            scrollManager.UpdateScrollToShowCursor(false);

            eventsManager.CallTextChanged();
            canvasUpdateManager.UpdateAll();
        }
    }
}
