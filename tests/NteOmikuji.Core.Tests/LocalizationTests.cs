using System.Globalization;
using System.Text.RegularExpressions;
using NteOmikuji.Core.Localization;
using Xunit;

namespace NteOmikuji.Core.Tests;

public sealed partial class LocalizationTests
{
    [GeneratedRegex(@"(?:\bL|UiText\.Current)\[""([^""]+)""")]
    private static partial Regex CodeKey();

    [GeneratedRegex(@"\bt\(""([^""]+)""")]
    private static partial Regex ScriptKey();

    [GeneratedRegex(@"\{(\d+)(?:[:,][^}]*)?\}")]
    private static partial Regex Slot();

    [Fact]
    public void BuiltInLanguagesHaveTheSameKeys()
    {
        var chinese = UiText.BuiltIn(UiText.Chinese).Keys.Order(StringComparer.Ordinal).ToList();
        var english = UiText.BuiltIn(UiText.English).Keys.Order(StringComparer.Ordinal).ToList();

        Assert.NotEmpty(chinese);
        Assert.Equal(chinese.Except(english), []);
        Assert.Equal(english.Except(chinese), []);
    }

    [Fact]
    public void TranslationsFillTheSameSlots()
    {
        var chinese = UiText.BuiltIn(UiText.Chinese);
        var english = UiText.BuiltIn(UiText.English);

        var mismatched = chinese.Keys.Where(english.ContainsKey)
            .Where(key => !Slots(chinese[key]).SetEquals(Slots(english[key])))
            .ToList();

        Assert.Equal(mismatched, []);
    }

    [Fact]
    public void EveryKeyTheCodeUsesExists()
    {
        var known = UiText.BuiltIn(UiText.Chinese);
        var source = Path.Combine(RepositoryRoot(), "src");
        var used = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(path => path.EndsWith(".cs", StringComparison.Ordinal) || path.EndsWith(".razor", StringComparison.Ordinal))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(path => CodeKey().Matches(File.ReadAllText(path)).Select(match => match.Groups[1].Value))
            .ToHashSet();

        Assert.True(used.Count > 300, $"Only {used.Count} keys were found, so the pattern likely no longer matches the code.");
        Assert.Equal(used.Where(key => !known.ContainsKey(key)).Order(StringComparer.Ordinal), []);
    }

    [Fact]
    public void EveryKeyTheShareScriptUsesExists()
    {
        var known = UiText.Load(UiText.Chinese, null).Section("card.");
        var script = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "NteOmikuji.App", "WebRoot", "share.js"));
        var used = ScriptKey().Matches(script).Select(match => match.Groups[1].Value).ToHashSet();

        Assert.NotEmpty(used);
        Assert.Equal(used.Where(key => !known.ContainsKey(key)).Order(StringComparer.Ordinal), []);
    }

    [Fact]
    public void MissingTextFallsBackToEnglishThenTheKey()
    {
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, "ja.json"), """{"language.name": "日本語", "nav.overview": "概要"}""");

        var text = UiText.Load("ja", folder.Path);

        Assert.Equal(("概要", "Raw records", "no.such.key"), (text["nav.overview"], text["nav.records"], text["no.such.key"]));
    }

    [Fact]
    public void AnOverrideFileReplacesOnlyTheKeysItHas()
    {
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, "zh-hant.json"), """{"nav.overview": "我的總覽"}""");

        var text = UiText.Load(UiText.Chinese, folder.Path);

        Assert.Equal(("我的總覽", "原始紀錄"), (text["nav.overview"], text["nav.records"]));
    }

    [Fact]
    public void ReferenceCopiesAndOtherFilesAreNotLanguages()
    {
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, "_en.json"), """{"nav.overview": "Ignored"}""");
        File.WriteAllText(Path.Combine(folder.Path, "ja.json"), """{"language.name": "日本語"}""");
        File.WriteAllText(Path.Combine(folder.Path, "notes.txt"), "not a language");

        var languages = UiText.Available(folder.Path);

        Assert.Equal([UiText.Chinese, UiText.English, "ja"], languages.Select(language => language.Code));
        Assert.Equal("日本語", languages[^1].Name);
        Assert.Equal("Overview", UiText.Load(UiText.English, folder.Path)["nav.overview"]);
    }

    [Fact]
    public void ABrokenOverrideIsReportedAndLeavesTheBuiltInText()
    {
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, "en.json"), "{ not json");

        var text = UiText.Load(UiText.English, folder.Path);

        Assert.Equal("Overview", text["nav.overview"]);
        Assert.Contains("en.json", Assert.Single(text.Issues));
    }

    [Fact]
    public void ABrokenTemplateIsShownAsWritten()
    {
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, "en.json"), """{"common.pulls": "{0 pulls"}""");

        Assert.Equal("{0 pulls", UiText.Load(UiText.English, folder.Path)["common.pulls", 3]);
    }

    [Fact]
    public void TheReferenceCopyIsTheBuiltInText()
    {
        using var folder = new TempFolder();
        File.WriteAllText(Path.Combine(folder.Path, "xx.json"), UiText.BuiltInJson(UiText.English));

        Assert.Equal(UiText.BuiltIn(UiText.English)["nav.overview"], UiText.Load("xx", folder.Path)["nav.overview"]);
    }

    [Theory]
    [InlineData("zh-TW", "zh-hant")]
    [InlineData("zh-HK", "zh-hant")]
    [InlineData("zh-CN", "zh-hant")]
    [InlineData("en-US", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("ja-JP", "en")]
    [InlineData("de-DE", "en")]
    public void WindowsLanguageMapsToTheClosestAvailable(string culture, string expected)
    {
        Assert.Equal(expected, UiText.Match(CultureInfo.GetCultureInfo(culture), UiText.BuiltInLanguages));
    }

    [Fact]
    public void AnAddedLanguageMatchesWindows()
    {
        Assert.Equal("ja", UiText.Match(CultureInfo.GetCultureInfo("ja-JP"), [UiText.Chinese, UiText.English, "ja"]));
    }

    private static HashSet<string> Slots(string template) => Slot().Matches(template).Select(match => match.Groups[1].Value).ToHashSet();

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "NteOmikuji.sln")))
            {
                return folder.FullName;
            }
        }
        throw new DirectoryNotFoundException("The repository root was not found above the test output.");
    }
}
