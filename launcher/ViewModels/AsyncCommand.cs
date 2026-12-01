using System.Windows.Input;

namespace SevoPack.ViewModels;

public sealed class AsyncCommand : ICommand
{
    private readonly Func<Task> _action;
    private bool _running;

    public AsyncCommand(Func<Task> action) => _action = action;

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => !_running;

    public async void Execute(object? parameter)
    {
        if (_running) return;
        _running = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try { await _action(); }
        finally
        {
            _running = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
