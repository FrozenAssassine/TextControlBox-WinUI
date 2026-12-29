using Microsoft.UI.Dispatching;

namespace TextControlBoxNS.Core;

internal class InitializationManager
{
    private EventsManager eventsManager;
    private DispatcherQueue dispatcherQueue;

    public bool initDone = false;
    public int[] canvasDrawed = [0, 0, 0];
    private bool loaded =false;
    public void Init(EventsManager eventsManager, DispatcherQueue dispatcherQueue)
    {
        this.eventsManager = eventsManager;
        this.dispatcherQueue = dispatcherQueue;
    }

    public void TextboxInitDone() 
    {
        initDone = true;
        CheckInitialized();
    }

    public void CanvasDrawed(int index)
    {
        canvasDrawed[index] = 1;
        CheckInitialized();
    }

    public void CheckInitialized()
    {
        if(!loaded && initDone && canvasDrawed[0] == canvasDrawed[1] && canvasDrawed[1] == canvasDrawed[2] && canvasDrawed[2] == 1)
        {
            loaded = true;
            //not from inside the draw call of the canvas: an exception in a handler of the host would end the process there
            if (dispatcherQueue == null || !dispatcherQueue.TryEnqueue(eventsManager.CallLoaded))
                eventsManager.CallLoaded();
        }
    }
}
