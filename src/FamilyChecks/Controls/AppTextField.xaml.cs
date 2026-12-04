namespace FamilyChecks.Controls;

/// <summary>Shared input contract; only its internal editor uses a native text widget.</summary>
public partial class AppTextField : ContentView
{
    public static readonly BindableProperty TextProperty = BindableProperty.Create(nameof(Text), typeof(string), typeof(AppTextField), "", BindingMode.TwoWay,
        propertyChanged: (view, _, _) => ((AppTextField)view).UpdateClearButton());
    public static readonly BindableProperty PlaceholderProperty = BindableProperty.Create(nameof(Placeholder), typeof(string), typeof(AppTextField), "");
    public static readonly BindableProperty KeyboardProperty = BindableProperty.Create(nameof(Keyboard), typeof(Keyboard), typeof(AppTextField), Microsoft.Maui.Keyboard.Default);
    public static readonly BindableProperty IsPasswordProperty = BindableProperty.Create(nameof(IsPassword), typeof(bool), typeof(AppTextField), false);
    public static readonly BindableProperty IsReadOnlyProperty = BindableProperty.Create(nameof(IsReadOnly), typeof(bool), typeof(AppTextField), false);
    public static readonly BindableProperty MaxLengthProperty = BindableProperty.Create(nameof(MaxLength), typeof(int), typeof(AppTextField), int.MaxValue);
    public static readonly BindableProperty ReturnTypeProperty = BindableProperty.Create(nameof(ReturnType), typeof(ReturnType), typeof(AppTextField), Microsoft.Maui.ReturnType.Done);
    public static readonly BindableProperty LeadingIconProperty = BindableProperty.Create(nameof(LeadingIcon), typeof(ImageSource), typeof(AppTextField), null,
        propertyChanged: (view, _, _) => ((AppTextField)view).UpdateAppearance());
    public static readonly BindableProperty IsCompactProperty = BindableProperty.Create(nameof(IsCompact), typeof(bool), typeof(AppTextField), false,
        propertyChanged: (view, _, _) => ((AppTextField)view).UpdateAppearance());
    public static readonly BindableProperty CanClearProperty = BindableProperty.Create(nameof(CanClear), typeof(bool), typeof(AppTextField), false,
        propertyChanged: (view, _, _) => ((AppTextField)view).UpdateClearButton());

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public string Placeholder { get => (string)GetValue(PlaceholderProperty); set => SetValue(PlaceholderProperty, value); }
    public Keyboard Keyboard { get => (Keyboard)GetValue(KeyboardProperty); set => SetValue(KeyboardProperty, value); }
    public bool IsPassword { get => (bool)GetValue(IsPasswordProperty); set => SetValue(IsPasswordProperty, value); }
    public bool IsReadOnly { get => (bool)GetValue(IsReadOnlyProperty); set => SetValue(IsReadOnlyProperty, value); }
    public int MaxLength { get => (int)GetValue(MaxLengthProperty); set => SetValue(MaxLengthProperty, value); }
    public ReturnType ReturnType { get => (ReturnType)GetValue(ReturnTypeProperty); set => SetValue(ReturnTypeProperty, value); }
    public ImageSource? LeadingIcon { get => (ImageSource?)GetValue(LeadingIconProperty); set => SetValue(LeadingIconProperty, value); }
    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public bool CanClear { get => (bool)GetValue(CanClearProperty); set => SetValue(CanClearProperty, value); }
    public event EventHandler<TextChangedEventArgs>? TextChanged;
    public event EventHandler? Completed;

    public AppTextField() { InitializeComponent(); UpdateClearButton(); }
    public async Task DismissKeyboardAsync()
    {
        if (!Editor.IsFocused) return;
        await Editor.HideSoftInputAsync(CancellationToken.None);
        Editor.Unfocus();
    }
    private void UpdateAppearance()
    {
        if (FieldBorder is null) return;
        var resources = Application.Current!.Resources;
        FieldBorder.Style = (Style)resources[IsCompact ? "CompactTextFieldFrameStyle" : "TextFieldFrameStyle"];
        Editor.Style = (Style)resources[IsCompact ? "CompactTextFieldEntryStyle" : "TextFieldEntryStyle"];
        LeadingImage.IsVisible = LeadingIcon is not null;
        EditorGrid.ColumnSpacing = 0;
        LeadingImage.Margin = new Thickness(0, 0, LeadingIcon is null ? 0 : 6, 0);
        UpdateState();
    }
    private void UpdateClearButton()
    {
        if (ClearButton is not null) ClearButton.IsVisible = CanClear && !string.IsNullOrEmpty(Text);
    }
    private void OnClearClicked(object? sender, EventArgs e) { Text = ""; Editor.Focus(); }
    private void OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        // Consumers must observe the new value even before the inner binding finishes propagating.
        if (Text != e.NewTextValue) Text = e.NewTextValue;
        UpdateClearButton();
        TextChanged?.Invoke(this, e);
    }
    private void OnCompleted(object? sender, EventArgs e) => Completed?.Invoke(this, e);
    private void OnFocusChanged(object? sender, FocusEventArgs e) => UpdateState();
    protected override void OnPropertyChanged(string? propertyName = null)
    {
        base.OnPropertyChanged(propertyName);
        if (propertyName == nameof(IsEnabled) && FieldBorder is not null) UpdateState();
    }
    private void UpdateState() => VisualStateManager.GoToState(FieldBorder, !IsEnabled ? "Disabled" : Editor.IsFocused ? "Focused" : "Normal");
}

/// <summary>The native editor has no border, underline, background or extra platform padding.</summary>
public sealed class TextFieldEntry : Entry
{
    protected override void OnHandlerChanged()
    {
        base.OnHandlerChanged();
#if ANDROID
        if (Handler?.PlatformView is Android.Widget.EditText editor)
        {
            editor.Background = null;
            editor.SetPadding(0, 0, 0, 0);
        }
#elif WINDOWS
        if (Handler?.PlatformView is Microsoft.UI.Xaml.Controls.TextBox editor)
        {
            editor.BorderThickness = new Microsoft.UI.Xaml.Thickness(0);
            editor.Padding = new Microsoft.UI.Xaml.Thickness(0);
        }
#elif IOS || MACCATALYST
        if (Handler?.PlatformView is UIKit.UITextField editor) editor.BorderStyle = UIKit.UITextBorderStyle.None;
#endif
    }
}
