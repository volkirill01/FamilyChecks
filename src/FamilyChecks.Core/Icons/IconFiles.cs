namespace FamilyChecks.Core;

/// <summary>Original SVGs are files; SQLite holds only names, tags and content hashes.</summary>
public sealed class IconFiles(string root)
{
    public const string BundledScope = "__bundled_icons";
    public string PathFor(string scope, string filename, string contentHash = "")
    {
        IconDefinition.ValidateFilename(filename);
        if (contentHash.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(contentHash, "^[a-f0-9]{64}$"))
            throw new ArgumentException("Неверная контрольная сумма иконки.");
        return Path.Combine(root, SvgValidation.Hash(scope), contentHash, filename + ".svg");
    }
    public async Task WriteAsync(string scope, string filename, string svg, string contentHash = "")
    {
        SvgValidation.Validate(svg);
        if (contentHash.Length > 0 && SvgValidation.Hash(svg) != contentHash)
            throw new InvalidDataException("Файл иконки не соответствует контрольной сумме.");
        var path = PathFor(scope, filename, contentHash);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        await File.WriteAllTextAsync(temporary, svg, new System.Text.UTF8Encoding(false));
        File.Move(temporary, path, true);
    }
    public async Task<string> ReadAsync(string scope, string filename, string contentHash = "")
    {
        using var stream = File.OpenRead(PathFor(scope, filename, contentHash));
        return await SvgValidation.ReadAsync(stream);
    }
    public bool Exists(string scope, string filename, string contentHash = "") => File.Exists(PathFor(scope, filename, contentHash));
}
