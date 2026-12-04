using FamilyChecks.Services;

namespace FamilyChecks.Controls;

public partial class QuestionDialog : ContentView
{
    private TaskCompletionSource<string?>? _result;
    public QuestionDialog() => InitializeComponent();
    public async Task<string?> ShowAsync(string title, string message, IReadOnlyList<DialogChoice> choices,
        string cancelText, CancellationToken cancellationToken)
    {
        if (_result is not null) throw new InvalidOperationException("Диалог уже открыт.");
        var result = _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        DialogTitle.Text = title; DialogMessage.Text = message; CancelButton.Text = cancelText;
        Actions.Children.Clear(); Actions.ColumnDefinitions.Clear(); Actions.RowDefinitions.Clear();
        var columns = choices.Count < 3 ? choices.Count + 1 : 2;
        for (var column = 0; column < columns; column++) Actions.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
        for (var row = 0; row < (choices.Count + columns) / columns; row++) Actions.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        Actions.Add(CancelButton, 0, 0);
        var index = 1;
        foreach (var choice in choices)
        {
            var button = new Button { Text = choice.Text, AutomationId = "dialog-" + choice.Id };
            button.Style = (Style)Application.Current!.Resources[choice.Destructive ? "DestructiveButtonStyle" : "BaseButtonStyle"];
            button.Clicked += (_, _) => result.TrySetResult(choice.Id);
            Actions.Add(button, index % columns, index / columns);
            index++;
        }
        IsVisible = true;
        Dispatcher.Dispatch(() => { CancelButton.Focus(); SemanticScreenReader.Default.Announce(title + ". " + message); });
        using var registration = cancellationToken.Register(() => result.TrySetResult(null));
        try { return await result.Task; }
        finally { IsVisible = false; Actions.Children.Clear(); _result = null; }
    }
    public bool Cancel()
    {
        if (_result is null) return false;
        _result.TrySetResult(null); return true;
    }
    private void OnCancelClicked(object? sender, EventArgs e) => Cancel();
}
