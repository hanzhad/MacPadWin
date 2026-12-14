using MacPadWin.Models;

namespace MacPadWin.Gestures;

public interface IGestureEngine
{
    void ProcessFrame(TouchFrame frame, GestureContext context, IList<GestureAction> actions);

    void Tick(long nowMs, IList<GestureAction> actions);

    void Reset(IList<GestureAction> actions);
}
