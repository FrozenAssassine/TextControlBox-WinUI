using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using TextControlBoxNS.Core.Selection;
using TextControlBoxNS.Core.Text;
using TextControlBoxNS.Extensions;
using TextControlBoxNS.Helper;
using TextControlBoxNS.Models;

namespace TextControlBoxNS.Core;

internal class SearchManager
{
    public int[] MatchingSearchLines = null;
    public bool IsSearchOpen = false;
    public SearchParameter searchParameter = null;
    private TextManager textManager;
    private SelectionManager selectionManager;

    public void Init(TextManager textManager, SelectionManager selectionManager = null)
    {
        this.textManager = textManager;
        this.selectionManager = selectionManager;
    }

    public InternSearchResult FindNext(CursorPosition cursorPosition)
    {
        if (!IsSearchOpen || MatchingSearchLines == null || MatchingSearchLines.Length == 0)
            return new InternSearchResult(SearchResult.NotFound, null);

        int startLine = cursorPosition.LineNumber;
        int startIndex = cursorPosition.CharacterPosition;

        if (selectionManager != null && selectionManager.HasSelection)
        {
            var ordered = selectionManager.OrderTextSelectionSeparated();
            startLine = ordered.endLine;
            startIndex = ordered.endChar;
        }

        for (int i = 0; i < MatchingSearchLines.Length; i++)
        {
            int lineNumber = MatchingSearchLines[i];
            if (lineNumber < startLine || lineNumber >= textManager.totalLines.Count) continue;
            string line = textManager.totalLines[lineNumber];
            MatchCollection matches = Regex.Matches(line, searchParameter.SearchExpression);

            foreach (Match match in matches)
            {
                if (lineNumber > startLine || match.Index >= startIndex)
                {
                    cursorPosition.SetChangeValues(lineNumber, match.Index + match.Length);
                    return new InternSearchResult(SearchResult.Found, new TextSelection(0, 0, lineNumber, match.Index, lineNumber, match.Index + match.Length));
                }
            }
        }
        return new InternSearchResult(SearchResult.ReachedEnd, null);
    }

    /// <summary>Returns the selection when it covers exactly one search match, like after FindNext, otherwise null.</summary>
    public TextSelection GetSelectedMatch()
    {
        if (!IsSearchOpen || searchParameter == null || selectionManager == null || !selectionManager.HasSelection)
            return null;

        var ordered = selectionManager.OrderTextSelectionSeparated();
        if (ordered.startLine != ordered.endLine || ordered.startLine < 0 || ordered.startLine >= textManager.LinesCount)
            return null;

        foreach (Match match in Regex.Matches(textManager.totalLines[ordered.startLine], searchParameter.SearchExpression))
        {
            if (match.Index == ordered.startChar && match.Index + match.Length == ordered.endChar)
                return new TextSelection(0, 0, ordered.startLine, ordered.startChar, ordered.endLine, ordered.endChar);
        }
        return null;
    }

    public InternSearchResult FindPrevious(CursorPosition cursorPosition)
    {
        if (!IsSearchOpen || MatchingSearchLines == null || MatchingSearchLines.Length == 0)
            return new InternSearchResult(SearchResult.NotFound, null);

        int startLine = cursorPosition.LineNumber;
        int startIndex = cursorPosition.CharacterPosition;

        if (selectionManager != null && selectionManager.HasSelection)
        {
            var ordered = selectionManager.OrderTextSelectionSeparated();
            startLine = ordered.startLine;
            startIndex = ordered.startChar;
        }

        for (int i = MatchingSearchLines.Length - 1; i >= 0; i--)
        {
            int lineNumber = MatchingSearchLines[i];
            if (lineNumber > startLine || lineNumber >= textManager.totalLines.Count) continue;
            string line = textManager.totalLines[lineNumber];
            MatchCollection matches = Regex.Matches(line, searchParameter.SearchExpression);

            for (int j = matches.Count - 1; j >= 0; j--)
            {
                Match match = matches[j];
                if (lineNumber < startLine || (lineNumber == startLine && match.Index < startIndex))
                {
                    cursorPosition.SetChangeValues(lineNumber, match.Index);
                    return new InternSearchResult(SearchResult.Found, new TextSelection(0, 0, lineNumber, match.Index, lineNumber, match.Index + match.Length));
                }
            }
        }
        return new InternSearchResult(SearchResult.ReachedBegin, null);
    }

    public void UpdateSearchLines()
    {
        MatchingSearchLines = FindIndexes();
    }

    public SearchResult BeginSearch(string word, bool wholeWord, bool matchCase)
    {
        if (string.IsNullOrEmpty(word))
        {
            EndSearch();
            return SearchResult.InvalidInput;
        }

        searchParameter = new SearchParameter(word, wholeWord, matchCase);
        UpdateSearchLines();

        if (MatchingSearchLines.Length > 0)
            IsSearchOpen = true;

        return MatchingSearchLines.Length > 0 ? SearchResult.Found : SearchResult.NotFound;
    }
    public void EndSearch()
    {
        IsSearchOpen = false;
        MatchingSearchLines = null;
    }

    private int[] FindIndexes()
    {
        List<int> results = new List<int>();
        for (int i = 0; i < textManager.totalLines.Count; i++)
        {
            if (textManager.totalLines[i].Contains(searchParameter))
                results.Add(i);
        };
        return results.ToArray();
    }
}