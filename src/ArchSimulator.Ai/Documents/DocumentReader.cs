using System.IO.Compression;
using System.Text;
using ArchSimulator.Core.Abstractions;
using DocumentFormat.OpenXml.Packaging;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ArchSimulator.Ai.Documents;

public static class DocumentReader
{
    public const int MaxBytes = 20 * 1024 * 1024;
    private const int MaxText = 60_000,
        MaxPages = 300;
    private const long MaxExpanded = 200L * 1024 * 1024;

    public static DocumentText Read(string fileName, byte[] content)
    {
        if (content.Length > MaxBytes)
            throw new UserFacingException("El documento supera los 20 MB.");
        var warnings = new List<string>();
        string text;
        try
        {
            text = Path.GetExtension(fileName).ToLowerInvariant() switch
            {
                ".docx" => Docx(content, warnings),
                ".pdf" => Pdf(content, warnings),
                ".md" or ".markdown" or ".txt" => Plain(content, warnings),
                _ => throw new UserFacingException("Formato no admitido. Usa DOCX, PDF, Markdown o TXT."),
            };
        }
        catch (Exception e) when (e is not UserFacingException and not OutOfMemoryException)
        {
            throw new UserFacingException("No se puede leer el documento. Puede estar dañado o protegido con contraseña.", e);
        }
        text = text.Replace("\0", "").Trim();
        if (text.Length == 0)
            throw new UserFacingException("El documento no contiene texto. Si es un escaneado o solo tiene imágenes, pásalo antes por OCR.");
        if (text.Length > MaxText)
        {
            warnings.Add($"Solo se analizarán los primeros {MaxText:N0} caracteres de {text.Length:N0}.");
            text = text[..MaxText];
        }
        return new(Path.GetFileName(fileName), text, warnings);
    }

    private static string Plain(byte[] c, List<string> warnings)
    {
        using var r = new StreamReader(new MemoryStream(c), new UTF8Encoding(false), true);
        var t = r.ReadToEnd();
        if (t.Contains("!["))
            warnings.Add("Las imágenes no se interpretan.");
        return t;
    }

    private static string Docx(byte[] c, List<string> warnings)
    {
        using (var zip = new ZipArchive(new MemoryStream(c), ZipArchiveMode.Read))
            if (zip.Entries.Sum(e => e.Length) > MaxExpanded)
                throw new UserFacingException("El documento descomprimido es demasiado grande.");
        using var stream = new MemoryStream(c);
        using var d = WordprocessingDocument.Open(stream, false, new OpenSettings { MaxCharactersInPart = 20_000_000 });
        var body = d.MainDocumentPart?.Document?.Body;
        if (body is null)
            return "";
        if (d.MainDocumentPart!.ImageParts.Any())
            warnings.Add("El documento contiene imágenes que no se interpretan. Describe en texto los diagramas importantes.");
        var s = new StringBuilder();
        foreach (var e in body.ChildElements)
        {
            if (e is W.Table t)
                foreach (var row in t.Elements<W.TableRow>())
                    s.AppendLine(
                        string.Join(" | ", row.Elements<W.TableCell>().Select(x => string.Join(" ", x.Descendants<W.Paragraph>().Select(p => p.InnerText))))
                    );
            else
                foreach (var p in e is W.Paragraph own ? [own] : e.Descendants<W.Paragraph>())
                    s.AppendLine(
                        string.Concat(
                            p.Descendants()
                                .Select(x =>
                                    x switch
                                    {
                                        W.Text v => v.Text,
                                        W.TabChar => "\t",
                                        W.Break => "\n",
                                        _ => "",
                                    }
                                )
                        )
                    );
        }
        return s.ToString();
    }

    private static string Pdf(byte[] c, List<string> warnings)
    {
        using var d = PdfDocument.Open(c);
        if (d.NumberOfPages > MaxPages)
            warnings.Add($"Solo se leen las primeras {MaxPages} páginas.");
        var s = new StringBuilder();
        var images = false;
        var blank = 0;
        for (var i = 1; i <= Math.Min(d.NumberOfPages, MaxPages) && s.Length <= MaxText; i++)
        {
            var page = d.GetPage(i);
            var t = ContentOrderTextExtractor.GetText(page);
            images |= page.NumberOfImages > 0;
            if (string.IsNullOrWhiteSpace(t))
                blank++;
            s.AppendLine(t);
        }
        if (images)
            warnings.Add("El documento contiene imágenes que no se interpretan. Describe en texto los diagramas importantes.");
        if (blank > 0)
            warnings.Add($"{blank} páginas no tienen texto extraíble.");
        return s.ToString();
    }
}
