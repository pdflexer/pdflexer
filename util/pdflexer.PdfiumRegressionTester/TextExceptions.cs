using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace pdflexer.PdfiumRegressionTester;

internal sealed class TextSkipEntry
{
    public string Pdf { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
}

internal sealed class TextIgnoreEntry
{
    public string Pdf { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public List<int> BaselineIgnores { get; set; } = new();
    public List<int> CandidateIgnores { get; set; } = new();
}

internal sealed class TextExceptionsDocument
{
    public int SchemaVersion { get; set; } = 1;
    public List<TextSkipEntry> Skips { get; set; } = new();
    public List<TextIgnoreEntry> Ignores { get; set; } = new();
}

internal sealed class IgnoreSetup
{
    public HashSet<int> BaselineIgnores { get; init; } = new();
    public HashSet<int> CandidateIgnores { get; init; } = new();
    public string Category { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
}

internal sealed class TextExceptionStore
{
    public static readonly IReadOnlySet<string> AllowedCategories = new HashSet<string>(StringComparer.Ordinal)
    {
        "accepted-difference",
        "temp-suppression",
        "pdfium-limitation",
        "malformed-pdf"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false
    };

    public Dictionary<string, TextSkipEntry> Skips { get; }
    public Dictionary<string, IgnoreSetup> Ignores { get; }

    private TextExceptionStore(Dictionary<string, TextSkipEntry> skips, Dictionary<string, IgnoreSetup> ignores)
    {
        Skips = skips;
        Ignores = ignores;
    }

    public static string? ResolvePath(string? dataDir)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            candidates.Add(Path.Combine(dataDir, "baselines", "text-exceptions.json"));
            candidates.Add(Path.Combine(dataDir, "text-exceptions.json"));
        }
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "baselines", "text-exceptions.json"));

        return candidates.FirstOrDefault(File.Exists);
    }

    public static TextExceptionStore Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"Text exceptions file not found: {path}", path);
        }

        return Parse(File.ReadAllText(path), path);
    }

    public static TextExceptionStore Parse(string json, string sourceName = "text-exceptions.json")
    {
        ValidateNoDuplicateJsonObjectKeys(json, sourceName);

        var doc = JsonSerializer.Deserialize<TextExceptionsDocument>(json, JsonOptions)
            ?? throw new InvalidDataException($"Unable to deserialize {sourceName}.");

        var skips = new Dictionary<string, TextSkipEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in doc.Skips)
        {
            ValidateEntryFields(entry.Pdf, entry.Category, entry.Reason, "skips", sourceName);
            if (!skips.TryAdd(entry.Pdf, entry))
            {
                throw new InvalidDataException($"Duplicate skip entry '{entry.Pdf}' in {sourceName}.");
            }
        }

        var ignores = new Dictionary<string, IgnoreSetup>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in doc.Ignores)
        {
            ValidateEntryFields(entry.Pdf, entry.Category, entry.Reason, "ignores", sourceName);
            var setup = new IgnoreSetup
            {
                BaselineIgnores = new HashSet<int>(entry.BaselineIgnores ?? new List<int>()),
                CandidateIgnores = new HashSet<int>(entry.CandidateIgnores ?? new List<int>()),
                Category = entry.Category,
                Reason = entry.Reason
            };
            if (!ignores.TryAdd(entry.Pdf, setup))
            {
                throw new InvalidDataException($"Duplicate ignore entry '{entry.Pdf}' in {sourceName}.");
            }
        }

        return new TextExceptionStore(skips, ignores);
    }

    private static void ValidateEntryFields(string? pdf, string? category, string? reason, string section, string sourceName)
    {
        if (string.IsNullOrWhiteSpace(pdf))
        {
            throw new InvalidDataException($"Empty pdf name in '{section}' of {sourceName}.");
        }

        if (pdf.EndsWith(".pdf.pdf", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Double '.pdf.pdf' extension in '{section}' entry '{pdf}' of {sourceName}.");
        }

        if (string.IsNullOrWhiteSpace(category) || !AllowedCategories.Contains(category))
        {
            throw new InvalidDataException($"Invalid category '{category}' for '{pdf}' in {sourceName}. Allowed: {string.Join(", ", AllowedCategories)}");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new InvalidDataException($"Missing reason for '{pdf}' in '{section}' of {sourceName}.");
        }
    }

    private static void ValidateNoDuplicateJsonObjectKeys(string json, string sourceName)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false
        });

        var objectKeys = new Stack<HashSet<string>>();
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                    objectKeys.Push(new HashSet<string>(StringComparer.Ordinal));
                    break;
                case JsonTokenType.EndObject:
                    if (objectKeys.Count > 0)
                    {
                        objectKeys.Pop();
                    }
                    break;
                case JsonTokenType.PropertyName:
                    if (objectKeys.Count > 0)
                    {
                        var name = reader.GetString() ?? string.Empty;
                        if (!objectKeys.Peek().Add(name))
                        {
                            throw new InvalidDataException($"Duplicate JSON property '{name}' detected in {sourceName}.");
                        }
                    }
                    break;
            }
        }
    }
}
