# Production Review: Regressions & Behavior Changes

## Confirmed & Likely Regressions

1. **[P1] `ContentUtil.ConvertInlineImagesToXObjs` writes Form XObject streams inline, producing invalid PDFs.**
   - Form check was fixed from `/Type` to `/Subtype` ([ContentUtil.cs](src/PdfLexer/Content/ContentUtil.cs#L118)), enabling recursion into Form XObjects that never ran before.
   - `ConvertInlineImagesToXObjsForm` returns a bare `PdfStream`, and [ContentUtil.cs](src/PdfLexer/Content/ContentUtil.cs#L120) stores it straight into `/XObject` without `.Indirect()`. PDF requires streams to be indirect (`N 0 R`); nothing in serialization wraps direct streams, so every form on a processed page (even forms with no inline images) is written inline.
   - Bites `Merge-PdfResources -InlineImages`, which overwrites the original file ([MergePdfResources.cs](src/PdfLexer.Powershell/MergePdfResources.cs#L50)); the new unit test sets up a direct stream the same way so it misses this.
   - **Fix**: Store with `.Indirect()`, and keep the original indirect reference when neither the form stream nor nested forms changed.

2. **[P1] Explicit `/Crypt` stream filters receive the wrong object ID.**
   - `ParsingContext.GetIndirectObject` now restores `CurrentReference` in `finally` ([ParsingContext.cs](src/PdfLexer/ParsingContext.cs#L329)) before stream contents are decoded. Standard stream decryption was updated to use `ObjectId`, while explicit `/Filter /Crypt` calls `CryptFilter.Decode` ([CryptFilter.cs](src/PdfLexer/Filters/CryptFilter.cs#L14)), which still reads `ctx.CurrentReference` (receiving `0` or an unrelated ambient reference—reproduced on object `9 0`).
   - Named crypt filters that derive per-object keys can fail to decode or return corrupt bytes.
   - **Fix**: Pass the stream's `ObjectId` through the explicit `CryptFilter` decode path (or set/restore `ctx.CurrentReference = ObjectId` around `DecodeSingle` in [PdfStream.cs](src/PdfLexer/PdfStream.cs#L390)).

3. **[P1] Double-dispose of cached `DecodedStreamContents` in `PageContentScanner` when `GetDecodedBuffer` throws.**
   - `PageContentScanner.Dispose()` ([PageContentScanner.cs](src/PdfLexer/Content/PageContentScanner.cs#L359-L370)) is now wired into `using` / `finally` across `ContentModelParser`, `TextScanner`, `SimpleWordScanner`, `ImageScanner`, `Redactor`, and `ResourceCleaner`, but two transitions leave `CurrentBuffer` aliased if `GetDecodedBuffer(true)` throws (e.g., corrupt Flate stream or `ThrowOnErrors = true`):
     - `PushForm()` ([PageContentScanner.cs](src/PdfLexer/Content/PageContentScanner.cs#L475-L490)) pushes `Contents = CurrentBuffer!` onto `stack` before `CurrentBuffer = NextForm.Contents.GetDecodedBuffer(true)`. If `GetDecodedBuffer` throws, `Dispose()` disposes `CurrentBuffer` once directly and a second time via `stack[i].Contents?.Dispose()`.
     - `Advance()` ([PageContentScanner.cs](src/PdfLexer/Content/PageContentScanner.cs#L331-L335)) calls `CurrentBuffer?.Dispose()` without clearing `CurrentBuffer = null` before `CurrentStream.Contents.GetDecodedBuffer(true)`. If that throws, `Dispose()` disposes the already-disposed `CurrentBuffer` again.
   - When `StreamContentsCache` or `StreamUsageBasedCache` is active, double-dispose decrements `Users` from `2` to `0` and calls `DisposeFinal()` on a buffer still live in the cache, causing `ObjectDisposedException` or recycled `ArrayPool` reads on subsequent accesses.
   - **Fix**: Set `CurrentBuffer = null;` immediately after `stack.Add(...)` in `PushForm()` and immediately after `CurrentBuffer?.Dispose();` in `Advance()`.

4. **[P1] `CachedContentMutation` crashes on Tagged PDFs with nested forms, drops outer clipping on nested forms, and shifts `/SMask` under non-identity CTM.**
   - **Crash (`NotSupportedException`) on Tagged PDFs**: [CachedContentMutation.cs](src/PdfLexer/Content/Model/CachedContentMutation.cs#L188) only guards `item is not FormContent<T>` at the top level of `content`. If a form contains a `MarkedContentGroup<T>` wrapping a nested `FormContent<T>` (`/Figure BDC /Fm2 Do EMC`), `MarkedContentGroup.ClipFrom` / `ClipExcept` ([MarkedContentGroup.cs](src/PdfLexer/Content/Model/MarkedContentGroup.cs#L162-L182)) delegates to every child and hits `FormContent<T>.ClipFrom` / `ClipExcept` ([FormContent.cs](src/PdfLexer/Content/Model/FormContent.cs#L95-L103)), throwing `NotSupportedException`.
   - **Lost outer clipping on nested `FormContent<T>`**: [CachedContentMutation.cs](src/PdfLexer/Content/Model/CachedContentMutation.cs#L163) parses `form.Stream` with `form.GraphicsState with { Clipping = null }`, line 188 skips `FormContent<T>`, and both cache hit ([CachedContentMutation.cs](src/PdfLexer/Content/Model/CachedContentMutation.cs#L157), changed from `form.GraphicsState`) and cache miss ([CachedContentMutation.cs](src/PdfLexer/Content/Model/CachedContentMutation.cs#L263)) return `GraphicsState = form.GraphicsState with { Clipping = null }`, dropping outer clipping on nested forms.
   - **Shifted `/SMask` (probable, needs repro)**: Parsing from the full outer `form.GraphicsState` ([CachedContentMutation.cs](src/PdfLexer/Content/Model/CachedContentMutation.cs#L163)) propagates `ExtDict` into rebuilt forms. For an `ExtGState` with `/SMask`, the writer emits `cm` using `ExtDict.CTM` ([ContentWriter.Model.cs](src/PdfLexer/Writing/ContentWriter.Model.cs#L460-L476)), which is still in page space because `TransformInitial` ([IContentGroup.cs](src/PdfLexer/Content/Model/IContentGroup.cs#L169-L177)) only updates `CTM` and `Clipping`, not `ExtDict.CTM`. Drawing the form under a non-identity matrix shifts the mask; before, outer `ExtGState` was not re-emitted and stayed intact.

5. **[P1] Opening a PDF can silently omit pages (and permanently drop them on save).**
   - `CommonUtil.EnumeratePages` applies `MaxNestingDepth` (`128`) to indirect `/Pages` nodes and silently stops via `yield break` at the cutoff ([CommonUtil.cs](src/PdfLexer/CommonUtil.cs#L442), [PdfDocument.Context.cs](src/PdfLexer/PdfDocument.Context.cs#L128)).
   - An acyclic tree with a single leaf beyond the default limit returned zero pages in the working tree (and one in the index); `SaveTo()` / `Save()` rebuilds the page tree from `Pages`, so a successful open-and-save can permanently drop those pages.

6. **[P1] `FullyLoad()` / `RecursiveLoad` silently skips descendants past depth 64–128, leaving objects tied to the source PDF.**
   - `CommonUtil.RecursiveLoad` ([CommonUtil.cs](src/PdfLexer/CommonUtil.cs#L142-L217), [Extensions.cs](src/PdfLexer/Extensions.cs#L17)) counts `PdfLazyObject` wrappers (`curDepth + 1` at line 172) *and* their resolved container (`curDepth + 1` at lines 199 and 209), cutting the effective lazy nesting budget in half from 128 to **64**.
   - At `curDepth == maxDepth - 1`, `if (curDepth + 1 < maxDepth)` (lines 195 and 205) also skips pushing `PdfIndirectRef` children even though indirect refs reset `curDepth = 0` (line 158).
   - At the cutoff, `RecursiveLoad` silently `continue;`s. A PDF with 75 nested dictionaries opened in lazy mode and completed `FullyLoad()` without error, then threw after source disposal (`Attempted to parse lazy object from disposed source`) while returning `123` in the index—breaking the documented post-dispose guarantee of `FullyLoad()` / `RecursePage()`.

7. **[P2] Severe CPU and eager-loading regression in `CachedContentMutation.GetInheritedStateHash` on CIDFont / complex-font pages.**
   - `GetInheritedStateHash` ([CachedContentMutation.cs](src/PdfLexer/Content/Model/CachedContentMutation.cs#L288-L324)) calls `AddPdfObjectHash(ref hash, gs.FontObject)` ([CachedContentMutation.cs](src/PdfLexer/Content/Model/CachedContentMutation.cs#L437-L487)) on every `FormContent<T>` lookup. Unlike `PdfObjectEqual` (which short-circuits on `ReferenceEquals`), `AddPdfObjectHash` resolves `ir.GetObject()` and `obj.Resolve()` down to `depth = 6` and hashes every dictionary entry and array item.
   - Because `GfxState.FontObject` remains set after `ET`, pages with an active Type 0 / CIDFont (whose `/DescendantFonts` -> CIDFont -> `/W` glyph-width array often has 2,000–20,000 elements at depth 4) and many Form XObjects eagerly parse lazy font dictionaries and hash millions of elements per page even when `FontObject` is the same reference.

8. **[P2] `MaxFormDepth` limit leaves an unmatched `q` graphics-state save.**
   - `PageContentScanner.Advance()` emits a synthetic `q` before transitioning to `StartForm` ([PageContentScanner.cs](src/PdfLexer/Content/PageContentScanner.cs#L258-L263)). When `PushForm()` hits `MaxFormDepth` ([PageContentScanner.cs](src/PdfLexer/Content/PageContentScanner.cs#L467-L474)), it skips the form without emitting the matching `Q`.
   - A focused check produced `q q Q` for a page containing `q /Fm Do Q`. A later `Q` can restore the wrong state, leaving subsequent content under the wrong transform or clipping.

9. **[P2] One bad offset in an object stream (`/ObjStm`) now loses every object in that stream.**
   - `LoadObjectStream` and `GetOffsets` now throw `PdfLexerException` if `/First` exceeds decoded length or *any* header offset is `< 0` or past `maxContentLength` ([ParsingContext.cs](src/PdfLexer/ParsingContext.cs#L367-L452)).
   - `GetIndirectObject` catches that and returns `PdfNull.Value` for every object in the stream, whereas previously undamaged sibling entries still resolved. Truncated Flate data is common in damaged real-world files, so logging and skipping bad entries preserves undamaged objects.

10. **[P2] Number serialization silently loses precision and flushes tiny nonzero doubles to `0`.**
    - `PdfNumberFormatting` caps fixed-point output at 10 fractional digits (`15` when `|val| < 1e-6`), and `NumberSerializer` now uses it for `PdfDoubleNumber` during document save as well as content operands ([FloatingPointUtils.cs](src/PdfLexer/Content/FloatingPointUtils.cs#L196-L215), [NumberSerializer.cs](src/PdfLexer/Serializers/NumberSerializer.cs#L11-L54)).
    - `PdfOperator.Writedouble(0.123456789012345)` produced `0.123456789` in the working tree (preserving all digits in the index), and nonzero values `< 5e-16` become `0`—affecting both content operands and document values (such as Function `/Domain`/`/Range` or `/Decode` arrays).

11. **[P2] Renumbering `PdfOperatorType` breaks existing consumers and persisted values.**
    - `Unknown`, `NoOp`, `RawOp`, and `EOC` changed from `200–203` to `-1`, `-2`, `-3`, and `-4` ([PdfOperatorType.cs](src/PdfLexer/Operators/PdfOperatorType.cs#L16-L22), [PdfOperatorType.Generic.cs](src/PdfLexer/Operators/PdfOperatorType.Generic.cs#L93-L99)), and `breaking_changes.md` was not updated.
    - Public enum literals are compiled into caller IL, so separately built dependents keep comparing against old constants and persisted numeric values change meaning. Keep the public values stable and map scanner sentinels internally.

12. **[P3] Additional parsing, XRef, serialization, and resource-cleanup edge cases.**
    - **Malformed decimals now parse as `0` (and large decimals widen to `PdfDoubleNumber`)**: Values like `1.2.3`, `612.0.0`, or `-0.5-0.3` used to return the parsed prefix (`1.2`) in Release builds; they now return `0` plus `ctx.Error` (or throw under `ThrowOnErrors`), which can collapse a `MediaBox` with one malformed number to zero width ([DecimalParser.cs](src/PdfLexer/Parsers/DecimalParser.cs#L42-L54)). Values exceeding `decimal.MaxValue` now return `PdfDoubleNumber` (`DecimalParser : Parser<PdfNumber>`), so callers calling `Get<PdfDecimalNumber>(...)` instead of `Get<PdfNumber>(...)` will skip them.
    - **Cross-reference precedence and `/XRefStm` fallback**: Newer free (`f`) entries now delete older live generations of the same object number ([XRefParser.cs](src/PdfLexer/Parsers/Structure/XRefParser.cs#L52-L92))—spec-correct, but files with sloppy incremental updates may lose objects. `/XRefStm` is now read ([XRefParser.cs](src/PdfLexer/Parsers/Structure/XRefParser.cs#L218-L229)); its entries apply after the classic table in the same section (so `/XRefStm` overrides the table, whereas ISO 32000-1 §7.5.8.4 says the table wins), and a broken `/XRefStm` throws out to a full raw rescan (`BuildFromRawData`) instead of keeping the classic table. `startxref` now takes the last match in the final 1024 bytes instead of the first in the final 250, exposing the latest revision on small incremental updates.
    - **`PdfString` equality ignores `RawBytes`**: Odd-length or unpaired-surrogate `0xFE 0xFF` strings preserve `RawBytes` for `GetRawBytes()` and serialization, but `Equals` and `GetHashCode` ([PdfStrings.cs](src/PdfLexer/PdfStrings.cs#L59-L73)) still compare only `Value` (where invalid bytes collapsed to `'\uFFFD'`), making distinct binary strings like `<FEFF80>` and `<FEFF81>` compare `==`.
    - **Empty indirect object body on raw copy error**: Early returns in [ObjectStreamDataSource.cs](src/PdfLexer/IO/ObjectStreamDataSource.cs#L73-L86), [ObjectStreamFileDataSource.cs](src/PdfLexer/IO/ObjectStreamFileDataSource.cs#L57-L66), and [ReadingExtensions.cs](src/PdfLexer/Lexing/ReadingExtensions.cs#L99-L103) during `WritingContext.WriteExistingData` emit `N G obj\n\nendobj` instead of `null`.
    - **Missed `using` on `SimpleWordScanner` in `pdfctl`**: [ReadCmd.cs](src/PdfLexer.pdfctl/Inspect/ReadCmd.cs#L134) and [SearchCmd.cs](src/PdfLexer.pdfctl/Inspect/SearchCmd.cs#L52) instantiate `SimpleWordScanner` without `using var`, leaking pooled buffers/cache refcounts if an exception is thrown.

---

## Intended Behavior & Contract Changes That Alter Output

- **Scanner Lifetime Contract**:
  - `ContentStreamScanner`, `PageContentScanner`, `TextScanner`, `SimpleWordScanner`, and `ImageScanner` now implement `Dispose()`. Production callers that `break`, `return`, or throw before `Advance()` returns `false` must wrap scanners in `using var` to return `ArrayPool<byte>.Shared` buffers and decrement `StreamContentsCache` refcounts.
- **Redaction & Text Geometry (re-check any coordinate-based redaction rules)**:
  - Direct form scanning (`PageContentScanner(ctx, page, form)`) now applies `/Matrix` and `/BBox` clipping (previously skipped on initial state transition), changing positions passed to `Redactor` callbacks for text inside forms.
  - Glyph, image, and form bounding boxes now compute full 4-corner transformed rectangles (`GetTransformedBoundingBox`), fixing inverted boxes on rotated content; `TextScanner` updates the text matrix after `Tf` so the first glyph after `Td … Tf` gets a properly sized box.
  - An unbalanced `Q` with nothing to restore no longer resets `GfxState` to identity; `gs_Op` now reads/strips `/LW` rather than the typo `/LS`.
  - `GfxMatrix.GetRotation()` now uses `180 / Math.PI` instead of `180 * Math.PI`, changing `Rotation` and line grouping for non-axis-aligned text such as skewed OCR layers.
  - `TextContent` now applies the trailing glyph's advance across same-line segments and splits `TextContent<T>` at marked-content boundaries (`BMC`/`BDC`/`EMC`/`BX`/`EX`) inside `BT…ET` (producing separate `TextContent<T>` objects per tagged span rather than merging into the first group).
- **Writing & Serialization**:
  - `ContentWriter.RotateAt` and `ScaleAt` pivot math is fixed (callers that compensated for the old behavior will now be off); `LineWidth`, `LineCap`, `LineJoin`, and RGB/Gray/CMYK setters now update `writer.GfxState`.
  - Word spacing in `ContentWriter.Text` `TJ` arrays now uses `-1000 * ws / fs` instead of `+ws / fs`.
  - Numbers are written in fixed-point form without exponents (`NaN`, `Infinity`, and `-0.0` serialize as `0`), changing output bytes.
  - Empty `PdfName("")` serializes as `/`, not `/Empty`; non-ASCII / control bytes (`< 0x21` or `> 0x7E`) in names serialize as `#XX`; invalid `#XX` hex sequences in names preserve literal `#` when `ThrowOnErrors = false`.
  - Single-digit octal escapes like `\1a` in literal strings are now decoded per spec (`"\u0001a"` instead of `"1a"`); `NameTests` and `StringTests` were updated to match, so they no longer guard the old behavior.
  - Output trailers drop `/Type`, `/W`, and `/Index`, and `StreamingWriter.Complete` also drops `/Encrypt`.
- **Strictness, Limits, and Exceptions**:
  - Structural keywords require token boundaries (`endstreamendobj` now logs extra errors; `R` followed directly by a digit is no longer `IndirectRef`; unknown tokens at EOF no longer throw).
  - `MaxNestingDepth` (`128`) throws `PdfLexerException` in `NestedUtil`, `NestedParser`, and `CommonUtil.Recurse` (even when `ThrowOnErrors = false`), and silently truncates in `RecursiveLoad`, `EnumeratePages`, and `OutlineParser`.
  - `MaxFormDepth` (`25`) is now enforced during form flattening, skipping deeper forms.
  - Many new `ctx.Error` paths turn into exceptions under `ThrowOnErrors = true`.
  - `StreamBase` and `MemoryMappedDataSource` now throw `PdfLexerException` or `ArgumentOutOfRangeException` instead of `ApplicationException`.
  - Opening a 0-byte file now succeeds with an empty `Pages` list instead of throwing `ArgumentException` from `MemoryMappedFile.CreateFromFile`, and failed `PdfDocument.Open` calls now dispose underlying file/MMF handles.

---

## Verification & Working-Tree Hygiene

- Both library targets (`net8.0` and `net10.0`) and the full `PdfLexer.sln` build with 0 errors.
- The .NET 10 suite previously reported 549 passed, 3 skipped, and 4 PDF validation failures (all four failures reproduced against the Git index).
- The PDFium corpus comparison remains unverified. The parallel runner's default changed from `model-rebuild` to `rebuild` ([run-parallel.ps1](util/pdflexer.PdfiumRegressionTester/run-parallel.ps1#L21)).
- 8 files (`ObjectStreamDataSource.cs`, `ObjectStreamFileDataSource.cs`, `ArrayParser.cs`, `DictionaryParser.cs`, `NestedParser.cs`, `NestedUtil.cs`, `OutlineParser.cs`, `PdfLazyObjects.cs`) were converted from CRLF to LF, adding ~1,300 lines of whitespace-only diff.
