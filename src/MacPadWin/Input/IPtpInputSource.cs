using MacPadWin.Models;

namespace MacPadWin.Input;

public interface IPtpInputSource : IDisposable
{
    event EventHandler<TouchFrame>? FrameReceived;

    bool IsRunning { get; }

    void Start();
    void Stop();
}
