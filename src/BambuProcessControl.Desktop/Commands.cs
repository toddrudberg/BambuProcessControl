using System.Windows.Input;

namespace BambuProcessControl.Desktop;

public sealed class AsyncCommand(Func<Task> action, Func<bool> canExecute) : ICommand
{
    private bool running;
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !running && canExecute();
    public async void Execute(object? parameter) => await ExecuteAsync();
    public async Task ExecuteAsync()
    {
        if (!CanExecute(null)) return;
        running = true;
        RaiseCanExecuteChanged();
        try { await action(); }
        finally { running = false; RaiseCanExecuteChanged(); }
    }
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
