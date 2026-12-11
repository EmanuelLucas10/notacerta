using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NotaCerta.Core;
using QRCoder;

namespace NotaCerta;

/// <summary>Conversões entre arquivos de imagem, bitmaps do WPF e a <see cref="ImagemCinza"/> do núcleo.</summary>
public static class Imagens
{
    /// <summary>Abre uma imagem respeitando a orientação EXIF do celular. Pode rodar fora da thread da interface.</summary>
    public static BitmapSource Abrir(string caminho)
    {
        using var fs = File.OpenRead(caminho);
        var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnLoad);
        BitmapSource quadro = decoder.Frames[0];

        var orientacao = 1;
        try
        {
            if (quadro.Metadata is BitmapMetadata md && md.GetQuery("/app1/ifd/{ushort=274}") is ushort o) orientacao = o;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException) { }

        Transform? t = orientacao switch
        {
            3 => new RotateTransform(180),
            6 => new RotateTransform(90),
            8 => new RotateTransform(270),
            _ => null,
        };
        if (t is not null) quadro = new TransformedBitmap(quadro, t);
        quadro.Freeze();
        return quadro;
    }

    public static ImagemCinza ParaCinza(BitmapSource bmp)
    {
        var bgra = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return ImagemCinza.DeBgra(pixels, bgra.PixelWidth, bgra.PixelHeight, stride);
    }

    public static BitmapSource ParaBitmap(ImagemCinza img)
    {
        var bmp = BitmapSource.Create(img.Largura, img.Altura, 96, 96, PixelFormats.Gray8, null, img.Pixels, img.Largura);
        bmp.Freeze();
        return bmp;
    }

    /// <summary>Grava como JPEG sobre fundo branco (o OCR lê mal imagens com transparência).</summary>
    public static void SalvarJpegFundoBranco(BitmapSource origem, string caminho, int maiorLado = 3000)
    {
        var escala = Math.Min(1.0, maiorLado / (double)Math.Max(origem.PixelWidth, origem.PixelHeight));
        // Sem DrawingVisual: isto roda em threads de fundo, onde o WPF não desenha.
        BitmapSource fonte = escala < 1 ? new TransformedBitmap(origem, new ScaleTransform(escala, escala)) : origem;
        var bgra = new FormatConvertedBitmap(fonte, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);
        var rgb = new byte[w * 3 * h];
        for (int i = 0, j = 0; i < px.Length; i += 4, j += 3)
        {
            var a = px[i + 3] / 255.0;
            rgb[j] = (byte)(px[i] * a + 255 * (1 - a));
            rgb[j + 1] = (byte)(px[i + 1] * a + 255 * (1 - a));
            rgb[j + 2] = (byte)(px[i + 2] * a + 255 * (1 - a));
        }
        var final = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, rgb, w * 3);
        var enc = new JpegBitmapEncoder { QualityLevel = 92 };
        enc.Frames.Add(BitmapFrame.Create(final));
        using var fs = File.Create(caminho);
        enc.Save(fs);
    }

    /// <summary>Reduz para caber em <paramref name="maiorLado"/> e compõe sobre branco (sem transparência).</summary>
    static BitmapSource FundoBranco(BitmapSource origem, int maiorLado)
    {
        var escala = Math.Min(1.0, maiorLado / (double)Math.Max(origem.PixelWidth, origem.PixelHeight));
        BitmapSource fonte = escala < 1 ? new TransformedBitmap(origem, new ScaleTransform(escala, escala)) : origem;
        var bgra = new FormatConvertedBitmap(fonte, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);
        var rgb = new byte[w * 3 * h];
        for (int i = 0, j = 0; i < px.Length; i += 4, j += 3)
        {
            var a = px[i + 3] / 255.0;
            rgb[j] = (byte)(px[i] * a + 255 * (1 - a));
            rgb[j + 1] = (byte)(px[i + 1] * a + 255 * (1 - a));
            rgb[j + 2] = (byte)(px[i + 2] * a + 255 * (1 - a));
        }
        var final = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, rgb, w * 3);
        final.Freeze();
        return final;
    }

    /// <summary>Codifica em PNG e em JPEG e fica com o menor (PNG ganha em desenhos e prints; JPEG em fotos).</summary>
    static byte[] Compacto(BitmapSource bmp)
    {
        static byte[] Codificar(BitmapEncoder enc, BitmapSource b)
        {
            enc.Frames.Add(BitmapFrame.Create(b));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }
        var png = Codificar(new PngBitmapEncoder(), bmp);
        var jpg = Codificar(new JpegBitmapEncoder { QualityLevel = 90 }, bmp);
        // O PNG fica com o texto e os traços nítidos; só troca se o JPEG for bem menor.
        return jpg.Length * 1.5 < png.Length ? jpg : png;
    }

    /// <summary>Imagem de questão: até 1600 px, fundo branco, no formato menor.</summary>
    public static byte[] PrepararImagemQuestao(BitmapSource origem) => Compacto(FundoBranco(origem, 1600));

    /// <summary>Cabeçalho anexado: corta as bordas brancas e limita a 2400 px de largura.</summary>
    public static byte[] PrepararCabecalho(BitmapSource origem)
    {
        var branco = FundoBranco(origem, 2400);
        return Compacto(CortarBordasBrancas(branco));
    }

    static BitmapSource CortarBordasBrancas(BitmapSource bgr24)
    {
        int w = bgr24.PixelWidth, h = bgr24.PixelHeight, stride = w * 3;
        var px = new byte[stride * h];
        bgr24.CopyPixels(px, stride, 0);
        bool Escuro(int x, int y)
        {
            var i = y * stride + x * 3;
            return px[i] < 235 || px[i + 1] < 235 || px[i + 2] < 235;
        }
        int topo = 0, base_ = h - 1, esq = 0, dir = w - 1;
        while (topo < base_ && !Enumerable.Range(0, w).Any(x => Escuro(x, topo))) topo++;
        while (base_ > topo && !Enumerable.Range(0, w).Any(x => Escuro(x, base_))) base_--;
        while (esq < dir && !Enumerable.Range(topo, base_ - topo + 1).Any(y => Escuro(esq, y))) esq++;
        while (dir > esq && !Enumerable.Range(topo, base_ - topo + 1).Any(y => Escuro(dir, y))) dir--;
        if (dir - esq < 10 || base_ - topo < 10) return bgr24; // imagem em branco: deixa como está
        const int folga = 4;
        var area = new Int32Rect(Math.Max(0, esq - folga), Math.Max(0, topo - folga),
            Math.Min(w, dir + folga + 1) - Math.Max(0, esq - folga), Math.Min(h, base_ + folga + 1) - Math.Max(0, topo - folga));
        var cortada = new CroppedBitmap(bgr24, area);
        cortada.Freeze();
        return cortada;
    }

    /// <summary>Abre uma imagem ou a primeira página de um PDF (renderizada com 2400 px de largura).</summary>
    public static async Task<BitmapSource> AbrirImagemOuPdfAsync(string caminho)
    {
        if (!Path.GetExtension(caminho).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
            return Abrir(caminho);
        return (await PaginasPdfAsync(caminho, 1))[0];
    }

    /// <summary>Renderiza as primeiras <paramref name="maxPaginas"/> páginas de um PDF.</summary>
    public static async Task<List<BitmapSource>> PaginasPdfAsync(string caminho, int maxPaginas, uint largura = 2400)
    {
        var arquivo = await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(caminho));
        var pdf = await Windows.Data.Pdf.PdfDocument.LoadFromFileAsync(arquivo);
        if (pdf.PageCount == 0) throw new InvalidDataException("O PDF não tem páginas.");
        var paginas = new List<BitmapSource>();
        for (uint i = 0; i < Math.Min(pdf.PageCount, (uint)maxPaginas); i++)
        {
            using var pagina = pdf.GetPage(i);
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await pagina.RenderToStreamAsync(stream, new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = largura });
            // Copia para a memória antes de decodificar: lido direto do fluxo do WinRT, o WPF às vezes
            // devolve uma imagem de 1×1 vazia.
            using var ms = new MemoryStream();
            stream.Seek(0);
            await System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream).CopyToAsync(ms);
            ms.Position = 0;
            var quadro = BitmapDecoder.Create(ms, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            // Cópia simples dos pixels: o quadro decodificado às vezes não pode ser congelado (perfil de cor do PNG).
            var bgra = new FormatConvertedBitmap(quadro, PixelFormats.Bgra32, null, 0);
            int w = bgra.PixelWidth, h = bgra.PixelHeight;
            var px = new byte[w * 4 * h];
            bgra.CopyPixels(px, w * 4, 0);
            var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
            bmp.Freeze();            paginas.Add(bmp);
        }
        return paginas;
    }

    /// <summary>
    /// Páginas de qualquer arquivo de prova como imagens, para recortar o cabeçalho: imagens e fotos como
    /// estão; PDF renderizado; Word/LibreOffice convertidos para PDF (pelo Word ou LibreOffice instalado);
    /// texto puro desenhado numa página. Roda na thread da interface (o desenho do texto precisa dela).
    /// </summary>
    public static async Task<List<BitmapSource>> PaginasDoArquivoAsync(string caminho, int maxPaginas)
    {
        var ext = Path.GetExtension(caminho).ToLowerInvariant();
        if (NotaCerta.Core.Importacao.ExtratorTexto.EhImagem(caminho)) return [Abrir(caminho)];
        if (ext == ".pdf") return await PaginasPdfAsync(caminho, maxPaginas);
        if (ext is ".docx" or ".doc" or ".odt" or ".rtf")
        {
            var pdf = await ConversorDocumento.ParaPdfAsync(caminho)
                ?? throw new NotSupportedException(
                    "Para mostrar as páginas de um arquivo do Word é preciso ter o Microsoft Word ou o LibreOffice instalado. " +
                    "Outra saída: no Word, use “Salvar como PDF” e importe o PDF.");
            try { return await PaginasPdfAsync(pdf, maxPaginas); }
            finally { try { Directory.Delete(Path.GetDirectoryName(pdf)!, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }
        return [TextoComoPagina(File.ReadAllText(caminho))];
    }

    /// <summary>Desenha um texto simples numa página A4 branca (para arquivos .txt/.md).</summary>
    static BitmapSource TextoComoPagina(string texto)
    {
        const double largura = 1240, altura = 1754, margem = 100; // A4 a 150 dpi
        var linhas = texto.Replace("\r", "").Split('\n').Take(70);
        var ft = new FormattedText(string.Join("\n", linhas), System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight, new Typeface("Segoe UI"), 22, Brushes.Black, 1.0)
        {
            MaxTextWidth = largura - 2 * margem,
            MaxTextHeight = altura - 2 * margem,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, largura, altura));
            dc.DrawText(ft, new Point(margem, margem));
        }
        var rtb = new RenderTargetBitmap((int)largura, (int)altura, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>
    /// Imagem copiada (print, imagem de site, arquivo copiado no Explorer) ou null. A transparência é descartada:
    /// vários programas colocam no clipboard imagens com alfa zerado, que ficariam invisíveis.
    /// </summary>
    public static BitmapSource? DaAreaDeTransferencia()
    {
        if (Clipboard.ContainsFileDropList())
        {
            var arquivo = Clipboard.GetFileDropList().Cast<string>()
                .FirstOrDefault(f => NotaCerta.Core.Importacao.ExtratorTexto.EhImagem(f));
            if (arquivo is not null) return Abrir(arquivo);
        }
        if (Clipboard.GetData("PNG") is MemoryStream png)
        {
            var quadro = BitmapFrame.Create(png, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            quadro.Freeze();
            return quadro;
        }
        if (!Clipboard.ContainsImage()) return null;
        var img = Clipboard.GetImage();
        if (img is null) return null;
        var opaca = new FormatConvertedBitmap(img, PixelFormats.Bgr24, null, 0);
        opaca.Freeze();
        return opaca;
    }

    /// <summary>Normaliza a logo: PNG com no máximo 600 px no maior lado, preservando a transparência.</summary>
    public static byte[] PrepararLogo(string caminho)
    {
        var bmp = Abrir(caminho);
        var escala = Math.Min(1.0, 600.0 / Math.Max(bmp.PixelWidth, bmp.PixelHeight));
        BitmapSource final = escala < 1 ? new TransformedBitmap(bmp, new ScaleTransform(escala, escala)) : bmp;
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(final));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    public static BitmapImage DeBytes(byte[] bytes)
    {
        var img = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    public static BitmapImage Qr(string texto) =>
        DeBytes(PngByteQRCodeHelper.GetQRCode(texto, QRCodeGenerator.ECCLevel.M, 10));

    public const double PixelsPorPontoQuadro = 2.2;

    /// <summary>Recorte endireitado do quadro de respostas (guardado no lugar da foto inteira, que é grande).</summary>
    public static ImagemCinza RecortarQuadro(ImagemCinza foto, LeituraFolha leitura) =>
        LeitorFolha.Retificar(foto, leitura.LayoutParaImagem,
            new Retangulo(0, 0, LayoutGabarito.Largura, leitura.Layout.Altura), PixelsPorPontoQuadro);

    /// <summary>Desenha sobre o quadro endireitado: verde = correta, vermelho = marcada errada, laranja = anulada.</summary>
    public static BitmapSource QuadroAnotado(ImagemCinza quadro, LeituraFolha leitura, IReadOnlyList<int>? gabarito)
    {
        const double k = PixelsPorPontoQuadro;
        var layout = leitura.Layout;
        var fundo = ParaBitmap(quadro);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawImage(fundo, new Rect(0, 0, fundo.PixelWidth, fundo.PixelHeight));
            var verde = new Pen(new SolidColorBrush(Color.FromRgb(0x1E, 0xA0, 0x46)), 2.4);
            var vermelho = new Pen(new SolidColorBrush(Color.FromRgb(0xD9, 0x2D, 0x20)), 2.4);
            var laranja = new Pen(new SolidColorBrush(Color.FromRgb(0xE8, 0x8A, 0x00)), 2.4);
            var r = (LayoutGabarito.RaioBolha + 2) * k;

            for (int q = 0; q < leitura.Marcacoes.Count; q++)
            {
                var m = leitura.Marcacoes[q];
                var linha = q;
                Point P(int a) => new(layout.Bolhas[linha, a].X * k, layout.Bolhas[linha, a].Y * k);
                if (m.Situacao == SituacaoMarcacao.Multipla)
                {
                    for (int a = 0; a < m.Preenchimento.Length; a++)
                        if (m.Preenchimento[a] >= LeitorFolha.LimiarMarcada) dc.DrawEllipse(null, laranja, P(a), r, r);
                    continue;
                }
                if (gabarito is not null && q < gabarito.Count)
                {
                    dc.DrawEllipse(null, verde, P(gabarito[q]), r, r);
                    if (m.Alternativa is int a && a != gabarito[q]) dc.DrawEllipse(null, vermelho, P(a), r, r);
                }
            }
        }
        var rt = new RenderTargetBitmap(fundo.PixelWidth, fundo.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        rt.Render(visual);
        rt.Freeze();
        return rt;
    }
}