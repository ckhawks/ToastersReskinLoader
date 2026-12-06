using System;

namespace ToasterReskinLoader.core;

/// Marshals work onto Unity's main thread via the game's MainThreadDispatcher (Puck.Core),
/// which LifecycleManager pumps once per frame. Background TCP callbacks (probe pinger,
/// server-preview pings) fire on worker threads, but UIToolkit element mutations must
/// happen on the main thread. Exceptions thrown by the action are logged by the game.
public static class MainThread
{
    public static void Run(Action action)
    {
        if (action == null) return;
        global::MainThreadDispatcher.Enqueue(action);
    }
}
