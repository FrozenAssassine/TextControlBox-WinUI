using Microsoft.Graphics.Canvas.Text;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using TextControlBoxNS.Models;
using Windows.UI.Text;
using static TextControlBoxNS.Core.Text.TextManager;

namespace TextControlBoxNS.Core.Renderer;

internal class SyntaxHighlightingRenderer
{
    public readonly static FontWeight BoldFont = new FontWeight(600);
    public const FontStyle ItalicFont = FontStyle.Italic;

    // Text the rules run over in one go, about 10ms. Longer text is cut to the visible columns first.
    public const int MaxHighlightTextLength = 100_000;
    // Limits the formatting ranges handed to DirectWrite. The rules are merged per character first, so this counts
    // the runs of equal formatting that are actually visible, not the single rule matches. 150 lines of dense code
    // need about 2000 runs. SetColor gets slower than linear (~12ms for 2500, ~45ms for 5000, ~160ms for 10000 ranges).
    // When there are more, only the part of the text that is on screen gets its colors, see TextRenderer.
    public const int MaxHighlightsPerFrame = 5_000;
    // Highlighting runs on the UI thread on every rebuild of the visible text. When the rules together need
    // longer than this, the remaining rules are skipped for the frame instead of freezing the editor.
    public const int MaxHighlightMillisecondsPerFrame = 150;

    // A string or tag that begins on screen is only found with its end, so text right of the screen is matched too
    private const int ColumnContextLength = 500;

    private const byte StyleBold = 1, StyleItalic = 2, StyleUnderline = 4;

    internal readonly record struct HighlightRun(int Start, int Length, Windows.UI.Color Color, bool Bold, bool Italic, bool Underlined);

    public static void ApplyHighlightRuns(CanvasTextLayout drawnTextLayout, List<HighlightRun> runs)
    {
        if (drawnTextLayout == null)
            return;

        int count = Math.Min(runs.Count, MaxHighlightsPerFrame);
        for (int i = 0; i < count; i++)
        {
            var run = runs[i];
            try
            {
                drawnTextLayout.SetColor(run.Start, run.Length, run.Color);
                if (run.Italic)
                    drawnTextLayout.SetFontStyle(run.Start, run.Length, ItalicFont);
                if (run.Bold)
                    drawnTextLayout.SetFontWeight(run.Start, run.Length, BoldFont);
                if (run.Underlined)
                    drawnTextLayout.SetUnderline(run.Start, run.Length, true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ApplyHighlightRuns: DirectWrite formatting failed: {ex.Message}");
                break;
            }
        }
    }

    /// <summary>Cuts the runs to the characters [<paramref name="start"/>, <paramref name="end"/>).</summary>
    internal static List<HighlightRun> ClipRuns(List<HighlightRun> runs, int start, int end)
    {
        var result = new List<HighlightRun>();
        foreach (var run in runs)
        {
            int from = Math.Max(run.Start, start);
            int to = Math.Min(run.Start + run.Length, end);
            if (from < to)
                result.Add(run with { Start = from, Length = to - from });
        }
        return result;
    }

    /// <summary>
    /// Highlights only the columns [<paramref name="columnStart"/>, <paramref name="columnEnd"/>) of every line. The
    /// text far right of them is not needed, the text left of them is still matched as long as it is not too long, because a
    /// string or comment can begin there. The layout holds the columns [layoutStart, layoutStart + layoutLength) of the lines.
    /// </summary>
    internal static List<HighlightRun> ComputeHighlightRunsInColumns(SyntaxHighlightLanguage language, ReadOnlySpan<string> lines, string newLineCharacter, bool isLightTheme,
        int columnStart, int columnEnd, int layoutStart = 0, int layoutLength = int.MaxValue, bool monospace = true)
    {
        var result = new List<HighlightRun>();
        if (language == null)
            return result;

        long cutEnd = (long)columnEnd + ColumnContextLength;
        long lengthFromStart = 0;
        foreach (string line in lines)
            lengthFromStart += Math.Min(line.Length, cutEnd) + newLineCharacter.Length;

        //rules like the csv one count from the start of the line and are cheap compared to a list of patterns
        bool hasRules = language.HighlightRules != null && language.HighlightRules.Length > 0;
        int cutStart = lengthFromStart <= (hasRules ? MaxHighlightTextLength * 4 : MaxHighlightTextLength) ? 0 : columnStart;

        var cutLines = new string[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            int end = (int)Math.Min(lines[i].Length, cutEnd);
            cutLines[i] = cutStart >= end ? "" : lines[i].Substring(cutStart, end - cutStart);
        }

        var runs = ComputeHighlightRuns(language, string.Join(newLineCharacter, cutLines), cutLines, newLineCharacter, isLightTheme, int.MaxValue);

        int cutLineStart = 0, layoutLineStart = 0, runIndex = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            int cutLineEnd = cutLineStart + cutLines[i].Length;
            //tabs and wide characters move the text to the right, so the visible columns begin further left
            bool plain = monospace && !lines[i].AsSpan().ContainsAnyExceptInRange(' ', '~');
            int visibleStart = Math.Max(plain ? columnStart : 0, layoutStart);
            long visibleEnd = Math.Min(columnEnd, (long)layoutStart + layoutLength);

            for (; runIndex < runs.Count && runs[runIndex].Start < cutLineEnd; runIndex++)
            {
                var run = runs[runIndex];
                int from = Math.Max(Math.Max(run.Start, cutLineStart) - cutLineStart + cutStart, visibleStart);
                int to = (int)Math.Min(Math.Min(run.Start + run.Length, cutLineEnd) - cutLineStart + cutStart, visibleEnd);
                if (from < to)
                    result.Add(run with { Start = layoutLineStart + from - layoutStart, Length = to - from });

                //the run continues in the next line, a block comment for example
                if (run.Start + run.Length > cutLineEnd)
                    break;
            }

            cutLineStart = cutLineEnd + newLineCharacter.Length;
            layoutLineStart += Math.Clamp(lines[i].Length - layoutStart, 0, layoutLength) + newLineCharacter.Length;
        }
        return result;
    }

