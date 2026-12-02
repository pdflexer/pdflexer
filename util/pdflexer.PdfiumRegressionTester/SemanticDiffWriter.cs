using System.Text.Json;

namespace pdflexer.PdfiumRegressionTester;

internal static class SemanticDiffWriter
{
    private const int DefaultMaxDifferences = 25;
    private const int MaxValuePreviewChars = 160;

    public static bool SnapshotsMatch(string baselinePath, string candidatePath)
    {
        using var baseline = JsonDocument.Parse(File.ReadAllText(baselinePath));
        using var candidate = JsonDocument.Parse(File.ReadAllText(candidatePath));
        return JsonElementsEqual(baseline.RootElement, candidate.RootElement);
    }

    public static void WriteDiff(string baselinePath, string candidatePath, string diffPath, int maxDifferences = DefaultMaxDifferences)
    {
        using var baseline = JsonDocument.Parse(File.ReadAllText(baselinePath));
        using var candidate = JsonDocument.Parse(File.ReadAllText(candidatePath));

        var diffs = new List<SemanticFieldDifference>();
        CollectDifferences("$", baseline.RootElement, candidate.RootElement, diffs);

        var changedPages = new SortedSet<int>();
        foreach (var diff in diffs)
        {
            if (TryExtractPageNumber(diff.Path, out var pageNumber))
            {
                changedPages.Add(pageNumber);
            }
        }

        using var writer = new StreamWriter(diffPath, false);
        writer.WriteLine($"baseline:  {baselinePath}");
        writer.WriteLine($"candidate: {candidatePath}");
        writer.WriteLine($"total_differences: {diffs.Count}");
        writer.WriteLine(changedPages.Count > 0
            ? $"changed_pages: {string.Join(", ", changedPages)}"
            : "changed_pages: document-level / none");

        var shown = Math.Min(maxDifferences, diffs.Count);
        for (var i = 0; i < shown; i++)
        {
            var diff = diffs[i];
            writer.WriteLine();
            writer.WriteLine($"[{i + 1}] {diff.Path}");
            writer.WriteLine($"  baseline:  {diff.BaselineValue}");
            writer.WriteLine($"  candidate: {diff.CandidateValue}");
        }

        if (diffs.Count > shown)
        {
            writer.WriteLine();
            writer.WriteLine($"... +{diffs.Count - shown} additional difference(s) omitted (limit {maxDifferences}).");
        }
    }

    internal static bool JsonElementsEqual(JsonElement left, JsonElement right)
    {
        if (left.ValueKind != right.ValueKind)
        {
            return false;
        }

        switch (left.ValueKind)
        {
            case JsonValueKind.Object:
                var rightProperties = right.EnumerateObject().ToDictionary(x => x.Name, x => x.Value);
                var propertyCount = 0;
                foreach (var leftProperty in left.EnumerateObject())
                {
                    propertyCount++;
                    if (!rightProperties.TryGetValue(leftProperty.Name, out var rightValue))
                    {
                        return false;
                    }

                    if (!JsonElementsEqual(leftProperty.Value, rightValue))
                    {
                        return false;
                    }
                }

                return propertyCount == rightProperties.Count;
            case JsonValueKind.Array:
                var leftItems = left.EnumerateArray();
                var rightItems = right.EnumerateArray();
                while (true)
                {
                    var hasLeft = leftItems.MoveNext();
                    var hasRight = rightItems.MoveNext();
                    if (hasLeft != hasRight)
                    {
                        return false;
                    }

                    if (!hasLeft)
                    {
                        return true;
                    }

                    if (!JsonElementsEqual(leftItems.Current, rightItems.Current))
                    {
                        return false;
                    }
                }
            case JsonValueKind.String:
                return string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal);
            case JsonValueKind.Number:
                return string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal);
            case JsonValueKind.True:
            case JsonValueKind.False:
                return left.GetBoolean() == right.GetBoolean();
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return true;
            default:
                return string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal);
        }
    }

    private static void CollectDifferences(string path, JsonElement left, JsonElement right, List<SemanticFieldDifference> diffs)
    {
        if (left.ValueKind != right.ValueKind)
        {
            diffs.Add(new SemanticFieldDifference(path, FormatElement(left), FormatElement(right)));
            return;
        }

        switch (left.ValueKind)
        {
            case JsonValueKind.Object:
            {
                var rightMap = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var prop in right.EnumerateObject())
                {
                    rightMap[prop.Name] = prop.Value;
                }

                foreach (var prop in left.EnumerateObject())
                {
                    var childPath = $"{path}.{prop.Name}";
                    if (!rightMap.Remove(prop.Name, out var rightVal))
                    {
                        diffs.Add(new SemanticFieldDifference(childPath, FormatElement(prop.Value), "<missing>"));
                        continue;
                    }

                    CollectDifferences(childPath, prop.Value, rightVal, diffs);
                }

                foreach (var extra in rightMap)
                {
                    diffs.Add(new SemanticFieldDifference($"{path}.{extra.Key}", "<missing>", FormatElement(extra.Value)));
                }
                break;
            }
            case JsonValueKind.Array:
            {
                var leftList = left.EnumerateArray().ToList();
                var rightList = right.EnumerateArray().ToList();
                if (leftList.Count != rightList.Count)
                {
                    diffs.Add(new SemanticFieldDifference($"{path}.length", leftList.Count.ToString(), rightList.Count.ToString()));
                }

                var shared = Math.Min(leftList.Count, rightList.Count);
                for (var i = 0; i < shared; i++)
                {
                    CollectDifferences($"{path}[{i}]", leftList[i], rightList[i], diffs);
                }
                break;
            }
            case JsonValueKind.String:
                if (!string.Equals(left.GetString(), right.GetString(), StringComparison.Ordinal))
                {
                    diffs.Add(new SemanticFieldDifference(path, FormatElement(left), FormatElement(right)));
                }
                break;
            case JsonValueKind.Number:
                if (!string.Equals(left.GetRawText(), right.GetRawText(), StringComparison.Ordinal))
                {
                    diffs.Add(new SemanticFieldDifference(path, left.GetRawText(), right.GetRawText()));
                }
                break;
            case JsonValueKind.True:
            case JsonValueKind.False:
                if (left.GetBoolean() != right.GetBoolean())
                {
                    diffs.Add(new SemanticFieldDifference(path, left.GetBoolean().ToString(), right.GetBoolean().ToString()));
                }
                break;
        }
    }

    private static bool TryExtractPageNumber(string path, out int pageNumber)
    {
        const string marker = "$.Pages[";
        if (path.StartsWith(marker, StringComparison.Ordinal))
        {
            var end = path.IndexOf(']', marker.Length);
            if (end > marker.Length && int.TryParse(path.AsSpan(marker.Length, end - marker.Length), out var index))
            {
                pageNumber = index + 1;
                return true;
            }
        }

        pageNumber = 0;
        return false;
    }

    private static string FormatElement(JsonElement el)
    {
        var raw = el.ValueKind == JsonValueKind.String
            ? (el.GetString() ?? string.Empty).Replace("\r", "\\r").Replace("\n", "\\n")
            : el.GetRawText().Replace("\r", "\\r").Replace("\n", "\\n");

        return raw.Length <= MaxValuePreviewChars
            ? raw
            : raw[..MaxValuePreviewChars] + "...";
    }

    private sealed record SemanticFieldDifference(string Path, string BaselineValue, string CandidateValue);
}
