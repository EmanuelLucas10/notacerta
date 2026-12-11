using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NotaCerta.Core;
using NotaCerta.Core.Importacao;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using Xunit.Abstractions;

namespace NotaCerta.Tests;

public class NomesTestes
{
    [Theory]
    [InlineData("leticia Ferreira Rocha", "Letícia Ferreira Rocha")]
    [InlineData("LUIZ HENRIQUE ARAUJO", "Luiz Henrique Araújo")]
    [InlineData("Pedro Henrigue Melo", "Pedro Henrique Melo")]       // uma letra trocada
    [InlineData("Júlia Vitória Eatista", "Júlia Vitória Batista")]
    [InlineData("Ana Clara De Souza", "Ana Clara de Souza")]          // partícula em minúscula
    [InlineData("joao pedro", "João Pedro")]
    [InlineData("Kauany Yzabelly", "Kauany Yzabelly")]                // fora do dicionário: fica como lido
    public void Corrige_nome_lido(string lido, string esperado) =>
        Assert.Equal(esperado, NomesAlunos.Corrigir(NomesAlunos.Limpar(lido)).Texto);

    [Fact]
    public void Limpa_sujeira_do_ocr()
    {
        Assert.Equal("Ana Clara de Souza", NomesAlunos.Limpar("Nome: Ana Clara de. Souza,"));
        Assert.Equal("Maria Silva", NomesAlunos.Limpar("Maria 7 Silva ."));
        Assert.Equal("Maria e Silva", NomesAlunos.Limpar("Maria e Silva"));
    }

    [Fact]
    public void Le_lista_em_varios_formatos()
    {
        var lista = NomesAlunos.LerLista("""
            Nome;Matrícula
            Maria Eduarda Santos;2024001
            2024002; João Pedro Oliveira
            2024003	Ana Clara de Souza
            1. Beatriz Nascimento
            02) Caio César Albuquerque
            Emanuel Lucas 2024006
            Pedro Henrique Melo
            Pedro Henrique Melo
            """);
        Assert.Equal(
            [
                new Aluno("Maria Eduarda Santos", "2024001"), new Aluno("João Pedro Oliveira", "2024002"),
                new Aluno("Ana Clara de Souza", "2024003"), new Aluno("Beatriz Nascimento"),
                new Aluno("Caio César Albuquerque"), new Aluno("Emanuel Lucas", "2024006"), new Aluno("Pedro Henrique Melo"),
            ], lista);
    }

    static readonly List<Aluno> Turma =
    [
        new("Maria Eduarda Santos", "1001"), new("Maria Eduarda Silva", "1002"), new("João Pedro Oliveira", "1003"),
        new("Pedro Henrique Melo"), new("Pedro Henrique Lima"), new("Letícia Ferreira Rocha"), new("Ítalo Gonçalves"),
    ];

    static IReadOnlyList<LeituraOcrNome> Lido(string texto, double conf = 0.9) => [new LeituraOcrNome(texto, conf, "limpa")];

    [Fact]
    public void Matricula_identifica_o_aluno_antes_do_ocr()
    {
        var n = NomesAlunos.Escolher(Lido("garrancho ilegível", 0.3), "001002", Turma)!;   // zeros à esquerda não importam
        Assert.Equal("Maria Eduarda Silva", n.Nome);
        Assert.Equal(OrigemNome.Matricula, n.Origem);
        Assert.True(n.Seguro);
        Assert.Equal("Maria Eduarda Silva", NomesAlunos.Escolher(null, "1002", Turma)!.Nome);   // nem precisa de OCR
    }

    [Theory]
    [InlineData("leticia ferreira rocha", "Letícia Ferreira Rocha", true)]
    [InlineData("Italo Gonçalvas", "Ítalo Gonçalves", true)]
    [InlineData("Joao Oliveira", "João Pedro Oliveira", true)]               // escreveu só parte do nome
    [InlineData("JOAO P OLIVEIRA", "João Pedro Oliveira", true)]             // abreviou
    [InlineData("Pedro Henrique Meid", "Pedro Henrique Melo", false)]        // Melo ou Lima? sugere, mas pede conferência
    [InlineData("Maria Eduarda Santos", "Maria Eduarda Santos", true)]
    public void Casa_com_a_lista_da_turma(string lido, string esperado, bool seguro)
    {
        var n = NomesAlunos.Escolher(Lido(lido), null, Turma)!;
        Assert.Equal(esperado, n.Nome);
        Assert.Equal(OrigemNome.Lista, n.Origem);
        Assert.Equal(seguro, n.Seguro);
    }

    [Fact]
    public void Nome_fora_da_lista_fica_com_o_texto_lido()
    {
        var n = NomesAlunos.Escolher(Lido("Rafaela Brandão", 0.95), null, Turma)!;
        Assert.Equal("Rafaela Brandão", n.Nome);
        Assert.Equal(OrigemNome.Ocr, n.Origem);
    }

