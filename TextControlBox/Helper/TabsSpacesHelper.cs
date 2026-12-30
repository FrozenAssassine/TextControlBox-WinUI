using Collections.Pooled;
using Microsoft.UI.Xaml.Shapes;
using System.Collections.Generic;
using System.Linq;
using TextControlBoxNS.Core.Text;

namespace TextControlBoxNS.Helper;

internal class TabsSpacesHelper
{
    public const int DefaultSpaces = 4;
    public const bool DefaultUseSpacesInsteadTabs = false;

    /// <summary>Finds the most frequent step by which the indentation grows from one line to the next. Steps of one
    /// space are alignment (the " *" lines of a block comment) and never an indentation.</summary>
    /// <param name="indents">Leading spaces of all lines that are not blank, in order. 0 for lines indented by tabs,
    /// their depth in spaces is not known.</param>
    private static int FindIndentStep(List<int> indents)
    {
        var steps = new Dictionary<int, int>();
        int previous = 0;
        foreach (int indent in indents)
        {
            int step = indent - previous;
            if (step >= 2)
                steps[step] = steps.GetValueOrDefault(step) + 1;
            previous = indent;
        }

        if (steps.Count == 0)
            return DefaultSpaces;
        return steps.OrderByDescending(x => x.Value).ThenBy(x => x.Key).First().Key;
    }

    private static int CountSpaces(PooledList<string> lines)
    {
        var indents = new List<int>();
        foreach (var line in lines)
        {
            int count = 0;
            while (count < line.Length && line[count] == ' ')
                count++;

            if (count < line.Length)
                indents.Add(line[count] == '\t' ? 0 : count);
        }
        return FindIndentStep(indents);
    }

    public static (bool spacesInsteadTabs, int spaces) DetectTabsSpaces(string text)
    {
        if (text == null)
            return (DefaultUseSpacesInsteadTabs, DefaultSpaces);

        List<int> indents = new();
        int spaceIndentedLines = 0;
        int tabIndentedLines = 0;

        int currentSpaces = 0;
        int currentTabs = 0;
        bool atLineStart = true;

        foreach (char c in text)
        {
            if (c == '\r' || c == '\n')
            {
                currentSpaces = currentTabs = 0;
                atLineStart = true;
                continue;
            }

            if (atLineStart)
            {
                if (c == ' ') { currentSpaces++; continue; }
                if (c == '\t') { currentTabs++; continue; }

                //first character of the text, the indentation of this line is complete
                atLineStart = false;
                if (currentSpaces > 0) spaceIndentedLines++;
                if (currentTabs > 0) tabIndentedLines++;
                indents.Add(currentTabs > 0 ? 0 : currentSpaces);
            }
        }

        // Decide whether tabs or spaces dominate
        bool useSpaces = spaceIndentedLines >= tabIndentedLines;

        if (!useSpaces)
            return (false, 4); // your original behavior for tab-indent

        return (true, FindIndentStep(indents));
    }

    public static (bool spacesInsteadTabs, int spaces) DetectTabsSpaces(PooledList<string> lines)
    {
        int leadingTabs = 0;
        int leadingSpaces = 0;

        foreach (var line in lines)
        {
            int tabs = 0;
            int spaces = 0;
            foreach (char c in line)
            {
                if (c == '\t') tabs++;
                else if (c == ' ') spaces++;
                else break;
            }

            leadingTabs += tabs;
            leadingSpaces += spaces;
        }

        bool useTabs = leadingTabs > leadingSpaces;
        if (useTabs)
            return (false, DefaultSpaces);

        return (true, CountSpaces(lines));
    }
}
