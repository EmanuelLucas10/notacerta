using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace NotaCerta.Core.Importacao;

/// <summary>Lê o texto de arquivos com texto digital (sem OCR): DOCX, ODT, TXT/MD e PDFs não escaneados.</summary>
public static class ExtratorTexto
{
    public static readonly string[] ExtensoesTexto = [".docx", ".odt", ".txt", ".md", ".pdf"];
    public static readonly string[] ExtensoesImagem = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff", ".gif", ".webp"];

    public static bool EhImagem(string caminho) => ExtensoesImagem.Contains(Path.GetExtension(caminho).ToLowerInvariant());

    /// <summary>
    /// Devolve o texto do arquivo, ou null se for um PDF escaneado (sem camada de texto) ou uma imagem,
    /// casos em que é preciso OCR.
    /// </summary>
    public static string? Extrair(string caminho)
    {
        var ext = Path.GetExtension(caminho).ToLowerInvariant();
        return ext switch
        {
            ".docx" => Docx(caminho),
            ".odt" => Odt(caminho),
            ".txt" or ".md" => File.ReadAllText(caminho),
            ".pdf" => Pdf(caminho),
            ".doc" => throw new NotSupportedException("Arquivos .doc (Word 97–2003) não são suportados. Abra no Word e salve como .docx."),
            _ when EhImagem(caminho) => null,
            _ => throw new NotSupportedException($"Formato {ext} não suportado. Use PDF, DOCX, ODT, TXT ou imagem."),
        };
    }

    /// <summary>Texto de um PDF, ou null se a maioria das páginas não tiver texto (PDF escaneado).</summary>
    static string? Pdf(string caminho)
    {
        using var pdf = PdfDocument.Open(caminho);
        var sb = new StringBuilder();
        int paginasComTexto = 0, total = 0;
        foreach (var pagina in pdf.GetPages())
        {
            total++;
            var texto = ContentOrderTextExtractor.GetText(pagina);
            if (texto.Count(char.IsLetterOrDigit) >= 30) paginasComTexto++;
            sb.AppendLine(texto);
        }
        return total > 0 && paginasComTexto >= Math.Ceiling(total / 2.0) ? sb.ToString() : null;
    }

    /// <summary>
    /// Texto de um DOCX. Listas numeradas automáticas do Word não têm o número no texto, então
    /// reconstruímos o rótulo ("1.", "a)") a partir da definição de numeração.
    /// </summary>
    static string Docx(string caminho)
    {
        using var doc = WordprocessingDocument.Open(caminho, false);
        var corpo = doc.MainDocumentPart?.Document?.Body;
        if (corpo is null) return "";
        var numeracao = doc.MainDocumentPart!.NumberingDefinitionsPart?.Numbering;
        var contadores = new Dictionary<(int Num, int Nivel), int>();
        var sb = new StringBuilder();

        foreach (var p in corpo.Descendants<Paragraph>())
        {
            var texto = string.Concat(p.Descendants().Select(e => e switch
            {
                Text t => t.Text,
                TabChar => " ",
                Break => "\n",
                _ => "",
            }));

            var numPr = p.ParagraphProperties?.NumberingProperties;
            var numId = numPr?.NumberingId?.Val?.Value;
            if (numId is int id && id > 0 && !string.IsNullOrWhiteSpace(texto))
            {
                var nivel = numPr!.NumberingLevelReference?.Val?.Value ?? 0;
                foreach (var k in contadores.Keys.Where(k => k.Num == id && k.Nivel > nivel).ToList())
                    contadores.Remove(k);
                var n = contadores[(id, nivel)] = contadores.GetValueOrDefault((id, nivel)) + 1;
                texto = Rotulo(numeracao, id, nivel, n) + " " + texto;
            }
            sb.AppendLine(texto);
        }
        return sb.ToString();
    }

    static string Rotulo(Numbering? numeracao, int numId, int nivel, int n)
    {
        var formato = "decimal";
        var instancia = numeracao?.Elements<NumberingInstance>().FirstOrDefault(i => i.NumberID?.Value == numId);
        var abstratoId = instancia?.AbstractNumId?.Val?.Value;
        var abstrato = numeracao?.Elements<AbstractNum>().FirstOrDefault(a => a.AbstractNumberId?.Value == abstratoId);
        var lvl = abstrato?.Elements<Level>().FirstOrDefault(l => l.LevelIndex?.Value == nivel);
        if (lvl?.NumberingFormat?.Val?.InnerText is { } f) formato = f;
        else if (nivel > 0) formato = "lowerLetter";

        return formato switch
        {
            "lowerLetter" => $"{(char)('a' + (n - 1) % 26)})",
            "upperLetter" => $"{(char)('A' + (n - 1) % 26)})",
            "bullet" => "•",
            _ => $"{n}.",
        };
    }

    /// <summary>Texto de um ODT (LibreOffice), lendo os parágrafos do content.xml.</summary>
    static string Odt(string caminho)
    {
        using var zip = ZipFile.OpenRead(caminho);
        var entrada = zip.GetEntry("content.xml") ?? throw new InvalidDataException("ODT sem content.xml.");
        using var s = entrada.Open();
        var xml = XDocument.Load(s);
        XNamespace text = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        var sb = new StringBuilder();
        foreach (var p in xml.Descendants().Where(e => e.Name == text + "p" || e.Name == text + "h"))
        {
            if (p.Ancestors().Any(a => a.Name == text + "p" || a.Name == text + "h")) continue;
            sb.AppendLine(string.Concat(p.DescendantNodes().OfType<XText>().Select(t => t.Value)));
        }
        return sb.ToString();
    }
}
