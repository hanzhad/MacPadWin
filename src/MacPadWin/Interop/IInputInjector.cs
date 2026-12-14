using MacPadWin.Models;

namespace MacPadWin.Interop;

public interface IInputInjector
{
    void Execute(GestureAction action);

    GestureContext GetGestureContext();
}
