namespace FamilyChecks.Services;

public sealed record DialogChoice(string Id, string Text, bool Destructive = false);

/// <summary>One application-wide dialog API, rendered by the shared themed page template.</summary>
public static class AppDialog
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task<bool> ConfirmAsync(string title, string message, string confirmText = "Подтвердить",
        string cancelText = "Отмена", bool destructive = false, CancellationToken cancellationToken = default) =>
        await AskAsync(title, message, [new DialogChoice("confirm", confirmText, destructive)], cancelText, cancellationToken) == "confirm";

    public static async Task<string?> AskAsync(string title, string message, IReadOnlyList<DialogChoice> choices,
        string cancelText = "Отмена", CancellationToken cancellationToken = default)
    {
        if (choices.Count is < 1 or > 8 || choices.Select(c => c.Id).Distinct().Count() != choices.Count)
            throw new ArgumentException("Укажите от одного до восьми вариантов с уникальными идентификаторами.", nameof(choices));
        await Gate.WaitAsync(cancellationToken);
        try
        {
            return await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var page = Shell.Current.Navigation.ModalStack.LastOrDefault() ?? Shell.Current.CurrentPage;
                while (page is NavigationPage navigation) page = navigation.CurrentPage;
                if (page is not ThemedContentPage themed)
                    throw new InvalidOperationException("Диалоги доступны на страницах ThemedContentPage.");
                return await themed.QuestionDialog.ShowAsync(title, message, choices, cancelText, cancellationToken);
            });
        }
        finally { Gate.Release(); }
    }
}
