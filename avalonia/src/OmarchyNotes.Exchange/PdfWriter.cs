using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using HarfBuzzSharp;
using OmarchyNotes.Core;
using SkiaSharp;
using HBBuffer = HarfBuzzSharp.Buffer;
using HBFont = HarfBuzzSharp.Font;

namespace OmarchyNotes.Exchange;

/// <summary>In-process, embedded-glyph Unicode PDF. No browser, office suite or subprocess.</summary>
internal sealed class PdfWriter : IDisposable
{
    sealed class Face : IDisposable
    {
        public SKTypeface Typeface { get; }
        readonly Blob blob;
        readonly HarfBuzzSharp.Face face;
        public HBFont Font { get; }
        public Face(SKTypeface typeface)
        {
            Typeface = typeface;
            using var stream = typeface.OpenStream(out var index) ?? throw new InvalidDataException("PDF font has no embeddable stream.");
            using var data = SKData.Create(stream);
            // HarfBuzz must own an independent native copy after the Skia stream/data are disposed.
            blob = new Blob(data.Data, checked((int)data.Size), MemoryMode.Duplicate); blob.MakeImmutable();
            face = new HarfBuzzSharp.Face(blob, checked((uint)index)); Font = new HBFont(face); Font.SetFunctionsOpenType();
        }
        public void Dispose() { Font.Dispose(); face.Dispose(); blob.Dispose(); Typeface.Dispose(); }
    }
    sealed record Piece(Face Face, string Text, JsonObject Style, float Width, byte Level, int Start, int Length) { public bool Rtl => (Level & 1) != 0; }
    sealed record Line(List<Piece> Pieces, float Width, bool RightToLeft);
    sealed record StyledLine(Line Line, float Size);
    sealed record Image(string Path, float Width, float Height);
    sealed record Content(float Height, float Indent, Line? Text = null, float Size = 0, Image? Image = null, List<StyledLine>? Card = null, bool Quote = false, string? Marker = null);
    sealed record CellContent(Content Content, int Start, int Units);
    readonly Dictionary<string, Face> fonts = [];
    readonly Dictionary<(string Style, string Cluster), Face> matches = [];
    readonly SKDocument document;
    readonly SKPaint paint = new() { IsAntialias = true, Color = new SKColor(32, 32, 32) };
    readonly Func<JsonObject, string?>? imagePath;
    readonly Func<JsonObject, JsonObject?>? attachmentInfo;
    readonly float pageWidth, pageHeight;
    SKCanvas canvas = null!;
    float y;
    int pages;
    readonly int[] ordered = new int[17];
    const float Margin = 48;
    float Width => pageWidth - 2 * Margin;