    // The rules are applied in order and a later rule overwrites an earlier one. That is done on a per character
    // buffer first, so only the merged result reaches DirectWrite and a limit never drops the last rules (which are
    // usually the strings and comments) but only cuts off the end of the text.
    internal static List<HighlightRun> ComputeHighlightRuns(SyntaxHighlightLanguage language, string text, ReadOnlySpan<string> lines, string newLineCharacter, bool isLightTheme, int maxRuns = MaxHighlightsPerFrame, int maxMilliseconds = MaxHighlightMillisecondsPerFrame)
    {
        var runs = new List<HighlightRun>();
        if (language == null || string.IsNullOrEmpty(text))
            return runs;

        int textLength = text.Length;
        //0 means not highlighted, every highlight color is opaque
        uint[] colors = ArrayPool<uint>.Shared.Rent(textLength);
        byte[] styles = ArrayPool<byte>.Shared.Rent(textLength);
        try
        {
            Array.Clear(colors, 0, textLength);
            Array.Clear(styles, 0, textLength);
            long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();

            bool TimeIsUp() => System.Diagnostics.Stopwatch.GetElapsedTime(startTimestamp).TotalMilliseconds > maxMilliseconds;

            if (language.HighlightRules != null && language.HighlightRules.Length > 0)
            {
                foreach (var rule in language.HighlightRules)
                {
                    if (TimeIsUp())
                        break;

                    var highlights = rule.GetHighlights(lines, text, newLineCharacter);
                    if (highlights == null)
                        continue;

                    foreach (var span in highlights)
                        Paint(colors, styles, textLength, span.Start, span.Length, isLightTheme ? span.ColorLight : span.ColorDark, span.Style);
                }
            }
            else if (language.Highlights != null)
            {
                foreach (var highlight in language.Highlights)
                {
                    if (TimeIsUp())
                        break;
                    if (highlight.PrecompiledRegex == null)
                        continue;

                    var color = isLightTheme ? highlight.ColorLight_Clr : highlight.ColorDark_Clr;
                    try
                    {
                        foreach (var match in highlight.PrecompiledRegex.EnumerateMatches(text))
                            Paint(colors, styles, textLength, match.Index, match.Length, color, highlight.CodeStyle);
                    }
                    catch (System.Text.RegularExpressions.RegexMatchTimeoutException)
                    {
                        //the rest of this rule is skipped for this frame
                    }
                }
            }

            int runStart = 0;
            for (int i = 1; i <= textLength; i++)
            {
                if (i < textLength && colors[i] == colors[runStart] && styles[i] == styles[runStart])
                    continue;

                if (colors[runStart] != 0)
                {
                    if (runs.Count >= maxRuns)
                        break;

                    uint c = colors[runStart];
                    byte style = styles[runStart];
                    runs.Add(new HighlightRun(runStart, i - runStart,
                        Windows.UI.Color.FromArgb((byte)(c >> 24), (byte)(c >> 16), (byte)(c >> 8), (byte)c),
                        (style & StyleBold) != 0, (style & StyleItalic) != 0, (style & StyleUnderline) != 0));
                }
                runStart = i;
            }
        }
        finally
        {
            ArrayPool<uint>.Shared.Return(colors);
            ArrayPool<byte>.Shared.Return(styles);
        }
        return runs;
    }

