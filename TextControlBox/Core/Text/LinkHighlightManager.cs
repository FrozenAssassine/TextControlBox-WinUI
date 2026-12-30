using System.Collections.Generic;
using System.Text.RegularExpressions;
using TextControlBoxNS.Core.Renderer;
using TextControlBoxNS.Models;
using Windows.Foundation;

namespace TextControlBoxNS.Core.Text
{
    internal class LinkHighlightManager
    {
        public List<LinkInfo> links = new List<LinkInfo>();

        public bool HighlightLinks = true;

        private EventsManager eventsManager;
        private TextRenderer textRenderer;
        private CoreTextControlBox coreTextControlBox;
        private readonly Regex linkRegex = new Regex(@"(https?:\/\/[^\s]+)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        public void Init(TextRenderer textRenderer, CoreTextControlBox coreTextControlBox, EventsManager eventsManager)
        {
            this.textRenderer = textRenderer;
            this.coreTextControlBox = coreTextControlBox;
            this.eventsManager = eventsManager;
        }

        public void FindLinks()
        {
            this.links.Clear();
            foreach (Match match in linkRegex.Matches(textRenderer.RenderedText))
            {
                this.links.Add(new LinkInfo
                {
                    StartIndex = match.Index,
                    Length = match.Length,
                    Url = match.Value,
                });
            }
        }

        /// <summary>Link below a point of the text canvas, null when there is none.</summary>
        internal string GetLinkAt(Point position)
        {
            if (textRenderer.DrawnTextLayout == null)
                return null;

            //the layout is moved by the scroll position when it is drawn
            float x = (float)position.X - (textRenderer.IsWordWrapEnabled ? 0 : textRenderer.HorizontalOffset);
            float y = (float)position.Y - textRenderer.GetSelectionTopMargin();
            textRenderer.DrawnTextLayout.HitTest(x, y, out var region);

            //it always returns the nearest character, so check that the point is really on it. The bounds are shifted
            //by the baseline of the custom line spacing, only the distance to the first row can be used.
            float rowHeight = System.Math.Max(1, textRenderer.SingleLineHeight);
            double firstRowY = textRenderer.DrawnTextLayout.GetCaretPosition(0, false).Y;
            int row = (int)System.Math.Round((region.LayoutBounds.Y - firstRowY) / rowHeight);
            if (x < region.LayoutBounds.Left || x > region.LayoutBounds.Right || row != (int)System.Math.Floor(y / rowHeight))
                return null;

            foreach (var link in links)
            {
                if (region.CharacterIndex >= link.StartIndex && region.CharacterIndex < link.StartIndex + link.Length)
                    return link.Url;
            }
            return null;
        }

        public void CheckLinkHover(Point position)
        {
            if (GetLinkAt(position) != null)
                coreTextControlBox.ChangeCursor(Microsoft.UI.Input.InputSystemCursorShape.Hand);
            else
                ResetCursorAfterHover();
        }

        public void ResetCursorAfterHover()
        {
            coreTextControlBox.ChangeCursor(Microsoft.UI.Input.InputSystemCursorShape.IBeam);
        }

        public void CheckLinkClicked(Point position)
        {
            string url = GetLinkAt(position);
            if (url != null)
                eventsManager.CallLinkClicked(url);
        }

        public bool NeedsCheckLinkHighlights()
        {
            return HighlightLinks && links.Count > 0;
        }
    }
}
