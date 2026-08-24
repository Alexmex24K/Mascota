using System;

namespace DesktopPet.Core.Input;

/// <summary>
/// Watches for the cursor bumping the very top edge of the primary screen twice in quick
/// succession, near its horizontal center — no clicking involved, just running the pointer
/// into the ceiling the way you'd tap it. Watched globally through a low-level mouse hook:
/// the gesture has to work over whatever application happens to be focused, and the pet's own
/// windows don't cover that strip anyway, so a normal pointer handler could never see it.
/// </summary>
public interface ITopEdgeGestureWatcher : IDisposable
{
    event Action? DoubleTappedTopEdge;

    /// <summary>
    /// Every left-button press anywhere on the desktop, in screen coordinates — the same global
    /// view the gesture needs, reused so the drawer can notice a click that landed outside itself
    /// and dismiss. Raised on the hook's own thread.
    /// </summary>
    event Action<int, int>? LeftButtonPressed;

    void Start();
}
