using System.Globalization;
using System.Text.Json;

namespace NteOmikuji.Core.Localization;

/// <summary>A language the interface can show, from the built-in files or the folder beside the exe.</summary>
public sealed record UiLanguage(string Code, string Name, bool BuiltIn);

/// <summary>
/// The interface text in one language. Missing text falls back to English, then to
/// Traditional Chinese, so a partial translation still shows everything.
/// </summary>
/// <remarks>
/// A JSON file of the same name in the override folder replaces built-in text key by
/// key, and a file with a new name adds a language, so text can be fixed or translated
/// without a new release. Files whose names start with an underscore are left alone,
/// which keeps the reference copies from taking effect.
/// </remarks>
public sealed class UiText
{
    public const string Chinese = "zh-hant";
    public const string English = "en";
    public const string NameKey = "language.name";
    public const string ReferencePrefix = "_";
    private const string ResourcePrefix = "locales.";

    private static readonly string[] BuiltInCodes = [Chinese, English];
    private static volatile UiText _current = Load(Chinese, null);

    private readonly IReadOnlyList<IReadOnlyDictionary<string, string>> _chain;

    private UiText(string code, IReadOnlyList<IReadOnlyDictionary<string, string>> chain, IReadOnlyList<string> issues)
    {
        Code = code;
        _chain = chain;
        Issues = issues;
    }

    /// <summary>The language shown now. Core code reads text from here; the app replaces it when the choice changes.</summary>
    public static UiText Current
    {
        get => _current;
        set => _current = value;
    }

    public string Code { get; }

    /// <summary>Override files that could not be read. The text they would have changed stays built in.</summary>
    public IReadOnlyList<string> Issues { get; }

    /// <summary>The text for a key, or the key itself when no language has it, so a gap is visible rather than blank.</summary>
    public string this[string key]
    {
        get
        {
            foreach (var table in _chain)
            {
                if (table.TryGetValue(key, out var text))
                {
                    return text;
                }
            }
            return key;
        }
    }

    /// <summary>Fills <c>{0}</c>-style slots. A hand-edited template with broken braces is shown as written.</summary>
    public string this[string key, params object?[] args]
    {
        get
        {
            var template = this[key];
            try
            {
                return string.Format(CultureInfo.CurrentCulture, template, args);
            }
            catch (FormatException)
            {
                return template;
            }
        }
    }

    /// <summary>Every key under a prefix, with the prefix removed, for page scripts that draw text themselves.</summary>
    public IReadOnlyDictionary<string, string> Section(string prefix)
    {
        var section = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var table in _chain.Reverse())
        {
            foreach (var (key, text) in table)
            {
                if (key.StartsWith(prefix, StringComparison.Ordinal))
                {
                    section[key[prefix.Length..]] = text;
                }
            }
        }
        return section;
    }

    /// <param name="overrideFolder">The folder beside the exe that may hold edited or added languages.</param>
    public static UiText Load(string code, string? overrideFolder)
    {
        code = Normalize(code);
        var issues = new List<string>();
        var chain = new List<IReadOnlyDictionary<string, string>>();
        foreach (var language in new[] { code, English, Chinese }.Distinct())
        {
            var table = new Dictionary<string, string>(BuiltIn(language), StringComparer.Ordinal);
            if (overrideFolder is not null && ReadOverride(overrideFolder, language, issues) is { } edited)
            {
                foreach (var (key, text) in edited)
                {
                    table[key] = text;
                }
            }
            if (table.Count > 0)
            {
                chain.Add(table);
            }
        }
        return new UiText(code, chain, issues);
    }

    /// <summary>Built-in languages first, then ones only the override folder has.</summary>
    public static IReadOnlyList<UiLanguage> Available(string? overrideFolder)
    {
        var languages = BuiltInCodes.Select(code => new UiLanguage(code, Load(code, overrideFolder)[NameKey], true)).ToList();
        foreach (var code in OverrideCodes(overrideFolder).Where(code => !BuiltInCodes.Contains(code)).Order(StringComparer.Ordinal))
        {
            var name = ReadOverride(overrideFolder!, code, []) is { } table && table.TryGetValue(NameKey, out var own) ? own : code;
            languages.Add(new UiLanguage(code, name, false));
        }
        return languages;
    }

    /// <summary>
    /// The language that best matches Windows. Any Chinese gets Traditional Chinese, the
    /// closest available; a language with no file gets English.
    /// </summary>
    public static string Match(CultureInfo culture, IReadOnlyCollection<string> available)
    {
        for (var current = culture; !string.IsNullOrEmpty(current.Name); current = current.Parent)
        {
            var name = Normalize(current.Name);
            if (available.Contains(name))
            {
                return name;
            }
            if (name.StartsWith("zh", StringComparison.Ordinal))
            {
                return Chinese;
            }
        }
        return English;
    }

    /// <summary>The built-in text, which translators can copy as a starting point.</summary>
    public static string BuiltInJson(string code)
    {
        using var stream = Resource(code);
        if (stream is null)
        {
            return "{}";
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static IReadOnlyList<string> BuiltInLanguages => BuiltInCodes;

    public static IReadOnlyDictionary<string, string> BuiltIn(string code)
    {
        using var stream = Resource(Normalize(code));
        return stream is null ? new Dictionary<string, string>() : Parse(stream);
    }

    public static string Normalize(string code) => code.Trim().Replace('_', '-').ToLowerInvariant() switch
    {
        "zh-tw" or "zh-hk" or "zh-mo" or "zh-hant-tw" or "zh-hant-hk" or "zh-hant-mo" => Chinese,
        var other => other,
    };

    private static Stream? Resource(string code) =>
        typeof(UiText).Assembly.GetManifestResourceStream(ResourcePrefix + code + ".json");

    private static IEnumerable<string> OverrideCodes(string? folder)
    {
        if (folder is null || !Directory.Exists(folder))
        {
            return [];
        }
        try
        {
            return Directory.EnumerateFiles(folder, "*.json")
                .Select(Path.GetFileNameWithoutExtension)
                .OfType<string>()
                .Where(name => !name.StartsWith(ReferencePrefix, StringComparison.Ordinal))
                .Select(Normalize)
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static Dictionary<string, string>? ReadOverride(string folder, string code, List<string> issues)
    {
        var path = Path.Combine(folder, code + ".json");
        if (!File.Exists(path))
        {
            return null;
        }
        try
        {
            using var stream = File.OpenRead(path);
            return Parse(stream);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            issues.Add($"{Path.GetFileName(path)}: {exception.Message}");
            return null;
        }
    }

    /// <summary>Reads a flat object of strings. Other values are skipped, so a stray number does not lose the whole file.</summary>
    private static Dictionary<string, string> Parse(Stream stream)
    {
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("The top level must be an object.");
        }
        var table = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { } text)
            {
                table[property.Name] = text;
            }
        }
        return table;
    }
}