    [Fact]
    public void Escolhe_a_melhor_entre_as_versoes_da_imagem()
    {
        IReadOnlyList<LeituraOcrNome> leituras =
        [
            new("Ana Clava de. Sauza", 0.91, "limpa"),
            new("Ana Clara de Souza", 0.90, "realcada"),
            new("Ana Clara de Souza", 0.88, "original"),
        ];
        var n = NomesAlunos.Escolher(leituras, null, [])!;
        Assert.Equal("Ana Clara de Souza", n.Nome);
    }

    [Fact]
    public void Linha_em_branco_nao_tem_escrita()
    {
        var img = new ImagemCinza(800, 160);
        Array.Fill(img.Pixels, (byte)235);
        for (int y = 100; y < 104; y++) for (int x = 0; x < 800; x++) img[x, y] = 20;   // linha impressa
        Assert.False(NomesAlunos.TemEscrita(img));
        for (int y = 60; y < 100; y++) for (int x = 100; x < 104; x++) img[x, y] = 40;   // um traço de letra
        for (int y = 60; y < 100; y++) for (int x = 140; x < 144; x++) img[x, y] = 40;
        Assert.True(NomesAlunos.TemEscrita(img));
    }
}

/// <summary>
/// Ponta a ponta: escreve um nome "à mão" (fontes manuscritas) na linha do nome da folha, simula a
/// foto, lê a folha, recorta a linha e passa pelo Indra OCR. Só roda com o Indra disponível
/// (NOTACERTA_INDRA apontando para o indra-ocr.exe, ou o Indra instalado pelo app).
/// </summary>
public class NomesOcrTestes(ITestOutputHelper saida)
{
    static readonly (string Nome, string Fonte)[] Casos =
    [
        ("Maria Eduarda Santos", "Ink Free"), ("MARIA EDUARDA SANTOS", "Lucida Handwriting"),
        ("João Pedro Oliveira", "Segoe Print"), ("Ana Clara de Souza", "Segoe Script"),
        ("Luiz Henrique Araújo", "Lucida Handwriting"), ("Gabriel Conceição Lima", "Comic Sans MS"),
        ("Ítalo Gonçalves", "Segoe Print"), ("Letícia Ferreira Rocha", "Mistral"),
        ("Emanuel Lucas", "Ink Free"), ("Beatriz Nascimento", "Segoe Print"),
        ("PEDRO HENRIQUE MELO", "Freestyle Script"), ("Júlia Vitória Batista", "Lucida Handwriting"),
        ("Caio César Albuquerque", "Ink Free"), ("Rafaela Brandão Pimentel", "Segoe Script"),
    ];

