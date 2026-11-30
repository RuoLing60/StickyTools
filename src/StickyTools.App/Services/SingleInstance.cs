using System;
using System.Threading;
using System.Windows.Threading;

namespace StickyTools.App.Services;

/// <summary>
/// One running copy only. A second launch signals the first one to show its console
/// (even if it is hidden in the tray) and then exits.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = "StickyTools.App.Mutex.v1";
    private const string ShowEventName = "StickyTools.App.ShowConsole.v1";
    private const string StopEventName = "StickyTools.App.Stop.v1";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle? _showEvent;
    private readonly EventWaitHandle? _stopEvent;
    private Thread? _listener;
    private bool _ownsMutex;

    public SingleInstance()
    {
        _mutex = new Mutex(true, MutexName, out var createdNew);
        _ownsMutex = createdNew;
        IsFirstInstance = createdNew;

        if (createdNew)
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            _stopEvent = new EventWaitHandle(false, EventResetMode.ManualReset, StopEventName);
        }
        else
        {
            try
            {
                using var existing = EventWaitHandle.OpenExisting(ShowEventName);
                existing.Set();
            }
            catch
            {
                // The first instance may still be starting; the mutex still prevents a second copy.
            }
        }
    }

    public bool IsFirstInstance { get; }

    public void Listen(Action showConsole)
    {
        if (!IsFirstInstance || _showEvent is null || _stopEvent is null) return;
        _listener = new Thread(() =>
        {
            var handles = new WaitHandle[] { _showEvent, _stopEvent };
            while (true)
            {
                var index = WaitHandle.WaitAny(handles);
                if (index == 1) break;
                try
                {
                    showConsole();
                }
                catch
                {
                    // Never let the listener die because the UI is shutting down.
                }
            }
        })
        {
            IsBackground = true,
            Name = "StickyTools single-instance listener"
        };
        _listener.Start();
    }

    public void Dispose()
    {
        try { _stopEvent?.Set(); } catch { }
        try { _listener?.Join(400); } catch { }
        _showEvent?.Dispose();
        _stopEvent?.Dispose();

        if (_ownsMutex)
        {
            try { _mutex.ReleaseMutex(); } catch { }
        }
        _mutex.Dispose();
        _ownsMutex = false;
    }
}