    private static void Paint(uint[] colors, byte[] styles, int textLength, int start, int length, Windows.UI.Color color, CodeFontStyle style)
    {
        if (start < 0 || length <= 0 || start + length > textLength)
            return;

        uint packed = ((uint)Math.Max((byte)1, color.A) << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
        byte styleFlags = 0;
        if (style != null)
            styleFlags = (byte)((style.Bold ? StyleBold : 0) | (style.Italic ? StyleItalic : 0) | (style.Underlined ? StyleUnderline : 0));

        colors.AsSpan(start, length).Fill(packed);
        //like DirectWrite before: a style is only ever added, a later rule does not remove it
        if (styleFlags != 0)
        {
            for (int i = start; i < start + length; i++)
                styles[i] |= styleFlags;
        }
    }

    public static JsonLoadResult GetSyntaxHighlightingFromJson(string json)
    {
        try
        {
            var jsonHighlight = JsonSerializer.Deserialize(json, SyntaxHighlightingJsonContext.Default.JsonSyntaxHighlighting);
            if (jsonHighlight == null)
                return new JsonLoadResult(false, null);

            var highlightLanguage = new SyntaxHighlightLanguage
            {
                Author = jsonHighlight.Author,
                Description = jsonHighlight.Description,
                Highlights = jsonHighlight.Highlights?.Select(ToSyntaxHighlights).ToArray(),
                Name = jsonHighlight.Name,
                //Apply the filter as an array
                Filter = jsonHighlight.Filter?.Split("|", StringSplitOptions.RemoveEmptyEntries) ?? [],
            };
            //an invalid pattern has to fail here and not when the language gets used
            highlightLanguage.CompileAllRegex();
            return new JsonLoadResult(true, highlightLanguage);
        }
        catch (JsonException)
        {
            return new JsonLoadResult(false, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            //an invalid or missing color, the color converter throws different exception types for that
            return new JsonLoadResult(false, null);
        }
    }

    // Same order as Newtonsoft.Json used: the constructor with the flags first, a "CodeStyle" object replaces them.
    private static SyntaxHighlights ToSyntaxHighlights(JsonHighlight highlight)
    {
        var result = new SyntaxHighlights(highlight.Pattern, highlight.ColorLight, highlight.ColorDark, highlight.Bold, highlight.Italic, highlight.Underlined);
        if (highlight.CodeStyle != null)
            result.CodeStyle = new CodeFontStyle(highlight.CodeStyle.Underlined, highlight.CodeStyle.Italic, highlight.CodeStyle.Bold);
        return result;
    }
}
