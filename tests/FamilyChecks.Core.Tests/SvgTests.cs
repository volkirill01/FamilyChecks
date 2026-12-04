using System.Text;
using Xunit;

namespace FamilyChecks.Core.Tests;

public sealed class SvgTests
{
    public const string Safe = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 24 24\"><path d=\"M0 0L24 24\"/></svg>";
    [Fact] public async Task AllBundledIconsAreSeededInSqliteWithUniqueNamesAndBilingualTags()
    {
        var directory = Directory.CreateTempSubdirectory("familychecks-icon-tests-");
        try
        {
            await using var database = new LocalDatabase(Path.Combine(directory.FullName, "catalog.db3"));
            var icons = await database.IconsAsync("local");
            Assert.Equal(BundledFiles().Select(Path.GetFileNameWithoutExtension).Order(), icons.Select(i => i.Filename).Order());
            Assert.Equal(icons.Count, icons.Select(i => i.Filename).Distinct().Count());
            foreach (var icon in icons) icon.Validate();
            Assert.Contains(icons, i => IconCatalog.Matches(i, "КОШЕЛЕК"));
            Assert.Contains(icons, i => IconCatalog.Matches(i, "search"));
            Assert.Contains(icons, i => IconCatalog.Matches(i, "стрелка вниз"));
            Assert.DoesNotContain(icons, i => IconCatalog.Matches(i, "кофе мотоцикл"));
        }
        finally { directory.Delete(true); }
    }
    [Theory]
    [InlineData("<script>alert(1)</script>")]
    [InlineData("<image href='external.png'/>")]
    [InlineData("<use href='other.svg#icon'/>")]
    [InlineData("<path onclick='alert(1)'/>")]
    [InlineData("<path style='fill:url(other.svg)'/>")]
    [InlineData("<foreignObject/>")]
    [InlineData("<g xml:base='external'/>")]
    public void RejectsActiveContentAndExternalResources(string element) =>
        Assert.Throws<InvalidDataException>(() => SvgValidation.Validate($"<svg xmlns='http://www.w3.org/2000/svg'>{element}</svg>"));
    [Fact] public void RejectsDtd() => Assert.Throws<InvalidDataException>(() => SvgValidation.Validate("<!DOCTYPE svg [<!ENTITY x 'unsafe'>]><svg xmlns='http://www.w3.org/2000/svg'>&x;</svg>"));
    [Fact] public void RejectsExternalStylesheetInstructions() => Assert.Throws<InvalidDataException>(() => SvgValidation.Validate("<?xml-stylesheet href='external.css'?>" + Safe));
    [Fact] public async Task EnforcesByteLimitIncludingMultibyteText()
    {
        var input = Encoding.UTF8.GetBytes(Safe + new string('я', SvgValidation.MaximumBytes / 2));
        await Assert.ThrowsAsync<InvalidDataException>(() => SvgValidation.ReadAsync(new MemoryStream(input)));
        var head = "<svg xmlns='http://www.w3.org/2000/svg'><!--";
        var tail = "--></svg>";
        var atLimit = head + new string('x', SvgValidation.MaximumBytes - head.Length - tail.Length) + tail;
        Assert.Equal(SvgValidation.MaximumBytes, Encoding.UTF8.GetByteCount(SvgValidation.Validate(atLimit)));
    }
    [Fact] public void FilenameIsSafeAndCollisionResistant()
    {
        var first = SvgValidation.NewFilename("../../Иконка.svg"); var second = SvgValidation.NewFilename("../../Иконка.svg");
        IconDefinition.ValidateFilename(first); Assert.NotEqual(first, second); Assert.DoesNotContain('.', first);
    }
    [Fact] public void EverySuppliedSvgPassesValidation()
    {
        foreach (var file in BundledFiles()) SvgValidation.Validate(File.ReadAllText(file));
    }

    private static string[] BundledFiles()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "FamilyChecks.slnx"))) directory = directory.Parent;
        Assert.NotNull(directory);
        return Directory.GetFiles(Path.Combine(directory.FullName, "Resources", "Icons"), "*.svg");
    }
}
