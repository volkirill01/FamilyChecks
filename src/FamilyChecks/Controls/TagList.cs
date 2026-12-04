using FamilyChecks.Resources.Styles;
using Microsoft.Maui.Layouts;

namespace FamilyChecks.Controls;

/// <summary>Compact wrapping tag badges; all pages share the same text-hashed palette.</summary>
public sealed class TagList : ContentView
{
    public static readonly BindableProperty TagsProperty = BindableProperty.Create(
        nameof(Tags), typeof(IEnumerable<string>), typeof(TagList), null,
        propertyChanged: (view, _, _) => ((TagList)view).Rebuild());
    private readonly FlexLayout _tags = new()
    {
        Direction = FlexDirection.Row, Wrap = FlexWrap.Wrap,
        JustifyContent = FlexJustify.End, AlignItems = FlexAlignItems.Center, AlignContent = FlexAlignContent.Center
    };
    public IEnumerable<string>? Tags
    {
        get => (IEnumerable<string>?)GetValue(TagsProperty);
        set => SetValue(TagsProperty, value);
    }

    public TagList()
    {
        Content = _tags;
        InputTransparent = true;
        HorizontalOptions = LayoutOptions.End;
        VerticalOptions = LayoutOptions.Center;
    }

    private void Rebuild()
    {
        _tags.Children.Clear();
        foreach (var tag in Tags ?? [])
        {
            var colors = TagPalette.For(tag);
            var badge = new Border
            {
                Style = (Style)Application.Current!.Resources["TagChipStyle"],
                Content = new Label { Text = tag, Style = (Style)Application.Current.Resources["TagChipLabelStyle"] }
            };
            badge.SetAppThemeColor(BackgroundColorProperty, colors.Light, colors.Dark);
            _tags.Children.Add(badge);
        }
        IsVisible = _tags.Children.Count > 0;
    }
}
