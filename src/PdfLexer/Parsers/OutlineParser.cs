using PdfLexer.DOM;
using System.Collections.Generic;
using System.Linq;

namespace PdfLexer.Parsers;

internal class OutlineParser
{
    private readonly PdfDocument _doc;
    private readonly Dictionary<IPdfObject, PdfPage> _pageMap;
    private readonly HashSet<PdfDictionary> _visitedItems = new(ReferenceEqualityComparer.Instance);
    private readonly int _maxDepth;

    public OutlineParser(PdfDocument doc)
    {
        _doc = doc;
        _maxDepth = Math.Max(1, ParsingContext.Current.Options.MaxNestingDepth);
        _pageMap = new Dictionary<IPdfObject, PdfPage>();
        if (doc.Pages != null)
        {
            foreach (var page in doc.Pages)
            {
                _pageMap[page.NativeObject] = page;
            }
        }
    }

    public static BookmarkNode? Parse(PdfDocument doc)
    {
        if (doc.Catalog.TryGetValue<PdfDictionary>(PdfName.Outlines, out var outlines))
        {
            var parser = new OutlineParser(doc);
            var root = new BookmarkNode { Title = "ROOT" };
            if (outlines.TryGetValue<PdfDictionary>(PdfName.First, out var first))
            {
                parser.ParseSiblings(first, root, 0);
            }
            return root;
        }

        return null;
    }

    private void ParseSiblings(PdfDictionary first, BookmarkNode parent, int depth)
    {
        if (depth >= _maxDepth)
        {
            return;
        }

        var current = first;
        while (current != null)
        {
            if (!_visitedItems.Add(current))
            {
                break;
            }

            var node = ParseItem(current, depth);
            parent.Children.Add(node);

            if (current.TryGetValue<PdfDictionary>(PdfName.Next, out var next))
            {
                current = next;
            }
            else
            {
                current = null; // Stop
            }
        }
    }

    private BookmarkNode ParseItem(PdfDictionary item, int depth)
    {
        var node = new BookmarkNode();
        node.Title = item.GetOptionalValue<PdfString>(PdfName.Title)?.Value ?? "";

        // Destination
        IPdfObject? dest = null;
        if (item.TryGetValue(PdfName.Dest, out var d))
        {
            dest = d.Resolve();
        }
        else if (item.TryGetValue<PdfDictionary>(PdfName.A, out var action))
        {
            var type = action.GetOptionalValue<PdfName>(PdfName.TypeName);
            var subtype = action.GetOptionalValue<PdfName>(PdfName.Subtype);
            var s = action.GetOptionalValue<PdfName>(PdfName.S);

            if ((type == PdfName.GoTo || subtype == PdfName.GoTo || s == PdfName.GoTo) && action.TryGetValue(PdfName.D, out var ad))
            {
                dest = ad.Resolve();
            }
        }

        if (dest != null)
        {
            // Resolve to page object if possible
            var pageObj = ResolvePage(dest);
            if (pageObj != null)
            {
                node.Destination = pageObj;
                if (_pageMap.TryGetValue(pageObj, out var page))
                {
                    page.Outlines.Add(node);
                }
            }
            else
            {
                node.Destination = dest; // Keep raw destination if resolution fails or it's not a page
            }
        }

        // Color
        if (item.TryGetValue<PdfArray>(PdfName.C, out var cArr) && cArr.Count == 3)
        {
            var colors = new double[3];
            var valid = true;
            for (int i = 0; i < 3; i++)
            {
                if (cArr[i].Resolve() is PdfNumber num)
                {
                    colors[i] = (double)num;
                }
                else
                {
                    valid = false;
                    break;
                }
            }
            if (valid)
            {
                node.Color = colors;
            }
        }

        // Style
        if (item.TryGetValue<PdfNumber>(PdfName.F, out var style))
        {
            node.Style = (int?)style;
        }

        // Count (Open/Closed state)
        if (item.TryGetValue<PdfNumber>(PdfName.Count, out var count))
        {
            var cnt = (int?)count;
            node.IsOpen = cnt != null && cnt.Value > 0;
        }
        else
        {
            node.IsOpen = true;
        }

        // Children
        if (item.TryGetValue<PdfDictionary>(PdfName.First, out var firstChild))
        {
            ParseSiblings(firstChild, node, depth + 1);
        }

        return node;
    }

    private IPdfObject? ResolvePage(IPdfObject dest)
    {
        dest = dest.Resolve();
        if (dest.Type == PdfObjectType.NameObj || dest.Type == PdfObjectType.StringObj)
        {
            var resolved = ResolveNamedDest(dest);
            if (resolved == null) { return null; }
            dest = resolved.Resolve();
        }

        if (dest.Type == PdfObjectType.DictionaryObj)
        {
            var dict = (PdfDictionary)dest;
            if (dict.GetOptionalValue<PdfName>(PdfName.TypeName) == PdfName.Page)
            {
                return dict;
            }

            if (dict.TryGetValue(PdfName.D, out var d))
            {
                dest = d.Resolve();
            }
        }

        if (dest.Type == PdfObjectType.ArrayObj)
        {
            var arr = (PdfArray)dest;
            if (arr.Count > 0)
            {
                var p = arr[0].Resolve();
                if (p.Type == PdfObjectType.DictionaryObj && ((PdfDictionary)p).GetOptionalValue<PdfName>(PdfName.TypeName) == PdfName.Page)
                {
                    return p;
                }
            }
        }
        return null;
    }

    internal IPdfObject? ResolveNamedDest(IPdfObject dest)
    {
        string? name = null;
        if (dest is PdfName n) name = n.Value;
        else if (dest is PdfString s) name = s.Value;

        if (name == null) return null;

        if (_doc.Catalog.TryGetValue<PdfDictionary>(new PdfName("Dests"), out var dests))
        {
            if (dests.TryGetValue(new PdfName(name), out var val)) return val;
        }

        if (_doc.Catalog.TryGetValue<PdfDictionary>(new PdfName("Names"), out var names))
        {
            if (names.TryGetValue<PdfDictionary>(new PdfName("Dests"), out var destsTree))
            {
                return ResolveInNameTree(destsTree, name, new HashSet<PdfDictionary>(ReferenceEqualityComparer.Instance), 0);
            }
        }

        return null;
    }

    private IPdfObject? ResolveInNameTree(PdfDictionary tree, string key, HashSet<PdfDictionary> visited, int depth)
    {
        if (depth >= _maxDepth || !visited.Add(tree))
        {
            return null;
        }

        if (tree.TryGetValue<PdfArray>(new PdfName("Limits"), out var limits) && limits.Count == 2)
        {
            var min = limits[0].Resolve() as PdfString;
            var max = limits[1].Resolve() as PdfString;
            if (min != null && max != null)
            {
                if (string.CompareOrdinal(key, min.Value) < 0 || string.CompareOrdinal(key, max.Value) > 0)
                {
                    return null;
                }
            }
        }

        if (tree.TryGetValue<PdfArray>(new PdfName("Names"), out var names))
        {
            for (int i = 0; i < names.Count - 1; i += 2)
            {
                var k = names[i].Resolve() as PdfString;
                if (k != null && k.Value == key)
                {
                    return names[i + 1].Resolve();
                }
            }
        }

        if (tree.TryGetValue<PdfArray>(new PdfName("Kids"), out var kids))
        {
            foreach (var kid in kids)
            {
                var kidDict = kid.Resolve() as PdfDictionary;
                if (kidDict != null)
                {
                    var result = ResolveInNameTree(kidDict, key, visited, depth + 1);
                    if (result != null) return result;
                }
            }
        }

        return null;
    }
}
