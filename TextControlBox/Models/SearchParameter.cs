using System.Text.RegularExpressions;

namespace TextControlBoxNS.Models;
internal class SearchParameter
{
    public SearchParameter(string word, bool wholeWord = false, bool matchCase = false)
    {
        Word = word;
        WholeWord = wholeWord;
        MatchCase = matchCase;

        //no \b: next to a symbol it asks for a word character, so "C++" or "#include" would never be found
        string expression = wholeWord ? @"(?<!\w)" + Regex.Escape(word) + @"(?!\w)" : Regex.Escape(word);

        //culture invariant like the ordinal comparison that looks for the matching lines, "I" is no "ı" in a turkish system
        Regex = new Regex(expression, matchCase ? RegexOptions.CultureInvariant : RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    }

    public bool WholeWord { get; set; }
    public bool MatchCase { get; set; }
    public string Word { get; set; }
    public Regex Regex { get; }
}
