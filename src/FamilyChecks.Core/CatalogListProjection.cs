using System.Collections.ObjectModel;

namespace FamilyChecks.Core;

/// <summary>Keeps visible collections and unchanged row objects stable between snapshots.</summary>
public static class CatalogListProjection
{
    public static void UpdateProducts(ObservableCollection<Product> target, IReadOnlyList<Product> desired) =>
        Reconcile(target, desired, item => item.Id, (a, b) =>
            a.Id == b.Id && a.Name == b.Name && a.Icon == b.Icon && a.Deleted == b.Deleted && a.Tags.SequenceEqual(b.Tags));

    public static void UpdateIcons(ObservableCollection<IconDefinition> target, IReadOnlyList<IconDefinition> desired) =>
        Reconcile(target, desired, item => item.Filename, (a, b) =>
            a.Filename == b.Filename && a.IsBundled == b.IsBundled && a.ContentHash == b.ContentHash &&
            a.Deleted == b.Deleted && a.Tags.SequenceEqual(b.Tags));

    private static void Reconcile<T>(ObservableCollection<T> target, IReadOnlyList<T> desired,
        Func<T, string> key, Func<T, T, bool> same)
    {
        var wanted = desired.Select(key).ToHashSet(StringComparer.Ordinal);
        for (var index = target.Count - 1; index >= 0; index--)
            if (!wanted.Contains(key(target[index]))) target.RemoveAt(index);

        for (var index = 0; index < desired.Count; index++)
        {
            var item = desired[index];
            if (index >= target.Count) { target.Add(item); continue; }
            if (key(target[index]) != key(item))
            {
                var existing = index + 1;
                while (existing < target.Count && key(target[existing]) != key(item)) existing++;
                if (existing == target.Count) target.Insert(index, item);
                else target.Move(existing, index);
            }
            if (!same(target[index], item)) target[index] = item;
        }
    }
}
