using System.IO;
using System.Text;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace NotaCerta;

/// <summary>OCR embutido do Windows: usado quando o Indra OCR não está instalado.</summary>
public static class OcrWindows
{
    public static bool Disponivel => CriarMotor() is not null;

    static OcrEngine? CriarMotor()
    {
        foreach (var idioma in new[] { "pt-BR", "pt-PT", "pt" })
        {
            var lang = new Language(idioma);
            if (OcrEngine.IsLanguageSupported(lang)) return OcrEngine.TryCreateFromLanguage(lang);
        }
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public static async Task<string> ReconhecerImagemAsync(string caminho)
    {
        var motor = CriarMotor() ?? throw new InvalidOperationException(
            "O OCR do Windows não está disponível. Instale o pacote de idioma Português em Configurações > Hora e idioma.");
        var arquivo = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(caminho));
        using var stream = await arquivo.OpenAsync(FileAccessMode.Read);
        return await ReconhecerStreamAsync(motor, stream);
    }

    /// <summary>Renderiza cada página do PDF e passa pelo OCR.</summary>
    public static async Task<string> ReconhecerPdfAsync(string caminho)
    {
        var motor = CriarMotor() ?? throw new InvalidOperationException("O OCR do Windows não está disponível.");
        var arquivo = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(caminho));
        var pdf = await PdfDocument.LoadFromFileAsync(arquivo);
        var sb = new StringBuilder();
        for (uint i = 0; i < pdf.PageCount; i++)
        {
            using var pagina = pdf.GetPage(i);
            using var stream = new InMemoryRandomAccessStream();
            await pagina.RenderToStreamAsync(stream, new PdfPageRenderOptions { DestinationWidth = 2000 });
            sb.AppendLine(await ReconhecerStreamAsync(motor, stream));
        }
        return sb.ToString();
    }

    static async Task<string> ReconhecerStreamAsync(OcrEngine motor, IRandomAccessStream stream)
    {
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var maior = Math.Max(decoder.OrientedPixelWidth, decoder.OrientedPixelHeight);
        var escala = Math.Min(1.0, OcrEngine.MaxImageDimension / (double)maior);
        var transformacao = new BitmapTransform
        {
            ScaledWidth = (uint)(decoder.PixelWidth * escala),
            ScaledHeight = (uint)(decoder.PixelHeight * escala),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        using var bmp = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
            transformacao, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
        var resultado = await motor.RecognizeAsync(bmp);
        return string.Join("\n", resultado.Lines.Select(l => l.Text));
    }
}
