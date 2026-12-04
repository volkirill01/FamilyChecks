using Microsoft.Maui.Dispatching;

namespace FamilyChecks.Controls;

/// <summary>Shared search input, SVG search icon and conditional clear action.</summary>
public partial class AppSearchBar : ContentView
{
    public static readonly BindableProperty TextProperty = BindableProperty.Create(
        nameof(Text), typeof(string), typeof(AppSearchBar), "", BindingMode.TwoWay);
    public static readonly BindableProperty PlaceholderProperty = BindableProperty.Create(
        nameof(Placeholder), typeof(string), typeof(AppSearchBar), "Введите название или тег");
    public static readonly BindableProperty SearchDelayMillisecondsProperty = BindableProperty.Create(
        nameof(SearchDelayMilliseconds), typeof(int), typeof(AppSearchBar), 180);
    private readonly IDispatcherTimer _searchTimer;
    private TextChangedEventArgs? _pendingSearch;
    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Placeholder { get => (string)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }
    public int SearchDelayMilliseconds { get => (int)GetValue(SearchDelayMillisecondsProperty); set => SetValue(SearchDelayMillisecondsProperty, value); }
    public event EventHandler<TextChangedEventArgs>? TextChanged;
    public event EventHandler<TextChangedEventArgs>? SearchChanged;
    public Task DismissKeyboardAsync() => Content is AppTextField field ? field.DismissKeyboardAsync() : Task.CompletedTask;
    public AppSearchBar()
    {
        _searchTimer = Dispatcher.CreateTimer();
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick += (_, _) => PublishSearch();
        InitializeComponent();
        Unloaded += (_, _) => { _searchTimer.Stop(); _pendingSearch = null; };
    }
    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (Text != e.NewTextValue) Text = e.NewTextValue;
        TextChanged?.Invoke(this, e);
        _searchTimer.Stop();
        _pendingSearch = e;
        // Input/clear-button state stays immediate; only filtering is delayed.
        if (string.IsNullOrEmpty(e.NewTextValue) || SearchDelayMilliseconds <= 0) PublishSearch();
        else
        {
            _searchTimer.Interval = TimeSpan.FromMilliseconds(SearchDelayMilliseconds);
            _searchTimer.Start();
        }
    }
    private void PublishSearch()
    {
        var change = _pendingSearch; _pendingSearch = null;
        if (change is not null) SearchChanged?.Invoke(this, change);
    }
}
