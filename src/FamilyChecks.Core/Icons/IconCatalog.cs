namespace FamilyChecks.Core;

public static class IconCatalog
{
    public static bool Matches(IconDefinition icon, string? query)
    {
        return Matches(string.Join(' ', icon.Tags.Prepend(icon.Filename)), query);
    }

    public static bool Matches(Product product, string? query) => Matches(string.Join(' ', product.Tags.Prepend(product.Name)), query);

    private static bool Matches(string value, string? query)
    {
        var text = Normalize(value);
        return Normalize(query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(word => text.Contains(word, StringComparison.Ordinal));
    }

    public static string Normalize(string value) => value.ToLowerInvariant().Replace('ё', 'е');
    public static string[] ParseTags(string text) => text.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static string[] ValidateTags(string[]? tags, bool required)
    {
        if (tags is null || tags.Length > 48 || (required && tags.Length == 0) ||
            tags.Any(tag => string.IsNullOrWhiteSpace(tag) || tag.Trim().Length > 64))
            throw new ArgumentException(required
                ? "Добавьте от 1 до 48 тегов. Длина тега — до 64 символов."
                : "Можно добавить до 48 тегов. Длина тега — до 64 символов.");
        return tags.Select(tag => tag.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
