using System.Windows.Input;

namespace AzMud.Mobile.Views;

/// <summary>A command that runs an action with its parameter.</summary>
internal sealed class DelegateCommand(Action<object?> execute) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute(parameter);
}
