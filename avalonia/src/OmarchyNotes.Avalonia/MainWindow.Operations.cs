using global::Avalonia;
using global::Avalonia.Controls;
using global::Avalonia.Layout;
using OmarchyNotes.Core;

namespace OmarchyNotes.Avalonia;

public sealed partial class MainWindow
{
    private CancellationTokenSource? currentOperation;
    private async Task<bool> SaveEveryWindow()
    {
        if (!await SaveAll()) return false;
        return App.CurrentNotes == null || await App.CurrentNotes.FlushOtherWindows(this);
    }
    private async Task<T> WithProgress<T>(Window owner, string title, Func<T> operation)
    {
        if (currentOperation != null) throw new InvalidOperationException("Wait for the current operation to finish.");
        using var cancellation = new CancellationTokenSource(); currentOperation = cancellation;
        var window = MakeDialog(title); var completed = false;
        var panel = new StackPanel { Margin = new Thickness(24), Spacing = 18 };
        panel.Children.Add(Label(title, 24, true)); var message = Label("This may take a moment."); panel.Children.Add(message);
        var cancel = Button("Cancel operation", () => { cancellation.Cancel(); message.Text = "Cancelling…"; }, "cancel-operation"); panel.Children.Add(cancel); window.Content = panel;
        window.Closing += (_, e) => { if (!completed) { e.Cancel = true; cancellation.Cancel(); message.Text = "Cancelling…"; } };
        var showing = window.ShowDialog(owner);
        try
        {
            return await Task.Run(() => { using var scope = OperationCancellation.Begin(cancellation.Token); OperationCancellation.Check(); return operation(); });
        }
        finally
        {
            completed = true; window.Close(); await showing; currentOperation = null;
        }
    }
    private async Task WithProgress(Window owner, string title, Action operation) => await WithProgress(owner, title, () => { operation(); return true; });
}