    PdfWriter(string path, string title, string paper, Func<JsonObject, string?>? imagePath, Func<JsonObject, JsonObject?>? attachmentInfo)
    {
        (pageWidth, pageHeight) = paper.ToLowerInvariant() switch { "a4" => (595.28f, 841.89f), "letter" or "us-letter" => (612f, 792f), _ => throw new ArgumentException("PDF paper must be a4 or letter.", nameof(paper)) };
        this.imagePath = imagePath;
        this.attachmentInfo = attachmentInfo;
        document = SKDocument.CreatePdf(path, new SKDocumentPdfMetadata { Title = title, Creator = "Omarchy Notes C# / SkiaSharp + HarfBuzz", RasterDpi = 144, EncodingQuality = SKDocumentPdfMetadata.DefaultEncodingQuality }) ?? throw new IOException("Could not create PDF.");
        NewPage();
    }
    public static void Write(JsonObject source, string path, string title, string paper, Func<JsonObject, string?>? imagePath, Func<JsonObject, JsonObject?>? attachmentInfo = null)
    {
        OperationCancellation.Check(); OmarchyNotes.Core.RichDocument.Validate(source);
        using var pdf = new PdfWriter(path, title, paper, imagePath, attachmentInfo);
        foreach (var block in DocumentExchange.Objects(source["blocks"])) pdf.Block(block);
        pdf.EndPage(); pdf.document.Close();
    }
    void NewPage() { OperationCancellation.Check(); if (++pages > 10000) throw new InvalidDataException("PDF exceeds 10,000 pages."); canvas = document.BeginPage(pageWidth, pageHeight); canvas.Clear(SKColors.White); y = Margin; }
    void EndPage()
    {
        OperationCancellation.Check();
        var style = new JsonObject(); var page = Shape(pages.ToString(CultureInfo.InvariantCulture), style, 9);
        DrawPieces(page, Margin, pageHeight - 24, 9); document.EndPage();
    }
    void Ensure(float height) { if (y + height > pageHeight - Margin) { EndPage(); NewPage(); } }
    Face Font(string text, JsonObject style)
    {
        OperationCancellation.Check();
        var marks = DocumentExchange.ObjectsMarks(style).ToHashSet();
        var bold = marks.Contains("bold"); var italic = marks.Contains("italic");
        var matchKey = ($"{bold}:{italic}:{marks.Contains("code")}", text);
        if (matches.TryGetValue(matchKey, out var match)) return match;
        if (text.Length > 512) throw new InvalidDataException("A PDF grapheme cluster exceeds 512 UTF-16 units.");
        if (matches.Count >= 8192) matches.Clear();
        var fontStyle = new SKFontStyle(bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal, italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        SKTypeface? selected = null;
        var bundled = Path.Combine(AppContext.BaseDirectory, "Fonts", bold ? "NotoSerif-Bold.ttf" : "NotoSans-Regular.ttf");
        if (marks.Contains("code")) selected = SKTypeface.FromFamilyName("monospace", fontStyle);
        if (selected is null && File.Exists(bundled)) selected = SKTypeface.FromFile(bundled);
        selected ??= SKTypeface.FromFamilyName(marks.Contains("code") ? "monospace" : "Noto Sans", fontStyle);
        using (var font = new SKFont(selected))
        {
            var glyphs = new ushort[font.CountGlyphs(text)]; font.GetGlyphs(text, glyphs);
            if (glyphs.Any(g => g == 0))
            {
                var codepoint = text.EnumerateRunes().FirstOrDefault(r => r.Value > 127).Value;
                var fallback = SKFontManager.Default.MatchCharacter(null, fontStyle, null, codepoint);
                if (fallback is not null) { if (!fonts.Values.Any(f => ReferenceEquals(f.Typeface, selected))) selected.Dispose(); selected = fallback; }
            }
        }
        var key = selected.FamilyName + ":" + selected.FontStyle.Weight + ":" + selected.FontStyle.Width + ":" + selected.FontStyle.Slant;
        if (fonts.TryGetValue(key, out var cached)) { if (!ReferenceEquals(selected, cached.Typeface)) selected.Dispose(); matches[matchKey] = cached; return cached; }
        if (fonts.Count >= 128) { selected.Dispose(); throw new InvalidDataException("PDF exceeds 128 distinct font faces."); }
        var created = new Face(selected); fonts.Add(key, created); matches[matchKey] = created; return created;
    }
    List<Piece> Shape(string text, JsonObject style, float size, PdfBidi? paragraph = null, int textOffset = 0)
    {
        paragraph ??= new PdfBidi(text);
        var result = new List<Piece>(); var current = new StringBuilder(); Face? selected = null; byte level = 0; var runStart = 0; var runLength = 0;
        void Flush()
        {
            if (current.Length == 0 || selected is null) return;
            var value = current.ToString(); using var buffer = new HBBuffer(); buffer.AddUtf16(value); buffer.GuessSegmentProperties(); buffer.Direction = (level & 1) != 0 ? Direction.RightToLeft : Direction.LeftToRight;
            selected.Font.SetScale((int)Math.Round(size * 64), (int)Math.Round(size * 64)); selected.Font.Shape(buffer);
            if (buffer.GlyphInfos.Any(g => g.Codepoint == 0) && value.EnumerateRunes().Any(r => !Rune.IsWhiteSpace(r) && r.Value is not 0x200d and not 0xfe0f)) throw new InvalidDataException("A PDF font cannot represent some text. Install appropriate Noto CJK/emoji/script fonts; the existing output is preserved.");
            var width = buffer.GlyphPositions.Sum(p => p.XAdvance / 64f); result.Add(new Piece(selected, value, style, width, level, runStart, runLength)); current.Clear(); runLength = 0;
        }
        var elements = StringInfo.GetTextElementEnumerator(text);
        while (elements.MoveNext())
        {
            OperationCancellation.Check();
            var element = elements.GetTextElement(); var face = Font(element, style);
            var offset = textOffset + elements.ElementIndex; var nextLevel = paragraph.LevelAt(offset);
            if (selected is not null && (face != selected || nextLevel != level)) Flush();
            if (current.Length == 0) runStart = paragraph.ScalarAt(offset);
            selected = face; level = nextLevel; runLength += element.EnumerateRunes().Count(); current.Append(element);
        }
        Flush(); return result;
    }
    List<Line> Layout(IEnumerable<JsonObject> spans, float width, float size)
    {
        var source = spans.Select(span => (Style: span, Text: span["text"] is not null ? DocumentExchange.S(span, "text") : DocumentExchange.S(span, "alt", DocumentExchange.S(span, "name", span["image"] is not null ? "[Image]" : "[Attached file]")))).ToArray();
        var text = string.Concat(source.Select(s => s.Text));
        var lines = new List<Line>(); var paragraphStart = 0;
        // Resolve each hard paragraph across all styles before measuring/wrapping.
        // Thus an LTR label followed by several RTL words is one bidi paragraph.
        foreach (System.Text.RegularExpressions.Match separator in System.Text.RegularExpressions.Regex.Matches(text + "\n", @"\r\n|\r|\n"))
        {
            OperationCancellation.Check();
            var end = Math.Min(separator.Index, text.Length);
            if (end < paragraphStart) continue;
            var paragraph = new PdfBidi(text[paragraphStart..end]);
            var pieces = new List<Piece>(); float used = 0;
            void Flush()
            {
                var order = paragraph.VisualOrder(pieces.Select(p => (p.Start, p.Length)).ToArray());
                lines.Add(new Line(order.Select(i => pieces[i]).ToList(), used, paragraph.RightToLeft));
                pieces = []; used = 0;
            }
            var spanStart = 0;
            foreach (var span in source)
            {
                var from = Math.Max(spanStart, paragraphStart); var to = Math.Min(spanStart + span.Text.Length, end);
                if (from < to)
                {
                    var fragment = text[from..to];
                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(fragment, @"\s+|[^\s]+"))
                    {
                        OperationCancellation.Check();
                        var token = match.Value; var offset = from - paragraphStart + match.Index;
                        var shaped = Shape(token, span.Style, size, paragraph, offset); var measured = shaped.Sum(p => p.Width);
                        if (used + measured > width && pieces.Count != 0) Flush();
                        if (measured <= width) { pieces.AddRange(shaped); used += measured; }
                        else
                        {
                            var elements = StringInfo.GetTextElementEnumerator(token);
                            while (elements.MoveNext())
                            {
                                OperationCancellation.Check();
                                var part = Shape(elements.GetTextElement(), span.Style, size, paragraph, offset + elements.ElementIndex);
                                var advance = part.Sum(p => p.Width); if (used + advance > width && pieces.Count != 0) Flush();
                                pieces.AddRange(part); used += advance;
                            }
                        }
                    }
                }
                spanStart += span.Text.Length;
            }
            if (pieces.Count != 0 || lines.Count == 0 || end == paragraphStart) Flush();
            paragraphStart = separator.Index + separator.Length;
        }
        return lines;
    }
    void DrawPieces(IEnumerable<Piece> pieces, float x, float baseline, float size)
    {
        foreach (var piece in pieces)
        {
            OperationCancellation.Check();
            using var buffer = new HBBuffer(); buffer.AddUtf16(piece.Text); buffer.GuessSegmentProperties(); buffer.Direction = piece.Rtl ? Direction.RightToLeft : Direction.LeftToRight;
            piece.Face.Font.SetScale((int)Math.Round(size * 64), (int)Math.Round(size * 64)); piece.Face.Font.Shape(buffer);
            var infos = buffer.GlyphInfos; var positions = buffer.GlyphPositions; using var font = new SKFont(piece.Face.Typeface, size); using var builder = new SKTextBlobBuilder();
            if (DocumentExchange.ObjectsMarks(piece.Style).Contains("italic") && piece.Face.Typeface.FontStyle.Slant == SKFontStyleSlant.Upright) font.SkewX = -.2f;
            var utf8 = Encoding.UTF8.GetBytes(piece.Text);
            var byteOffsets = new uint[piece.Text.Length + 1]; var utf16Offset = 0; uint byteOffset = 0;
            foreach (var rune in piece.Text.EnumerateRunes())
            {
                for (var unit = 0; unit < rune.Utf16SequenceLength; unit++) byteOffsets[utf16Offset++] = byteOffset;
                byteOffset += (uint)rune.Utf8SequenceLength;
            }
            byteOffsets[^1] = byteOffset;
            // HarfBuzz's AddUtf16 clusters index UTF-16 units; SkPDF text-run
            // clusters index UTF-8 bytes. Keep the exact glyphs/positions while
            // supplying original source text for ligature and script mappings.
            var run = builder.AllocatePositionedTextRun(font, infos.Length, utf8.Length); run.SetText(utf8);
            var glyphs = run.Glyphs; var offsets = run.Positions; var clusters = run.Clusters; float advance = 0;
            for (var i = 0; i < infos.Length; i++) { if ((i & 255) == 0) OperationCancellation.Check(); glyphs[i] = (ushort)infos[i].Codepoint; clusters[i] = byteOffsets[checked((int)infos[i].Cluster)]; offsets[i] = new SKPoint(advance + positions[i].XOffset / 64f, -positions[i].YOffset / 64f); advance += positions[i].XAdvance / 64f; }
            var marks = DocumentExchange.ObjectsMarks(piece.Style).ToHashSet();
            if (marks.Contains("highlight")) { paint.Color = new SKColor(255, 238, 153); canvas.DrawRect(x, baseline - size, piece.Width, size * 1.3f, paint); }
            paint.Color = new SKColor(32, 32, 32); using var blob = builder.Build(); canvas.DrawText(blob, x, baseline, paint);
            paint.StrokeWidth = Math.Max(.6f, size / 16);
            if (marks.Contains("underline")) canvas.DrawLine(x, baseline + 2, x + piece.Width, baseline + 2, paint);
            if (marks.Contains("strikethrough")) canvas.DrawLine(x, baseline - size * .3f, x + piece.Width, baseline - size * .3f, paint);
            x += piece.Width;
        }
    }
    List<Content> ContentOf(JsonObject block, float width, int[] counters, float bodySize = 11.5f)
    {
        OperationCancellation.Check();
        var kind = DocumentExchange.S(block, "type");
        if (kind == "table") throw new InvalidDataException("Nested tables cannot be exported yet. Move the inner table outside its cell.");
        if (kind != "list") Array.Clear(counters);
        var size = kind == "heading" ? DocumentExchange.N(block, "level", 1) switch { 1 => bodySize * 2, 2 => bodySize * 1.56f, _ => bodySize * 1.3f } : bodySize;
        var indent = kind == "list" ? Math.Min(120, DocumentExchange.N(block, "indent") * 14) + 16 : kind == "quote" ? 14 : 0;
        var available = width - indent;
        if (available < 30) throw new InvalidDataException("This table or list is too narrow to print. Reduce its columns or indentation.");
        var result = new List<Content>(); var text = new List<JsonObject>();
        void TextLines(IEnumerable<JsonObject> spans)
        {
            if (kind == "heading") spans = spans.Select(span =>
            {
                var copy = (JsonObject)span.DeepClone(); var marks = new JsonArray(DocumentExchange.ObjectsMarks(span).Where(m => m != "bold").Append("bold").Select(m => (JsonNode)JsonValue.Create(m)!).ToArray()); copy["marks"] = marks; return copy;
            });
            foreach (var line in Layout(spans, available, size)) result.Add(new Content(size * 1.55f, indent, line, size, Quote: kind == "quote"));
        }
        void Flush() { if (text.Count > 0) { TextLines(text); text.Clear(); } }
        foreach (var span in DocumentExchange.Objects(block["spans"]))
        {
            OperationCancellation.Check();
            if (span["text"] is not null) { text.Add(span); continue; }
            Flush();
            if (span["image"] is not null && imagePath is not null)
            {
                var path = imagePath(span) ?? throw new InvalidDataException("An image is unavailable for PDF export.");
                using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("Image could not be decoded for PDF.");
                if (codec.Info.Width > 16384 || codec.Info.Height > 16384 || (long)codec.Info.Width * codec.Info.Height > 64_000_000) throw new InvalidDataException("PDF image exceeds the decoded pixel limit.");
                var scale = Math.Min(1f, Math.Min(available / codec.Info.Width, 240f / codec.Info.Height));
                var image = new Image(path, codec.Info.Width * scale, codec.Info.Height * scale);
                result.Add(new Content(image.Height + 8, indent, Image: image, Quote: kind == "quote"));
                var alt = DocumentExchange.S(span, "alt");
                if (alt.Length > 0) TextLines([new JsonObject { ["text"] = alt }]);
            }
            else if (span["attachment"] is not null && attachmentInfo?.Invoke(span) is { } metadata)
            {
                var lines = new List<StyledLine>();
                lines.AddRange(Layout([new JsonObject { ["text"] = DocumentExchange.S(metadata, "name", "Attached file"), ["marks"] = new JsonArray("bold") }], available - 12, 10).Select(line => new StyledLine(line, 10)));
                var description = $"Attached file · {DocumentExchange.S(metadata, "mime")} · {metadata["size"]} bytes · contents not included";
                lines.AddRange(Layout([new JsonObject { ["text"] = description }], available - 12, 8).Select(line => new StyledLine(line, 8)));
                result.Add(new Content(lines.Sum(line => line.Size * 1.55f) + 12, indent, Card: lines, Quote: kind == "quote"));
            }
            else TextLines([new JsonObject { ["text"] = DocumentExchange.S(span, "alt", DocumentExchange.S(span, "name", span["image"] is not null ? "[Image]" : "[Attached file]")) }]);
        }
        Flush();
        if (result.Count == 0) TextLines([new JsonObject { ["text"] = "" }]);
        if (kind == "list")
        {
            var level = Math.Clamp(DocumentExchange.N(block, "indent"), 0, 16); Array.Clear(counters, level + 1, 16 - level);
            var marker = DocumentExchange.S(block, "list") switch { "ordered" => $"{++counters[level]}.", "check" => DocumentExchange.B(block, "checked") ? "[x]" : "[ ]", _ => "•" };
            result[0] = result[0] with { Marker = marker, Size = result[0].Size == 0 ? size : result[0].Size };
        }
        result.Add(new Content(size * .45f, 0)); return result;
    }
    void DrawContent(Content item, float left, float top, float width)
    {
        OperationCancellation.Check();
        var x = left + item.Indent; var available = width - item.Indent;
        if (item.Quote) { paint.Color = new SKColor(170, 132, 65); canvas.DrawRect(x - 12, top, 2, item.Height, paint); }
        if (item.Marker is not null) DrawPieces(Shape(item.Marker, new JsonObject(), item.Size), x - 16, top + item.Size, item.Size);
        if (item.Text is { } line) DrawPieces(line.Pieces, line.RightToLeft ? left + width - line.Width : x, top + item.Size, item.Size);
        if (item.Image is { } image)
        {
            using var codec = SKCodec.Create(image.Path) ?? throw new InvalidDataException("Image could not be decoded for PDF.");
            if (codec.Info.Width > 16384 || codec.Info.Height > 16384 || (long)codec.Info.Width * codec.Info.Height > 64_000_000) throw new InvalidDataException("PDF image exceeds the decoded pixel limit.");
            using var bitmap = SKBitmap.Decode(codec) ?? throw new InvalidDataException("Image could not be decoded for PDF.");
            canvas.DrawBitmap(bitmap, new SKRect(x, top, x + image.Width, top + image.Height));
        }
        if (item.Card is { } card)
        {
            paint.Color = new SKColor(245, 245, 245); canvas.DrawRect(x, top, available, item.Height, paint);
            paint.Color = new SKColor(155, 155, 155); paint.Style = SKPaintStyle.Stroke; paint.StrokeWidth = .5f; canvas.DrawRect(x, top, available, item.Height, paint); paint.Style = SKPaintStyle.Fill;
            var baseline = top + 6;
            foreach (var row in card) { DrawPieces(row.Line.Pieces, row.Line.RightToLeft ? x + available - 6 - row.Line.Width : x + 6, baseline + row.Size, row.Size); baseline += row.Size * 1.55f; }
        }
    }
    void Block(JsonObject block)
    {
        if (DocumentExchange.S(block, "type") == "table") { Array.Clear(ordered); Table(block); return; }
        foreach (var item in ContentOf(block, Width, ordered))
        {
            if (item.Text is not null || item.Image is not null || item.Card is not null) { Ensure(item.Height); DrawContent(item, Margin, y, Width); }
            // A trailing paragraph gap may overflow without creating an empty page.
            y += item.Height;
        }
    }
    void Table(JsonObject table)
    {
        var rows = DocumentExchange.N(table, "rows"); var columns = DocumentExchange.N(table, "columns");
        if (columns > 8) throw new InvalidDataException("PDF tables support up to eight columns. Split this table before exporting.");
        var columnWidth = Width / columns; const float unit = 14.4f;
        var rowUnits = Enumerable.Repeat(2, rows).ToArray();
        var cells = DocumentExchange.Objects(table["cells"]).Select(cell =>
        {
            OperationCancellation.Check();
            var contents = new List<CellContent>(); var used = 1; var counters = new int[17];
            foreach (var block in DocumentExchange.Objects(cell["blocks"]))
            {
                foreach (var item in ContentOf(block, columnWidth * DocumentExchange.N(cell, "colSpan", 1) - 12, counters, 9))
                {
                    var units = Math.Max(1, (int)Math.Ceiling(item.Height / unit)); contents.Add(new CellContent(item, used, units)); used = checked(used + units);
                }
            }
            return (Row: DocumentExchange.N(cell, "row"), Col: DocumentExchange.N(cell, "col"), Rows: DocumentExchange.N(cell, "rowSpan", 1), Cols: DocumentExchange.N(cell, "colSpan", 1), Contents: contents, Units: used + 1);
        }).ToArray();
        foreach (var cell in cells.OrderBy(c => c.Rows))
        {
            var allocated = rowUnits.Skip(cell.Row).Take(cell.Rows).Sum(); if (allocated < cell.Units) rowUnits[cell.Row + cell.Rows - 1] += cell.Units - allocated;
        }
        var starts = new int[rows + 1]; for (var r = 0; r < rows; r++) starts[r + 1] = checked(starts[r] + rowUnits[r]);
        void DrawBand(int offset, int end, float at)
        {
            foreach (var cell in cells)
            {
                var top = starts[cell.Row]; var bottom = starts[cell.Row + cell.Rows]; var from = Math.Max(offset, top); var to = Math.Min(end, bottom); if (from >= to) continue;
                var left = Margin + cell.Col * columnWidth; var right = left + cell.Cols * columnWidth; var fragment = new SKRect(left, at + (from - offset) * unit, right, at + (to - offset) * unit);
                if (cell.Row == 0) { paint.Color = new SKColor(245, 245, 245); paint.Style = SKPaintStyle.Fill; canvas.DrawRect(fragment, paint); }
                paint.Color = new SKColor(155, 155, 155); paint.Style = SKPaintStyle.Stroke; paint.StrokeWidth = .5f; canvas.DrawRect(fragment, paint); paint.Style = SKPaintStyle.Fill;
                canvas.Save(); canvas.ClipRect(fragment);
                foreach (var item in cell.Contents)
                {
                    var first = top + item.Start;
                    if (first >= offset && first + item.Units <= end) DrawContent(item.Content, left + 6, at + (first - offset) * unit, right - left - 12);
                }
                canvas.Restore();
            }
        }
        var offset = 0;
        while (offset < starts[^1])
        {
            OperationCancellation.Check(); Ensure(unit);
            var repeatedHeader = false;
            if (offset >= starts[1] && y <= Margin + .1f && cells.Where(c => c.Row == 0).All(c => c.Rows == 1))
            {
                var headerHeight = starts[1] * unit;
                if (headerHeight >= (pageHeight - Margin * 2) / 2) throw new InvalidDataException("The table header is too tall to repeat. Shorten its first row.");
                DrawBand(0, starts[1], y); y += headerHeight; repeatedHeader = true;
            }
            var capacity = Math.Max(1, (int)Math.Floor((pageHeight - Margin - y) / unit)); var end = Math.Min(offset + capacity, starts[^1]);
            // Every content item occupies whole shared units. Move a page cut
            // before any image/card/text line it would otherwise slice in half.
            var changed = true;
            while (changed && end > offset)
            {
                changed = false;
                foreach (var cell in cells) foreach (var item in cell.Contents)
                {
                    var first = starts[cell.Row] + item.Start; var last = first + item.Units;
                    if (first < end && last > end) { end = Math.Max(offset, first); changed = true; }
                }
            }
            if (end == offset)
            {
                if (repeatedHeader || y <= Margin + .1f) throw new InvalidDataException("An image, attachment or connected table content is taller than a PDF page. Split this cell before exporting.");
                EndPage(); NewPage(); continue;
            }
            DrawBand(offset, end, y);
            y += (end - offset) * unit; offset = end;
            if (offset < starts[^1]) { EndPage(); NewPage(); }
        }
        y += 8;
    }
    public void Dispose() { paint.Dispose(); document.Dispose(); foreach (var face in fonts.Values) face.Dispose(); }
}
