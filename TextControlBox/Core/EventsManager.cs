using System;

namespace TextControlBoxNS.Core;

internal class EventsManager
{
    private SearchManager searchManager;
    private CursorManager cursorManager;

    public delegate void ZoomChangedEvent(int zoomFactor);
    public event ZoomChangedEvent ZoomChanged;

    public delegate void TextChangedEvent();
    public event TextChangedEvent TextChanged;

    public delegate void SelectionChangedEvent(SelectionChangedEventHandler args);
    public event SelectionChangedEvent SelectionChanged;

    public delegate void GotFocusEvent();
    public event GotFocusEvent GotFocus;

    public delegate void LostFocusEvent();
    public event LostFocusEvent LostFocus;

    public delegate void LoadedEvent();
    public event LoadedEvent Loaded;

    public delegate void TextLoadedEvent();
    public event TextLoadedEvent TextLoaded;

    public delegate void LinkClickedEvent(string url);
    public event LinkClickedEvent LinkClicked;

    public delegate void TabsSpacesChangedEvent(bool spacesInsteadTabs, int spaces);
    public event TabsSpacesChangedEvent TabsSpacesChanged;

    public delegate void LineEndingChangedEvent(LineEnding lineEnding);
    public event LineEndingChangedEvent LineEndingChanged;


    private SelectionChangedEventHandler args = new SelectionChangedEventHandler();


    public void Init(SearchManager searchManager, CursorManager cursorManager)
    {
        this.searchManager = searchManager;
        this.cursorManager = cursorManager;
    }

    private Exception _hostException;

    //Used as exception filter: only remembers the exception and never catches it, so it reaches the caller unchanged
    private bool MarkHostException(Exception ex)
    {
        _hostException = ex;
        return false;
    }

    /// <summary>True when the exception was thrown by a TextChanged, SelectionChanged or LinkClicked handler of the hosting app.
    /// These are raised after an edit is complete. Other events can be raised in the middle of an undo step and do not count.</summary>
    internal bool IsHostException(Exception ex) => ex != null && ReferenceEquals(ex, _hostException);

    public void CallTextChanged()
    {
        //also without a subscriber, the search lines have to follow the text
        if (searchManager.IsSearchOpen)
            searchManager.UpdateSearchLines();

        try { TextChanged?.Invoke(); }
        catch (Exception ex) when (MarkHostException(ex)) { }
    }

    public void CallSelectionChanged()
    {
        if (SelectionChanged == null)
            return;

        args.CharacterPositionInLine = cursorManager.GetCurPosInLine() + 1;
        args.LineNumber = cursorManager.LineNumber;

        try { SelectionChanged.Invoke(args); }
        catch (Exception ex) when (MarkHostException(ex)) { }
    }

    public void CallZoomChanged(int zoomFactor)
    {
        ZoomChanged?.Invoke(zoomFactor);
    }

    public void CallGotFocus()
    {
        GotFocus?.Invoke();
    }
    public void CallLostFocus()
    {
        LostFocus?.Invoke();
    }

    public void CallLoaded()
    {
        Loaded?.Invoke();
    }
    public void CallTextLoaded()
    {
        TextLoaded?.Invoke();
    }

    public void CallLinkClicked(string url)
    {
        try { LinkClicked?.Invoke(url); }
        catch (Exception ex) when (MarkHostException(ex)) { }
    }
  
    public void CallTabsSpacesChanged(bool spacesInsteadTabs, int spaces)
    {
        TabsSpacesChanged?.Invoke(spacesInsteadTabs, spaces);
    }

    public void CallLineEndingChanged(LineEnding lineEnding)
    {
        this.LineEndingChanged?.Invoke(lineEnding);
    }
}
