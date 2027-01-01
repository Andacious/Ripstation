using Terminal.Gui.App;

namespace Ripstation.Services;

internal sealed class TerminalDispatcher(IApplication application) : IUiDispatcher
{
    public void Post(Action action) => application.Invoke(action);
}
