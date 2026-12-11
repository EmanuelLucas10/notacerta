using ZXing;
using ZXing.Common;

namespace NotaCerta.Core;

/// <summary>QR encontrado numa imagem, com os centros dos três padrões localizadores (em pixels).</summary>
public sealed record QrLido(string Texto, Ponto InferiorEsquerdo, Ponto SuperiorEsquerdo, Ponto SuperiorDireito);

public static class LeitorQr
{
    /// <summary>Procura um QR Code numa imagem em pixels BGRA (32 bits) e devolve o texto, ou null.</summary>
    public static string? Ler(byte[] pixelsBgra, int largura, int altura) =>
        Decodificar(new RGBLuminanceSource(pixelsBgra, largura, altura, RGBLuminanceSource.BitmapFormat.BGRA32))?.Text;

    /// <summary>
    /// Procura o QR na imagem inteira e, se falhar, em versões reduzidas (fotos grandes às vezes
    /// confundem o detector). As coordenadas voltam na escala da imagem original.
    /// </summary>
    public static QrLido? Localizar(ImagemCinza imagem)
    {
        foreach (var maiorLado in new[] { 0, 1800, 1200 })
        {
            var img = maiorLado == 0 ? imagem : imagem.Reduzir(maiorLado);
            if (maiorLado != 0 && img == imagem) continue;
            var fonte = new RGBLuminanceSource(img.Pixels, img.Largura, img.Altura, RGBLuminanceSource.BitmapFormat.Gray8);
            var r = Decodificar(fonte);
            if (r?.ResultPoints is not { Length: >= 3 }) continue;

            var k = imagem.Largura / (double)img.Largura;
            Ponto P(ResultPoint p) => new(p.X * k, p.Y * k);
            return new QrLido(r.Text, P(r.ResultPoints[0]), P(r.ResultPoints[1]), P(r.ResultPoints[2]));
        }
        return null;
    }

    static Result? Decodificar(LuminanceSource fonte)
    {
        var leitor = new BarcodeReaderGeneric
        {
            AutoRotate = false, // o QR é lido em qualquer rotação; girar a imagem bagunçaria as coordenadas
            Options = new DecodingOptions
            {
                PossibleFormats = [BarcodeFormat.QR_CODE],
                TryHarder = true,
            },
        };
        return leitor.Decode(fonte);
    }
}
