using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace FamilyChecks.Core;

public static partial class SvgValidation
{
    public const int MaximumProductIconSizeKB = 512;
    public const int MaximumBytes = MaximumProductIconSizeKB * 1024;
    public static string ImportHint => $"Выберите SVG до {MaximumProductIconSizeKB} КБ и добавьте теги для поиска.";
    private static string SizeError => $"Размер SVG не должен превышать {MaximumProductIconSizeKB} КБ.";
    private static readonly HashSet<string> Elements = new(StringComparer.Ordinal)
    {
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "defs", "clipPath", "mask", "linearGradient", "radialGradient", "stop", "title", "desc", "use"
    };

    public static string Validate(string svg)
    {
        if (Encoding.UTF8.GetByteCount(svg) > MaximumBytes)
            throw new InvalidDataException(SizeError);
        try
        {
            using var text = new StringReader(svg);
            using var reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                MaxCharactersInDocument = MaximumBytes
            });
            var document = XDocument.Load(reader);
            if (document.DescendantNodes().OfType<XProcessingInstruction>().Any())
                throw new InvalidDataException("SVG не должен подключать внешние таблицы стилей.");
            if (document.Root?.Name != XName.Get("svg", "http://www.w3.org/2000/svg"))
                throw new InvalidDataException("Выберите SVG-иконку.");
            var count = 0;
            foreach (var element in document.Root.DescendantsAndSelf())
            {
                if (++count > 10000 || element.Ancestors().Take(65).Count() > 64 ||
                    element.Name.NamespaceName != "http://www.w3.org/2000/svg" || !Elements.Contains(element.Name.LocalName))
                    throw new InvalidDataException("SVG содержит неподдерживаемые элементы.");
                foreach (var attribute in element.Attributes().Where(a => !a.IsNamespaceDeclaration))
                {
                    var name = attribute.Name.LocalName;
                    var value = attribute.Value.Trim();
                    if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                        name is "base" || (name == "href" && !value.StartsWith('#')) ||
                        ExternalReference().IsMatch(value) || value.Contains("@", StringComparison.Ordinal))
                        throw new InvalidDataException("SVG не должен содержать скрипты или внешние ресурсы.");
                }
            }
            return svg;
        }
        catch (XmlException exception)
        {
            throw new InvalidDataException("SVG повреждён или содержит запрещённые XML-данные.", exception);
        }
    }

    [GeneratedRegex(@"(?i)(?:https?:|data:|file:|javascript:|//|url\(\s*['"" ]*[^#])")]
    private static partial Regex ExternalReference();

    public static string Hash(string content) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    public static string NewFilename(string original)
    {
        var stem = Regex.Replace(Path.GetFileNameWithoutExtension(original).ToLowerInvariant(), "[^a-z0-9_-]+", "_").Trim('_', '-');
        if (stem.Length == 0) stem = "icon";
        return $"{stem[..Math.Min(stem.Length, 80)]}_{Guid.NewGuid():N}";
    }

    public static async Task<string> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            if (output.Length + read > MaximumBytes)
                throw new InvalidDataException(SizeError);
            output.Write(buffer, 0, read);
        }
        try { return Validate(new UTF8Encoding(false, true).GetString(output.ToArray())); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("Сохраните SVG в кодировке UTF-8.", ex); }
    }
}
