using Mullion.Core;

namespace Mullion.Interop;

/// <summary>
/// Moves windows for the grid gesture, one request at a time and in order, away
/// from the thread that watches the mouse: moving a window waits for the
/// application that owns it.
///
/// While the user is still choosing cells the window follows the selection.
/// Those moves are only worth making when nothing newer has arrived, so a slow
/// application skips straight to the latest one instead of falling behind.
/// </summary>
internal sealed class WindowMover
{
    private enum Kind
    {
        /// <summary>Show the window at the selection; may be skipped for a newer request.</summary>
        Preview,

        /// <summary>Put the window where it is to stay.</summary>
        Place,

        /// <summary>Put the window back where it was before the previews.</summary>
        PutBack,
    }

    private readonly record struct Request(Kind Kind, nint Window, RectI Bounds, bool KeepSize, GridPlacement? Grid);

    private readonly object _gate = new();
    private readonly List<Request> _requests = [];
    private bool _working;

    // Only the working task touches these: the window being previewed, and how
    // it was before the first preview.
    private nint _previewing;
    private WindowPlacer.Snapshot? _before;

    /// <summary>
    /// Called on a worker thread after a window was placed on grid cells, with the
    /// window and the cells.
    /// </summary>
    public Action<nint, GridPlacement>? GridPlaced { get; set; }

    public void Preview(nint window, RectI bounds) =>
        Add(new Request(Kind.Preview, window, bounds, false, null));

    public void Place(nint window, RectI bounds, bool keepSize, GridPlacement? grid) =>
        Add(new Request(Kind.Place, window, bounds, keepSize, grid));

    public void PutBack(nint window) =>
        Add(new Request(Kind.PutBack, window, default, false, null));

    private void Add(Request request)
    {
        lock (_gate)
        {
            // A preview nobody has seen yet is out of date once anything newer
            // arrives for the same window.
            if (_requests.Count > 0
                && _requests[^1] is { Kind: Kind.Preview } waiting
                && waiting.Window == request.Window)
            {
                _requests.RemoveAt(_requests.Count - 1);
            }

            _requests.Add(request);
            if (_working)
            {
                return;
            }

            _working = true;
        }

        Task.Run(Work);
    }

    private void Work()
    {
        while (true)
        {
            Request request;
            lock (_gate)
            {
                if (_requests.Count == 0)
                {
                    _working = false;
                    return;
                }

                request = _requests[0];
                _requests.RemoveAt(0);
            }

            try
            {
                Run(request);
            }
            catch (Exception ex)
            {
                Log.Write("Moving a window failed.", ex);
            }
        }
    }

    private void Run(Request request)
    {
        switch (request.Kind)
        {
            case Kind.Preview:
                if (_previewing != request.Window)
                {
                    _previewing = request.Window;
                    _before = WindowPlacer.Capture(request.Window);
                }

                WindowPlacer.Place(request.Window, request.Bounds, keepSize: false);
                break;

            case Kind.Place:
                if (_previewing == request.Window)
                {
                    _previewing = 0;
                    _before = null;
                }

                WindowPlacer.Place(request.Window, request.Bounds, request.KeepSize);
                if (request.Grid is { } cells)
                {
                    GridPlaced?.Invoke(request.Window, cells);
                }

                break;

            case Kind.PutBack:
                if (_previewing == request.Window && _before is { } before)
                {
                    WindowPlacer.Restore(request.Window, before);
                }

                _previewing = 0;
                _before = null;
                break;
        }
    }
}