    [Theory]
    [InlineData(0)]        // foto boa (folha inteira com ~1900 px de largura)
    [InlineData(1600)]     // quadro da câmera ao vivo (maior lado com 1600 px); abaixo disso nem o QR é lido
    public async Task Le_o_nome_escrito_na_folha(int maiorLado)
    {
        if (!LeitorNomes.Disponivel) { saida.WriteLine("Indra OCR indisponível: teste pulado."); return; }
        saida.WriteLine("Indra usado: " + MotorIndra.Localizar());

        var turma = Casos.Select(c => new Aluno(NomesAlunos.Capitalizar(c.Nome))).Concat(
            [new Aluno("Maria Eduarda Silva"), new Aluno("Pedro Henrique Lima"), new Aluno("Ana Clara de Sousa Lopes")]).ToList();
        var dados = GeradorVersoesTestes.Exemplo(10, versoes: 1, alternativas: 5);
        var versao = GeradorVersoes.Gerar(dados, "segredo", new Random(5)).Single();
        var png = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 200 }).First();

        await using var leitor = new LeitorNomes();
        int exatosSemLista = 0, exatosComLista = 0, segurosErrados = 0;
        long erros = 0, letras = 0;
        var rnd = new Random(11);
        foreach (var (nome, fonte) in Casos)
        {
            var pagina = Imagens.DePng(png);
            var limpa = LeitorFolha.Ler(pagina);
            Escrever(pagina, limpa, nome, fonte, tinta: (byte)(rnd.NextDouble() < 0.5 ? 60 : 25), rnd);
            var foto = Imagens.SimularFoto(pagina, rnd.Next(-6, 7), 0.05, rnd);
            if (maiorLado > 0) foto = foto.Reduzir(maiorLado);
            else if (exatosSemLista + exatosComLista < 6) Imagens.SalvarJpeg(foto, Path.Combine(PdfTestes.PastaSaida, $"foto-nome-{fonte.Replace(' ', '-')}.jpg"));
            var leitura = LeitorFolha.Ler(foto);
            var recorte = LeitorFolha.Retificar(foto, leitura.LayoutParaImagem, leitura.Layout.AreaEscritaNome, 5);
            Assert.True(NomesAlunos.TemEscrita(recorte));

            var lidas = await leitor.LerAsync(recorte, TimeSpan.FromMinutes(5), CancellationToken.None);
            Assert.NotNull(lidas);
            var esperado = NomesAlunos.Capitalizar(nome);
            var semLista = NomesAlunos.Escolher(lidas, null, [])!;
            var comLista = NomesAlunos.Escolher(lidas, null, turma)!;
            exatosSemLista += semLista.Nome == esperado ? 1 : 0;
            exatosComLista += comLista.Nome == esperado ? 1 : 0;
            if (comLista.Seguro && comLista.Nome != esperado) segurosErrados++;
            erros += NomesAlunos.Distancia(NomesAlunos.Chave(semLista.Nome), NomesAlunos.Chave(esperado));
            letras += esperado.Length;
            saida.WriteLine($"{fonte,-18} {esperado,-26} | OCR: {string.Join(" / ", lidas!.Select(l => $"{l.Texto} ({l.Confianca:0.00})"))}");
            saida.WriteLine($"{"",-18} {"",-26} | sem lista: {semLista.Nome}{(semLista.Seguro ? "" : " (?)")} · com lista: {comLista.Nome}{(comLista.Seguro ? "" : " (?)")}");
        }
        saida.WriteLine($"[{(maiorLado == 0 ? "foto" : maiorLado + " px")}] Sem lista: {exatosSemLista}/{Casos.Length} exatos, {100.0 * erros / letras:0.0}% de letras erradas. Com lista: {exatosComLista}/{Casos.Length}.");

        Assert.Equal(Casos.Length, exatosComLista);       // com a lista da turma, todos certos
        Assert.Equal(0, segurosErrados);                  // e nada marcado como seguro estando errado
        Assert.True(exatosSemLista >= Casos.Length * 0.75, $"sem lista: só {exatosSemLista} exatos");
        Assert.True(erros <= letras * 0.03);

        // Linha em branco: nada é lido.
        var branca = LeitorFolha.Ler(Imagens.DePng(png));
        var recorteBranco = LeitorFolha.Retificar(Imagens.DePng(png), branca.LayoutParaImagem, branca.Layout.AreaEscritaNome, 5);
        Assert.False(NomesAlunos.TemEscrita(recorteBranco));
    }

    /// <summary>Desenha o nome com uma fonte manuscrita sobre a linha do nome, como caneta.</summary>
    static void Escrever(ImagemCinza pagina, LeituraFolha leitura, string nome, string fonte, byte tinta, Random rnd)
    {
        const double pxPorPonto = 6;
        var area = leitura.Layout.AreaEscritaNome;
        int w = (int)(area.Largura * pxPorPonto), h = (int)(area.Altura * pxPorPonto);
        var tamanho = (13 + rnd.NextDouble() * 4) * pxPorPonto;    // 13 a 17 pt
        var xInicio = (4 + rnd.NextDouble() * 40) * pxPorPonto;
        var linhaBase = (leitura.Layout.LinhaNome - area.Y - 0.8) * pxPorPonto;
        var inclinacao = (rnd.NextDouble() - 0.5) * 3;

        byte[] alfa = Sta(() =>
        {
            var tf = new Typeface(new FontFamily(fonte), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
            var ft = new FormattedText(nome, System.Globalization.CultureInfo.GetCultureInfo("pt-BR"), FlowDirection.LeftToRight,
                tf, tamanho, Brushes.Black, 1.0);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                dc.PushTransform(new RotateTransform(inclinacao, xInicio, linhaBase));
                dc.DrawText(ft, new Point(xInicio, linhaBase - ft.Baseline));
                dc.Pop();
            }
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(visual);
            var cinza = new FormatConvertedBitmap(rtb, PixelFormats.Gray8, null, 0);
            var px = new byte[w * h];
            cinza.CopyPixels(px, w, 0);
            return px;
        });

        // Cola na página: cada pixel da página na área do nome recebe a tinta correspondente.
        var h0 = leitura.LayoutParaImagem;
        var cantos = new[] { new Ponto(area.X, area.Y), new Ponto(area.X + area.Largura, area.Y + area.Altura) }.Select(h0.Aplicar).ToArray();
        int x0 = (int)Math.Min(cantos[0].X, cantos[1].X) - 2, x1 = (int)Math.Max(cantos[0].X, cantos[1].X) + 2;
        int y0 = (int)Math.Min(cantos[0].Y, cantos[1].Y) - 2, y1 = (int)Math.Max(cantos[0].Y, cantos[1].Y) + 2;
        // página limpa e sem perspectiva: escala e deslocamento bastam para inverter
        var escala = h0.Escala(area.Centro);
        for (int y = Math.Max(0, y0); y < Math.Min(pagina.Altura, y1); y++)
            for (int x = Math.Max(0, x0); x < Math.Min(pagina.Largura, x1); x++)
            {
                double sx = (x - cantos[0].X) / escala * pxPorPonto, sy = (y - cantos[0].Y) / escala * pxPorPonto;
                if (sx < 0 || sy < 0 || sx >= w - 1 || sy >= h - 1) continue;
                var v = alfa[(int)sy * w + (int)sx];            // 255 = papel, 0 = tinta cheia
                if (v > 245) continue;
                var cor = tinta + (255 - tinta) * v / 255.0;
                pagina[x, y] = (byte)Math.Min(pagina[x, y], cor);
            }
    }

    static T Sta<T>(Func<T> f)
    {
        T resultado = default!;
        Exception? erro = null;
        var t = new Thread(() => { try { resultado = f(); } catch (Exception ex) { erro = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (erro is not null) throw erro;
        return resultado;
    }
}
