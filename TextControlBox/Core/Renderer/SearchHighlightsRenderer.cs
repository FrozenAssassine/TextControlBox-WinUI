using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Microsoft.Graphics.Canvas.UI.Xaml;
using System.Text.RegularExpressions;
using TextControlBoxNS.Helper;
using Windows.UI;

namespace TextControlBoxNS.Core.Renderer
{
    internal class SearchHighlightsRenderer
    {
        public static void RenderHighlights(
            CanvasDrawEventArgs args,
            CanvasDrawingSession drawingSession,
            CanvasTextLayout drawnTextLayout,
            string renderedText,
            int[] possibleLines,
            Regex searchRegex,
            float scrollOffsetX,
            float offsetTop,
            Color searchHighlightColor)
        {
            if (searchRegex == null || possibleLines == null || possibleLines.Length == 0)
                return;

            //draw the characters only to the drawingSession, which gets passed as a 
            //CanvasCommandList instance for efficient batched rendering 

            MatchCollection matches = searchRegex.Matches(renderedText);
            for (int j = 0; j < matches.Count; j++)
            {
                var match = matches[j];

                var layoutRegion = drawnTextLayout.GetCharacterRegions(match.Index, match.Length);
                //a match in a wrapped line can continue on the next row, every row is its own region
                foreach (var region in layoutRegion)
                    drawingSession.FillRectangle(Utils.CreateRect(region.LayoutBounds, scrollOffsetX, offsetTop), searchHighlightColor);
            }
            return;
        }
    }
}
