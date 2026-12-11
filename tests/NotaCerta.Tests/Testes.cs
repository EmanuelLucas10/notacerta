using System.IO;
using System.Net.Http;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NotaCerta.Core;
using NotaCerta.Core.Importacao;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace NotaCerta.Tests;

public class GabaritoCryptoTestes
{
    static readonly InfoLayout Layout7 = new(7, 5, 0);

    [Fact]
    public void Codifica_e_decodifica_com_a_senha_certa()
    {
        int[] gabarito = [3, 0, 2, 4, 1, 1, 0];
        var codigo = GabaritoCrypto.Codificar("1A2B3C4D", Layout7, gabarito, "minha senha");

        Assert.True(codigo.All(char.IsAsciiDigit), codigo);    // só algarismos: modo numérico do QR
        Assert.Equal(("1A2B3C4D", Layout7), GabaritoCrypto.LerCabecalho(codigo));
        var g = GabaritoCrypto.Decodificar(codigo, "minha senha");
        Assert.Equal("1A2B3C4D", g.IdProva);
        Assert.Equal(Layout7, g.Layout);
        Assert.Equal(gabarito, g.Respostas);
        Assert.Equal("DACEBBA", g.Letras);
    }

    [Fact]
    public void Rejeita_senha_errada()
    {
        var codigo = GabaritoCrypto.Codificar("1A2B3C4D", new(3, 4, 0), [1, 2, 3], "certa");
        var ex = Assert.Throws<GabaritoInvalidoException>(() => GabaritoCrypto.Decodificar(codigo, "errada"));
        Assert.Contains("Senha incorreta", ex.Message);
    }

    static byte[] Bytes(string codigo) => System.Numerics.BigInteger.Parse(codigo).ToByteArray(isUnsigned: true, isBigEndian: true);
    static string Codigo(byte[] bytes) => new System.Numerics.BigInteger(bytes, isUnsigned: true, isBigEndian: true).ToString();

    [Fact]
    public void Rejeita_id_layout_ou_cifra_alterados()
    {
        var codigo = GabaritoCrypto.Codificar("1A2B3C4D", new(3, 5, 6), [1, 2, 3], "s");
        var original = Bytes(codigo);
        // byte 1–4 = ID, 6 = alternativas/dígitos, 7–14 = etiqueta, depois as respostas
        foreach (var (posicao, novo) in new[] { (1, (byte)0xFF), (6, (byte)0x54), (8, (byte)(original[8] ^ 1)), (original.Length - 1, (byte)(original[^1] ^ 1)) })
        {
            var b = (byte[])original.Clone();
            b[posicao] = novo;
            Assert.Throws<GabaritoInvalidoException>(() => GabaritoCrypto.Decodificar(Codigo(b), "s"));
        }
        Assert.Equal([1, 2, 3], GabaritoCrypto.Decodificar(codigo, "s").Respostas);
    }

    [Fact]
    public void Codigo_nao_revela_as_respostas()
    {
        // Mesmo gabarito (tudo A) em duas versões: os códigos e as respostas cifradas diferem,
        // e nenhuma delas é o empacotamento às claras (zeros).
        int[] gabarito = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        var a = Bytes(GabaritoCrypto.Codificar("1A2B3C4D", new(10, 5, 0), gabarito, "s"));
        var b = Bytes(GabaritoCrypto.Codificar("1A2B3C4E", new(10, 5, 0), gabarito, "s"));
        Assert.NotEqual(a[15..], b[15..]);
        Assert.Contains(a[15..], x => x != 0);
        Assert.Contains(b[15..], x => x != 0);
    }

    [Fact]
    public void Ainda_le_provas_impressas_no_formato_antigo()
    {
        var antigo = GabaritoCrypto.CodificarFormatoAntigo("1A2B3C4D", new(4, 5, 2), [4, 0, 2, 1], "s");
        Assert.StartsWith("NC3:", antigo);
        var g = GabaritoCrypto.Decodificar(antigo, "s");
        Assert.Equal(ModeloQuadro.Classico, g.Layout.Modelo);
        Assert.Equal("EACB", g.Letras);
        Assert.Throws<GabaritoInvalidoException>(() => GabaritoCrypto.Decodificar(antigo, "errada"));
    }

    /// <summary>O QR ficou bem mais simples: menos módulos, cada um maior no mesmo tamanho impresso.</summary>
    [Theory]
    [InlineData(10, 5, 0, 29)]
    [InlineData(20, 5, 0, 29)]
    [InlineData(20, 5, 8, 29)]
    [InlineData(50, 5, 0, 33)]
    [InlineData(90, 5, 0, 37)]
    public void Qr_do_gabarito_tem_poucos_modulos(int questoes, int alternativas, int digitos, int maxModulos)
    {
        var rnd = new Random(questoes);
        var respostas = Enumerable.Range(0, questoes).Select(_ => rnd.Next(alternativas)).ToArray();
        var novo = GabaritoCrypto.Codificar("1A2B3C4D", new(questoes, alternativas, digitos), respostas, "senha");
        var antigo = GabaritoCrypto.CodificarFormatoAntigo("1A2B3C4D", new(questoes, alternativas, digitos), respostas, "senha");
        int Modulos(string c) => LayoutGabarito.MatrizQr(c).Count - 8;     // sem a zona de silêncio
        Assert.True(Modulos(novo) <= maxModulos, $"{Modulos(novo)} módulos (antes: {Modulos(antigo)})");
        Assert.True(Modulos(novo) < Modulos(antigo));
    }

    [Theory]
    [InlineData("")]
    [InlineData("qualquer coisa")]
    [InlineData("NC3:1A2B3C4D:Q3A5M0:###")]
    [InlineData("NC3:xyz:Q3A5M0:AAAA")]
    [InlineData("NC3:1A2B3C4D:Q3A9M0:AAAA")]
    public void Rejeita_conteudo_invalido(string conteudo) =>
        Assert.Throws<GabaritoInvalidoException>(() => GabaritoCrypto.Decodificar(conteudo, "s"));
}

public class GeradorVersoesTestes
{
    internal static DadosProva Exemplo(int questoes, int versoes = 3, bool textosLongos = false,
        int alternativas = 5, int abertas = 0, int digitos = 0)
    {
        var dados = new DadosProva
        {
            Instituicao = "Escola Estadual de Exemplo",
            Titulo = "Avaliação de Ciências — 1º bimestre",
            Versoes = versoes,
            NumAlternativas = alternativas,
            DigitosMatricula = digitos,
        };
        for (int i = 0; i < questoes; i++)
        {
            var extra = textosLongos && i % 4 == 0
                ? " Considere ainda que a explicação precisa ser longa o bastante para ocupar várias linhas na página, de modo a testar a quebra automática de texto nos enunciados e nas alternativas."
                : "";
            dados.Questoes.Add(new Questao
            {
                Enunciado = $"Pergunta número {i + 1}: qual alternativa está correta?{extra}",
                Alternativas = Enumerable.Range(0, 5)
                    .Select(a => $"Opção {Letras.De(a)} da pergunta {i + 1}{(textosLongos && a == 2 ? extra : "")}")
                    .ToArray(),
                Correta = i % alternativas,
            });
        }
        for (int i = 0; i < abertas; i++)
            dados.Questoes.Add(new Questao
            {
                Tipo = TipoQuestao.Aberta,
                Enunciado = $"Questão aberta {i + 1}: explique com suas palavras o fenômeno observado.",
                LinhasResposta = 4 + i,
            });
        return dados;
    }

    [Fact]
    public void Cada_versao_mantem_a_resposta_certa_de_cada_questao()
    {
        var dados = Exemplo(12, versoes: 4, alternativas: 4, abertas: 2);
        var versoes = GeradorVersoes.Gerar(dados, "senha", new Random(42));

        Assert.Equal(4, versoes.Count);
        Assert.Equal(4, versoes.Select(v => v.Id).Distinct().Count());
        foreach (var v in versoes)
        {
            Assert.Equal(14, v.Questoes.Count);
            Assert.Equal(Enumerable.Range(1, 14), v.Questoes.Select(q => q.Numero));
            Assert.All(v.Questoes.Take(12), q => Assert.Equal(TipoQuestao.Objetiva, q.Tipo));
            Assert.All(v.Questoes.Skip(12), q => Assert.Equal(TipoQuestao.Aberta, q.Tipo));
            foreach (var q in v.Questoes.Take(12))
            {
                Assert.Equal(4, q.Alternativas.Count);
                var original = dados.Questoes.Single(o => o.Enunciado == q.Enunciado);
                Assert.Equal(original.Alternativas[original.Correta], q.Alternativas[q.Correta]);
                Assert.Equal(original.Alternativas.Take(4).Order(), q.Alternativas.Order());
            }
            Assert.Equal(new InfoLayout(12, 4, 0), v.Layout);
            Assert.Equal(v.Gabarito, GabaritoCrypto.Decodificar(v.CodigoQr!, "senha").Respostas);
        }
    }

    [Fact]
    public void So_abertas_nao_gera_gabarito()
    {
        var dados = Exemplo(0, versoes: 1, abertas: 3);
        var v = GeradorVersoes.Gerar(dados, "s").Single();
        Assert.Null(v.CodigoQr);
        Assert.Empty(v.Gabarito);
    }

    [Fact]
    public void Embaralha_questoes_entre_versoes()
    {
        var versoes = GeradorVersoes.Gerar(Exemplo(15, versoes: 5), "s", new Random(1));
        Assert.True(versoes.Select(v => string.Join("|", v.Questoes.Select(q => q.Enunciado))).Distinct().Count() > 1);
    }

    [Fact]
    public void Recusa_questao_incompleta_ou_correta_fora_do_limite()
    {
        var dados = Exemplo(2);
        dados.Questoes[1].Alternativas[3] = " ";
        Assert.Contains("Questão 2", Assert.Throws<InvalidOperationException>(() => GeradorVersoes.Gerar(dados, "s")).Message);

        var quatro = Exemplo(5);
        quatro.NumAlternativas = 4; // a questão 5 tem a correta em E
        Assert.Contains("não existe", Assert.Throws<InvalidOperationException>(() => GeradorVersoes.Gerar(quatro, "s")).Message);
    }
}

public class CorretorTestes
{
    [Fact]
    public void Corrige_com_brancos_e_espacos()
    {
        var r = Corretor.Corrigir([0, 1, 2, 3, 4, 0], "ab c-e");
        Assert.Equal(4, r.Acertos);
        Assert.Equal(2, r.EmBranco);
        Assert.Equal(4 * 10.0 / 6, r.Nota10, 5);
    }

    [Fact]
    public void Anulada_nao_conta()
    {
        var r = Corretor.Corrigir([0, 1], [0, 1], [false, true]);
        Assert.Equal(1, r.Acertos);
        Assert.Equal(1, r.Anuladas);
    }

    [Fact]
    public void Recusa_respostas_demais_ou_invalidas()
    {
        Assert.Throws<FormatException>(() => Corretor.Corrigir([0, 1], "ABC"));
        Assert.Throws<FormatException>(() => Corretor.Corrigir([0, 1], "AZ"));
    }
}

public class PdfTestes
{
    internal static readonly string PastaSaida = Path.Combine(Path.GetTempPath(), "NotaCertaTestes");

    [Theory]
    [InlineData(5, 5, 0, 0)]
    [InlineData(20, 4, 6, 2)]
    [InlineData(35, 5, 0, 1)]
    [InlineData(60, 5, 8, 0)]
    public void Gera_pdf_e_le_o_qr_da_pagina(int questoes, int alternativas, int digitos, int abertas)
    {
        Directory.CreateDirectory(PastaSaida);
        var dados = GeradorVersoesTestes.Exemplo(questoes, versoes: 2, textosLongos: true,
            alternativas: alternativas, digitos: digitos, abertas: abertas);
        dados.Logo = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "logo-teste.png"));
        var versoes = GeradorVersoes.Gerar(dados, "segredo");
        var documento = GeradorPdf.Criar(dados, versoes);

        var nome = $"provas-{questoes}q-{alternativas}a-{digitos}m";
        documento.GeneratePdf(Path.Combine(PastaSaida, nome + ".pdf"));

        var imagens = documento.GenerateImages(new ImageGenerationSettings { RasterDpi = 150 }).ToList();
        for (int i = 0; i < imagens.Count; i++)
            File.WriteAllBytes(Path.Combine(PastaSaida, $"{nome}-p{i + 1}.png"), imagens[i]);

        var leitura = LeitorFolha.Ler(Imagens.DePng(imagens[0]));
        Assert.Equal(versoes[0].CodigoQr, leitura.CodigoQr);
        Assert.All(leitura.Marcacoes, m => Assert.Equal(SituacaoMarcacao.EmBranco, m.Situacao));
    }
}

public class LeituraOpticaTestes
{
    /// <summary>
    /// Gera a página, "pinta" respostas nas bolinhas, simula uma foto torta (rotação, perspectiva,
    /// sombra e ruído) e confere se a leitura devolve exatamente o que foi marcado.
    /// </summary>
    [Theory]
    [InlineData(20, 5, 6, 4.0, 0.06, 1)]
    [InlineData(40, 4, 0, -9.0, 0.10, 2)]
    [InlineData(60, 5, 8, 172.0, 0.04, 3)]   // folha de cabeça para baixo
    [InlineData(12, 3, 0, 88.0, 0.08, 4)]    // folha deitada
    public void Le_marcacoes_de_uma_foto_simulada(int questoes, int alternativas, int digitos, double graus, double perspectiva, int semente)
    {
        var rnd = new Random(semente);
        var dados = GeradorVersoesTestes.Exemplo(questoes, versoes: 1, alternativas: alternativas, digitos: digitos);
        var versao = GeradorVersoes.Gerar(dados, "segredo", rnd).Single();
        var png = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 200 }).First();
        var pagina = Imagens.DePng(png);

        // Marcações esperadas: a maioria certa, algumas erradas, brancos e uma dupla.
        var esperado = new SituacaoMarcacao[questoes];
        var alternativa = new int?[questoes];
        var limpa = LeitorFolha.Ler(pagina);
        for (int q = 0; q < questoes; q++)
        {
            var sorteio = rnd.NextDouble();
            if (sorteio < 0.1) { esperado[q] = SituacaoMarcacao.EmBranco; continue; }
            if (sorteio < 0.15)
            {
                esperado[q] = SituacaoMarcacao.Multipla;
                Imagens.Pintar(pagina, limpa, limpa.Layout.Bolhas[q, 0]);
                Imagens.Pintar(pagina, limpa, limpa.Layout.Bolhas[q, alternativas - 1]);
                continue;
            }
            esperado[q] = SituacaoMarcacao.Marcada;
            alternativa[q] = rnd.Next(alternativas);
            Imagens.Pintar(pagina, limpa, limpa.Layout.Bolhas[q, alternativa[q]!.Value]);
        }
        var matricula = new string(Enumerable.Range(0, digitos).Select(_ => (char)('0' + rnd.Next(10))).ToArray());
        for (int d = 0; d < digitos; d++)
            Imagens.Pintar(pagina, limpa, limpa.Layout.BolhasMatricula[d, matricula[d] - '0']);

        var foto = Imagens.SimularFoto(pagina, graus, perspectiva, rnd);
        Imagens.SalvarPng(foto, Path.Combine(PdfTestes.PastaSaida, $"foto-simulada-{semente}.png"));

        var leitura = LeitorFolha.Ler(foto);
        Assert.Equal(versao.Id, leitura.IdProva);
        for (int q = 0; q < questoes; q++)
        {
            Assert.True(esperado[q] == leitura.Marcacoes[q].Situacao,
                $"Questão {q + 1}: esperado {esperado[q]}, lido {leitura.Marcacoes[q].Situacao} " +
                $"({string.Join(" ", leitura.Marcacoes[q].Preenchimento.Select(f => f.ToString("0.00")))})");
            Assert.Equal(alternativa[q], leitura.Marcacoes[q].Alternativa);
        }
        Assert.Equal(digitos == 0 ? null : matricula, leitura.Matricula);

        // E a correção usa o gabarito decifrado com a senha.
        var gabarito = GabaritoCrypto.Decodificar(leitura.CodigoQr, "segredo");
        var r = Corretor.Corrigir(gabarito.Respostas, leitura.Alternativas, leitura.Anuladas);
        Assert.Equal(Enumerable.Range(0, questoes).Count(q => alternativa[q] == versao.Gabarito[q]), r.Acertos);
    }

    /// <summary>Fotos difíceis: sem contraste, com sombra forte cortando o quadro, escura e com brilho estourado.</summary>
    [Theory]
    [InlineData("lavada", 11)]
    [InlineData("sombra", 12)]
    [InlineData("escura", 13)]
    [InlineData("sombra-lavada", 14)]
    [InlineData("realce-celular", 15)]      // filtro de contraste do celular por cima de foto lavada e com sombra
    [InlineData("realce-clara", 16)]        // filtro do celular numa foto já clara (estoura o branco)
    public void Le_foto_com_pouco_contraste_ou_sombra(string tipo, int semente)
    {
        var rnd = new Random(semente);
        var dados = GeradorVersoesTestes.Exemplo(20, versoes: 1, alternativas: 5);
        var versao = GeradorVersoes.Gerar(dados, "segredo", rnd).Single();
        var png = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 200 }).First();
        var pagina = Imagens.DePng(png);
        var limpa = LeitorFolha.Ler(pagina);
        var alternativa = new int[20];
        for (int q = 0; q < 20; q++)
        {
            alternativa[q] = rnd.Next(5);
            Imagens.Pintar(pagina, limpa, limpa.Layout.Bolhas[q, alternativa[q]]);
        }

        var foto = Imagens.SimularFoto(pagina, 3, 0.05, rnd);
        // Onde fica o quadro na foto: a sombra passa por cima dele.
        int w = foto.Largura, h = foto.Altura;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                double v = foto[x, y];
                // Borda da sombra na diagonal, suave (como a sombra do celular ou da mão).
                var t = Math.Clamp(((x - 0.45 * w) + 0.6 * (y - 0.25 * h)) / (0.04 * w), 0, 1);
                v = tipo switch
                {
                    "lavada" => 110 + 0.38 * v,                       // névoa: pouca diferença entre papel e tinta
                    "sombra" => v * (1 - 0.68 * t),                   // metade do quadro bem mais escura
                    "escura" => v * 0.33,                             // pouca luz
                    "realce-clara" => 70 + 0.8 * v,
                    _ => (100 + 0.45 * v) * (1 - 0.55 * t),
                };
                // Mesmo filtro do celular.html: contrast(1.4) brightness(1.05).
                if (tipo.StartsWith("realce"))
                    v = Math.Clamp(((v / 255 - 0.5) * 1.4 + 0.5) * 1.05, 0, 1) * 255;
                foto[x, y] = (byte)Math.Clamp(v, 0, 255);
            }
        Imagens.SalvarPng(foto, Path.Combine(PdfTestes.PastaSaida, $"foto-dificil-{tipo}.png"));

        var leitura = LeitorFolha.Ler(foto);
        Assert.Equal(versao.Id, leitura.IdProva);
        for (int q = 0; q < 20; q++)
            Assert.True(alternativa[q] == leitura.Marcacoes[q].Alternativa,
                $"{tipo}, questão {q + 1}: esperado {alternativa[q]}, lido {leitura.Marcacoes[q].Situacao} " +
                $"({string.Join(" ", leitura.Marcacoes[q].Preenchimento.Select(f => f.ToString("0.00")))})");
    }

    /// <summary>
    /// Os quadrados pretos dos cantos em situações ruins: sombra com borda nítida cortando o quadrado,
    /// impressão desbotada (quadrado cinza) e reflexo de luz em cima dele.
    /// </summary>
    [Theory]
    [InlineData("sombra-no-quadrado", 21)]
    [InlineData("quadrado-desbotado", 22)]
    [InlineData("reflexo", 23)]
    [InlineData("tudo", 24)]
    public void Acha_quadrados_pretos_em_condicoes_ruins(string tipo, int semente)
    {
        var rnd = new Random(semente);
        var dados = GeradorVersoesTestes.Exemplo(15, versoes: 1, alternativas: 5);
        var versao = GeradorVersoes.Gerar(dados, "segredo", rnd).Single();
        var png = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 200 }).First();
        var pagina = Imagens.DePng(png);
        var limpa = LeitorFolha.Ler(pagina);
        var alternativa = new int[15];
        for (int q = 0; q < 15; q++)
        {
            alternativa[q] = rnd.Next(5);
            Imagens.Pintar(pagina, limpa, limpa.Layout.Bolhas[q, alternativa[q]]);
        }
        var foto = Imagens.SimularFoto(pagina, -5, 0.06, rnd);

        // Onde os quadrados ficaram na foto (lidos antes de estragar a imagem).
        var antes = LeitorFolha.Ler(foto);
        var lado = LayoutGabarito.TamMarcador * antes.LayoutParaImagem.Escala(antes.Layout.Marcadores[0]);
        foreach (var m in antes.Layout.Marcadores)
        {
            var c = antes.LayoutParaImagem.Aplicar(m);
            var raio = (int)(2.5 * lado);   // estraga o quadrado e o papel em volta, sem chegar ao QR
            for (int y = Math.Max(0, (int)c.Y - raio); y < Math.Min(foto.Altura, (int)c.Y + raio); y++)
                for (int x = Math.Max(0, (int)c.X - raio); x < Math.Min(foto.Largura, (int)c.X + raio); x++)
                {
                    double v = foto[x, y];
                    double dx = (x - c.X) / lado, dy = (y - c.Y) / lado;
                    var dentro = Math.Abs(dx) < 0.62 && Math.Abs(dy) < 0.62;
                    if (tipo is "quadrado-desbotado" or "tudo" && dentro)
                        v = 255 - (255 - v) * 0.42;                                   // toner fraco: quadrado cinza
                    if (tipo is "reflexo" or "tudo")
                    {
                        var d2 = (dx - 0.35) * (dx - 0.35) + (dy + 0.3) * (dy + 0.3);
                        v += (255 - v) * 0.6 * Math.Exp(-d2 / 0.18);                   // brilho em cima do quadrado
                    }
                    if (tipo is "sombra-no-quadrado" or "tudo" && dx + 0.3 * dy < 0.1)
                        v *= 0.4;                                                      // sombra de borda nítida
                    foto[x, y] = (byte)Math.Clamp(v, 0, 255);
                }
        }
        Imagens.SalvarPng(foto, Path.Combine(PdfTestes.PastaSaida, $"foto-quadrados-{tipo}.png"));

        var leitura = LeitorFolha.Ler(foto);
        Assert.Equal(versao.Id, leitura.IdProva);
        for (int q = 0; q < 15; q++)
            Assert.True(alternativa[q] == leitura.Marcacoes[q].Alternativa,
                $"{tipo}, questão {q + 1}: esperado {alternativa[q]}, lido {leitura.Marcacoes[q].Situacao} " +
                $"({string.Join(" ", leitura.Marcacoes[q].Preenchimento.Select(f => f.ToString("0.00")))})");
    }

    [Fact]
    public void Foto_sem_gabarito_da_erro_claro()
    {
        var branca = new ImagemCinza(800, 1000);
        Array.Fill(branca.Pixels, (byte)240);
        var ex = Assert.Throws<LeituraFolhaException>(() => LeitorFolha.Ler(branca));
        Assert.Contains("QR Code não encontrado", ex.Message);
    }
}

public class ArmazenamentoTestes
{
    [Fact]
    public void Salva_e_carrega_e_trata_arquivo_corrompido()
    {
        var pasta = Path.Combine(Path.GetTempPath(), "NotaCertaTestes", Guid.NewGuid().ToString("N"));
        var caminho = Path.Combine(pasta, "dados.json");

        var estado = new EstadoApp { TemaEscuro = true, Prova = GeradorVersoesTestes.Exemplo(3, abertas: 1, alternativas: 4) };
        estado.Prova.Logo = [1, 2, 3];
        Armazenamento.Salvar(estado, caminho);
        var (lido, aviso) = Armazenamento.Carregar(caminho);
        Assert.Null(aviso);
        Assert.True(lido.TemaEscuro);
        Assert.Equal(4, lido.Prova.Questoes.Count);
        Assert.Equal(4, lido.Prova.NumAlternativas);
        Assert.Equal(TipoQuestao.Aberta, lido.Prova.Questoes[3].Tipo);
        Assert.Equal(new byte[] { 1, 2, 3 }, lido.Prova.Logo);

        File.WriteAllText(caminho, "{ isto não é json");
        var (novo, aviso2) = Armazenamento.Carregar(caminho);
        Assert.NotNull(aviso2);
        Assert.Empty(novo.Prova.Questoes);
        Assert.Single(Directory.GetFiles(pasta, "*.corrompido-*.json"));
    }
}

static class Imagens
{
    public static ImagemCinza DePng(byte[] png)
    {
        using var ms = new MemoryStream(png);
        var quadro = BitmapDecoder.Create(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        var bgra = new FormatConvertedBitmap(quadro, PixelFormats.Bgra32, null, 0);
        var stride = bgra.PixelWidth * 4;
        var pixels = new byte[stride * bgra.PixelHeight];
        bgra.CopyPixels(pixels, stride, 0);
        return ImagemCinza.DeBgra(pixels, bgra.PixelWidth, bgra.PixelHeight, stride);
    }

    public static void SalvarJpeg(ImagemCinza img, string caminho)
    {
        var bmp = BitmapSource.Create(img.Largura, img.Altura, 96, 96, PixelFormats.Gray8, null, img.Pixels, img.Largura);
        var enc = new JpegBitmapEncoder { QualityLevel = 92 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(caminho);
        enc.Save(fs);
    }

    public static void SalvarPng(ImagemCinza img, string caminho)
    {
        var bmp = BitmapSource.Create(img.Largura, img.Altura, 96, 96, PixelFormats.Gray8, null, img.Pixels, img.Largura);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(caminho);
        enc.Save(fs);
    }

    /// <summary>Simula caneta: pinta a bolinha de escuro, com borda irregular (85% do raio).</summary>
    public static void Pintar(ImagemCinza img, LeituraFolha leitura, Ponto centro)
    {
        var c = leitura.LayoutParaImagem.Aplicar(centro);
        var r = LayoutGabarito.RaioBolha * 0.85 * leitura.LayoutParaImagem.Escala(centro);
        for (int y = (int)(c.Y - r) - 1; y <= c.Y + r + 1; y++)
            for (int x = (int)(c.X - r) - 1; x <= c.X + r + 1; x++)
            {
                var dx = x - c.X; var dy = y - c.Y;
                if (dx * dx + dy * dy <= r * r) img[x, y] = (byte)Math.Min(img[x, y], 45 + (x * 7 + y * 3) % 25);
            }
    }

    /// <summary>Gira, inclina em perspectiva, escurece um lado e adiciona ruído.</summary>
    public static ImagemCinza SimularFoto(ImagemCinza origem, double graus, double perspectiva, Random rnd)
    {
        int w = (int)(origem.Largura * 1.15), h = (int)(origem.Altura * 1.15);
        if (Math.Abs(Math.Sin(graus * Math.PI / 180)) > 0.7) (w, h) = (h, w);
        var saida = new ImagemCinza(w, h);

        // Cantos da página na foto: retângulo girado e com os cantos deslocados.
        var rad = graus * Math.PI / 180;
        var cx = w / 2.0; var cy = h / 2.0;
        double hw = origem.Largura / 2.0 * 0.92, hh = origem.Altura / 2.0 * 0.92;
        Ponto[] cantosPagina = [new(0, 0), new(origem.Largura, 0), new(origem.Largura, origem.Altura), new(0, origem.Altura)];
        Ponto[] relativos = [new(-hw, -hh), new(hw, -hh), new(hw, hh), new(-hw, hh)];
        var cantosFoto = relativos.Select((p, i) =>
        {
            var k = 1 + (i < 2 ? -perspectiva : perspectiva) * 0.5; // trapézio: topo mais estreito
            var x = p.X * k + (rnd.NextDouble() - 0.5) * perspectiva * hw * 0.3;
            var y = p.Y + (rnd.NextDouble() - 0.5) * perspectiva * hh * 0.3;
            return new Ponto(cx + x * Math.Cos(rad) - y * Math.Sin(rad), cy + x * Math.Sin(rad) + y * Math.Cos(rad));
        }).ToArray();

        var fotoParaPagina = Homografia.DeQuatroPontos(cantosFoto, cantosPagina);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var p = fotoParaPagina.Aplicar(new Ponto(x, y));
                var v = p.X < 0 || p.Y < 0 || p.X >= origem.Largura - 1 || p.Y >= origem.Altura - 1
                    ? 70.0                                  // mesa escura em volta
                    : origem.Amostrar(p.X, p.Y);
                var sombra = 0.65 + 0.35 * x / w;            // luz vindo da direita
                v = v * sombra + (rnd.NextDouble() - 0.5) * 18;
                saida[x, y] = (byte)Math.Clamp(v, 0, 255);
            }
        return saida;
    }
}

public class ImportacaoTestes
{
    [Fact]
    public void Separa_questoes_alternativas_continuacoes_e_gabarito_final()
    {
        var texto = """
            ESCOLA MUNICIPAL TAL
            Prova de Geografia — Nome: ________

            1. Qual é a capital do Brasil? Considere a
            situação atual, após a transferência da capital em 1960.
            a) Rio de Janeiro
            b) Brasília
            c) Salvador
            d) São Paulo, que é a maior cidade do país e um importante centro econô-
            mico da América Latina.
            e) Recife
            2) Qual o maior bioma brasileiro?
            A) Cerrado B) Amazônia C) Caatinga D) Pampa
            Questão 3 - Explique o ciclo da água.

            Página 2 de 3

            Gabarito: 1-B 2-B
            """;
        var qs = AnalisadorQuestoes.Analisar(texto, 5);

        Assert.Equal(3, qs.Count);
        Assert.Equal("Qual é a capital do Brasil? Considere a situação atual, após a transferência da capital em 1960.", qs[0].Questao.Enunciado);
        Assert.Equal("Brasília", qs[0].Questao.Alternativas[1]);
        Assert.Equal("São Paulo, que é a maior cidade do país e um importante centro econômico da América Latina.", qs[0].Questao.Alternativas[3]);
        Assert.Equal(1, qs[0].Questao.Correta);
        Assert.Empty(qs[0].Avisos);

        Assert.Equal(["Cerrado", "Amazônia", "Caatinga", "Pampa", ""], qs[1].Questao.Alternativas);
        Assert.Equal(1, qs[1].Questao.Correta);
        Assert.Contains(qs[1].Avisos, a => a.Contains("4 alternativas"));

        Assert.Equal(TipoQuestao.Aberta, qs[2].Questao.Tipo);
        Assert.Equal("Explique o ciclo da água.", qs[2].Questao.Enunciado);
    }

    [Fact]
    public void Reconhece_marcacoes_de_resposta()
    {
        var texto = """
            1. Quanto é 2 + 2?
            (a) 3
            (b) 4 (X)
            (c) 5
            Resposta: b
            2. Qual é a cor do céu?
            a) Verde
            * b) Azul
            c) Roxo
            3. Qual destes é um mamífero?
            a) Tubarão
            b) Baleia ✓
            c) Atum
            """;
        var qs = AnalisadorQuestoes.Analisar(texto, 3);
        Assert.Equal([1, 1, 1], qs.Select(q => q.Questao.Correta));
        Assert.Equal("4", qs[0].Questao.Alternativas[1]);
        Assert.Equal("Azul", qs[1].Questao.Alternativas[1]);
        Assert.Equal("Baleia", qs[2].Questao.Alternativas[1]);
    }

    [Fact]
    public void Le_texto_do_ocr_de_uma_prova_impressa()
    {
        // Trecho real devolvido pelo Indra OCR ao ler uma página gerada pelo próprio NotaCerta.
        var texto = """
            Escola Estadual de Exemplo • Avaliação de Ciências – 1° bimestre
            Prova 24188538
            Aluno(a):
            3. Pergunta número 21: qual alternativa está correta? Considere ainda que a explicação precisa ser longa o
            bastante para ocupar várias linhas na página.
            A) Opção C da pergunta 21 Considere ainda que a explicação precisa ser longa o bastante para ocupar
            várias linhas na página.
            B) Opção E da pergunta 21
            C) Opção D da pergunta 21
            D) Opção B da pergunta 21
            E) Opção A da pergunta 21
            4. Pergunta número 3: qual alternativa está correta?
            A) Opção B da pergunta 3
            B) Opção C da pergunta 3
            C) Opção E da pergunta 3
            D) Opção A da pergunta 3
            E) Opção D da pergunta 3
            Prova 24188538 • Pégina 2 de 7
            """;
        var qs = AnalisadorQuestoes.Analisar(texto, 5);
        Assert.Equal([3, 4], qs.Select(q => q.NumeroOriginal));
        Assert.Equal("Opção C da pergunta 21 Considere ainda que a explicação precisa ser longa o bastante para ocupar várias linhas na página.", qs[0].Questao.Alternativas[0]);
        Assert.Equal("Opção D da pergunta 3", qs[1].Questao.Alternativas[4]);
    }

    [Fact]
    public void Separa_alternativas_na_mesma_linha_em_varios_formatos()
    {
        var texto = """
            1. Quanto é 3 × 3? A) Exemplo B) Exemplo2
            C) 9 (X) D) 12
            2. Qual é o maior planeta?
            (a) Terra (b) Júpiter (c) Marte (d) Vênus
            3. Qual é o símbolo do ouro?
            A. Ag B. Au
            C. Fe D. Cu
            4. Qual oceano banha o Brasil?
            a - Pacífico b - Atlântico c - Índico d - Ártico
            5. Quanto é 1 + 1?
            A)1 B)2 C)3 D)4
            6. Fale sobre a vitamina A. Depois cite fontes de vitamina B. Seja breve.
            """;
        var qs = AnalisadorQuestoes.Analisar(texto, 4);

        Assert.Equal(6, qs.Count);
        Assert.Equal("Quanto é 3 × 3?", qs[0].Questao.Enunciado);
        Assert.Equal(["Exemplo", "Exemplo2", "9", "12", ""], qs[0].Questao.Alternativas);
        Assert.Equal(2, qs[0].Questao.Correta);
        Assert.Equal(["Terra", "Júpiter", "Marte", "Vênus", ""], qs[1].Questao.Alternativas);
        Assert.Equal(["Ag", "Au", "Fe", "Cu", ""], qs[2].Questao.Alternativas);
        Assert.Equal(["Pacífico", "Atlântico", "Índico", "Ártico", ""], qs[3].Questao.Alternativas);
        Assert.Equal(["1", "2", "3", "4", ""], qs[4].Questao.Alternativas);
        // "vitamina A." e "vitamina B." não são alternativas: o texto fica inteiro numa questão aberta.
        Assert.Equal(TipoQuestao.Aberta, qs[5].Questao.Tipo);
        Assert.Equal("Fale sobre a vitamina A. Depois cite fontes de vitamina B. Seja breve.", qs[5].Questao.Enunciado);
    }

    [Fact]
    public void Extrai_docx_com_numeracao_automatica()
    {
        var caminho = Path.Combine(PdfTestes.PastaSaida, "importar.docx");
        Directory.CreateDirectory(PdfTestes.PastaSaida);
        DocxDeTeste.Criar(caminho);

        var texto = ExtratorTexto.Extrair(caminho)!;
        var qs = AnalisadorQuestoes.Analisar(texto, 4);
        Assert.Equal(2, qs.Count);
        Assert.Equal("Quem escreveu Dom Casmurro?", qs[0].Questao.Enunciado);
        Assert.Equal(["José de Alencar", "Machado de Assis", "Clarice Lispector", "Jorge Amado", ""], qs[0].Questao.Alternativas);
        Assert.Equal(TipoQuestao.Aberta, qs[1].Questao.Tipo);
    }

    /// <summary>Roda só quando NOTACERTA_INDRA aponta para um indra-ocr instalado.</summary>
    [Fact]
    public async Task Indra_ocr_le_pagina_gerada()
    {
        if (!MotorIndra.Instalado) return;
        var dados = GeradorVersoesTestes.Exemplo(6, versoes: 1, alternativas: 4);
        var v = GeradorVersoes.Gerar(dados, "s").Single();
        var png = GeradorPdf.Criar(dados, [v]).GenerateImages(new ImageGenerationSettings { RasterDpi = 150 }).ToList();
        var jpg = Path.Combine(PdfTestes.PastaSaida, "indra-p2.jpg");
        Imagens.SalvarJpeg(Imagens.DePng(png[^1]), jpg);

        var texto = await MotorIndra.ReconhecerAsync(jpg, CancellationToken.None);
        var qs = AnalisadorQuestoes.Analisar(texto, 4);
        Assert.NotEmpty(qs);
        Assert.All(qs, q => Assert.Equal(4, q.Questao.Alternativas.Count(a => a.Length > 0)));
    }
}

static class DocxDeTeste
{
    public static void Criar(string caminho)
    {
        using var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Create(caminho, DocumentFormat.OpenXml.WordprocessingDocumentType.Document);
        var main = doc.AddMainDocumentPart();
        var numPart = main.AddNewPart<DocumentFormat.OpenXml.Packaging.NumberingDefinitionsPart>();
        numPart.Numbering = new W.Numbering(
            new W.AbstractNum(
                new W.Level(new W.NumberingFormat { Val = W.NumberFormatValues.Decimal }) { LevelIndex = 0 },
                new W.Level(new W.NumberingFormat { Val = W.NumberFormatValues.LowerLetter }) { LevelIndex = 1 })
            { AbstractNumberId = 1 },
            new W.NumberingInstance(new W.AbstractNumId { Val = 1 }) { NumberID = 1 });

        W.Paragraph P(string texto, int? nivel = null)
        {
            var p = new W.Paragraph(new W.Run(new W.Text(texto)));
            if (nivel is int n)
                p.PrependChild(new W.ParagraphProperties(new W.NumberingProperties(
                    new W.NumberingLevelReference { Val = n }, new W.NumberingId { Val = 1 })));
            return p;
        }

        main.Document = new W.Document(new W.Body(
            P("Prova de Literatura"),
            P("Quem escreveu Dom Casmurro?", 0),
            P("José de Alencar", 1), P("Machado de Assis", 1), P("Clarice Lispector", 1), P("Jorge Amado", 1),
            P("Comente o final do romance.", 0)));
    }
}
public class CelularTestes
{
    static async Task<byte[]> FotoDeProvaJpeg(string senha, int questoes, Random rnd)
    {
        var dados = GeradorVersoesTestes.Exemplo(questoes, versoes: 1);
        var versao = GeradorVersoes.Gerar(dados, senha, rnd).Single();
        var png = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 200 }).First();
        var foto = Imagens.SimularFoto(Imagens.DePng(png), 5, 0.05, rnd);
        var caminho = Path.Combine(PdfTestes.PastaSaida, $"upload-{Guid.NewGuid():N}.jpg");
        Directory.CreateDirectory(PdfTestes.PastaSaida);
        Imagens.SalvarJpeg(foto, caminho);
        await Task.CompletedTask;
        return File.ReadAllBytes(caminho);
    }

    static async Task<string> Ler(HttpClient http, string url)
    {
        var r = await http.GetAsync(url);
        var corpo = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, $"{url}: {(int)r.StatusCode} {corpo[..Math.Min(corpo.Length, 1500)]}");
        return corpo;
    }

    static async Task Enviar_e_corrigir(HttpClient http, string baseUrl, Celular.SessaoCelular sessao)
    {
        var recebidas = new List<Celular.FotoRecebida>();
        sessao.FotoRecebida += f => { lock (recebidas) recebidas.Add(f); };

        var pagina = await Ler(http, baseUrl);
        Assert.Contains("NotaCerta", pagina);
        var info = await Ler(http, baseUrl + "info");
        Assert.Contains("correcao", info);

        var jpeg = await FotoDeProvaJpeg("segredo", 10, new Random(7));
        using var conteudo = new ByteArrayContent(jpeg);
        conteudo.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
        var resposta = await http.PostAsync(baseUrl + "foto", conteudo);
        Assert.True(resposta.IsSuccessStatusCode, await resposta.Content.ReadAsStringAsync());

        var foto = Assert.Single(recebidas);
        Assert.Equal(jpeg, File.ReadAllBytes(foto.Caminho));

        // O PC processa a foto recebida e devolve o resultado para o celular.
        var leitura = LeitorFolha.Ler(Imagens.DePng(File.ReadAllBytes(foto.Caminho)));
        sessao.Informar(foto.Id, Celular.EstadoFoto.Concluida, $"Prova {leitura.IdProva} lida");
        var status = await Ler(http, baseUrl + "status");
        Assert.Contains($"Prova {leitura.IdProva} lida", status);
    }

    [Fact]
    public async Task Servidor_local_recebe_foto_e_protege_com_codigo()
    {
        await using var sessao = await Celular.SessaoCelular.IniciarAsync(Celular.ModoSessao.Correcao, "Teste");
        using var http = new HttpClient();
        var raiz = $"http://localhost:{sessao.Porta}";

        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync(raiz + "/")).StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.GetAsync(raiz + "/s/0123456789abcdef0123456789abcdef/info")).StatusCode);
        using (var texto = new StringContent("oi"))
            Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await http.PostAsync(raiz + sessao.CaminhoBase + "foto", texto)).StatusCode);

        await Enviar_e_corrigir(http, raiz + sessao.CaminhoBase, sessao);
        sessao.ApagarFotos();
    }

    /// <summary>Roda só quando NOTACERTA_CLOUDFLARED aponta para o cloudflared: abre um túnel real pela internet.</summary>
    [Fact]
    public async Task Tunel_cloudflare_entrega_a_foto()
    {
        if (!Celular.TunelCloudflare.Instalado) return;
        await using var sessao = await Celular.SessaoCelular.IniciarAsync(Celular.ModoSessao.Correcao, "Teste");
        using var tunel = await Celular.TunelCloudflare.AbrirAsync(sessao.Porta, CancellationToken.None);
        Assert.Matches(@"^https://[a-z0-9-]+\.trycloudflare\.com$", tunel.UrlPublica);
        Assert.True(await tunel.AguardarDisponivelAsync(sessao.CaminhoBase + "info", CancellationToken.None), "túnel não respondeu: " + tunel.UltimoErro);

        using var http = tunel.CriarHttpClient(TimeSpan.FromSeconds(60));
        await Enviar_e_corrigir(http, tunel.UrlPublica + sessao.CaminhoBase, sessao);
        sessao.ApagarFotos();
    }
}
public class FormatacaoTestes
{
    /// <summary>PNG simples gerado na hora (faixa colorida com borda), para imagens de questão e cabeçalho.</summary>
    internal static byte[] PngDeTeste(int largura, int altura, byte tom)
    {
        var px = new byte[largura * altura * 3];
        for (int y = 0; y < altura; y++)
            for (int x = 0; x < largura; x++)
            {
                var borda = x < 6 || y < 6 || x >= largura - 6 || y >= altura - 6;
                var diagonal = Math.Abs(x * altura / largura - y) < 4;
                var v = borda || diagonal ? (byte)20 : tom;
                var i = (y * largura + x) * 3;
                px[i] = v; px[i + 1] = (byte)(v / 2 + 60); px[i + 2] = (byte)(255 - v / 2);
            }
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(largura, altura, 96, 96,
            System.Windows.Media.PixelFormats.Rgb24, null, px, largura * 3);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
        enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    static DadosProva ProvaVariada(ModeloFormatacao modelo)
    {
        var dados = GeradorVersoesTestes.Exemplo(9, versoes: 1, textosLongos: true, alternativas: 5, abertas: 2);
        dados.Formatacao = Formatacao.DoModelo(modelo)!;
        // Alternativas curtas (em linha), médias (duas colunas) e longas (lista).
        dados.Questoes[1].Alternativas = ["12", "15", "18", "21", "24"];
        dados.Questoes[2].Alternativas = ["Mitocôndria", "Ribossomo", "Lisossomo", "Complexo golgiense", "Centríolo"];
        dados.Questoes[3].Imagem = PngDeTeste(480, 300, 200);
        dados.Questoes[3].LarguraImagem = 70;
        dados.Questoes[10].Imagem = PngDeTeste(300, 900, 150); // alta: precisa ser limitada
        dados.Questoes[10].LarguraImagem = 100;
        return dados;
    }

    [Theory]
    [InlineData(ModeloFormatacao.Classico)]
    [InlineData(ModeloFormatacao.DuasColunas)]
    [InlineData(ModeloFormatacao.Economico)]
    [InlineData(ModeloFormatacao.Ampliado)]
    [InlineData(ModeloFormatacao.EmCaixas)]
    public void Modelos_geram_pdf_com_gabarito_legivel(ModeloFormatacao modelo)
    {
        var dados = ProvaVariada(modelo);
        if (modelo == ModeloFormatacao.DuasColunas)
        {
            dados.CabecalhoAnexo = PngDeTeste(1400, 260, 230);
            dados.UsarCabecalhoAnexo = true;
        }
        var versao = GeradorVersoes.Gerar(dados, "segredo", new Random(3)).Single();
        var paginas = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 110 }).ToList();
        Assert.NotEmpty(paginas);

        Directory.CreateDirectory(PdfTestes.PastaSaida);
        for (int i = 0; i < paginas.Count; i++)
            File.WriteAllBytes(Path.Combine(PdfTestes.PastaSaida, $"modelo-{modelo}-p{i + 1}.png"), paginas[i]);

        // O quadro do gabarito não muda com a formatação: continua lido por foto.
        var primeira = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 200 }).First();
        var leitura = LeitorFolha.Ler(Imagens.DePng(primeira));
        Assert.Equal(versao.Id, leitura.IdProva);
        Assert.All(leitura.Marcacoes, m => Assert.Equal(SituacaoMarcacao.EmBranco, m.Situacao));
    }

    [Fact]
    public void Previa_gera_marca_dagua_sem_erro()
    {
        var dados = ProvaVariada(ModeloFormatacao.Classico);
        var versao = GeradorVersoes.Gerar(dados, "x", new Random(1)).Single();
        Assert.NotEmpty(GeradorPdf.Criar(dados, [versao], previa: true).GeneratePdf());
    }

    [Theory]
    [InlineData(new[] { "12", "15", "18", "21", "24" }, DisposicaoAlternativas.EmLinha)]
    [InlineData(new[] { "Mitocôndria", "Ribossomo", "Lisossomo", "Complexo golgiense", "Centríolo" }, DisposicaoAlternativas.DuasColunas)]
    [InlineData(new[] { "Uma alternativa bem comprida que explica com detalhes um processo biológico inteiro", "b", "c", "d", "e" }, DisposicaoAlternativas.Lista)]
    public void Disposicao_automatica(string[] alternativas, DisposicaoAlternativas esperada) =>
        Assert.Equal(esperada, GeradorPdf.EscolherDisposicao(alternativas, 10.5f, 480));

    [Fact]
    public void Le_dimensoes_de_png_e_jpeg()
    {
        var png = PngDeTeste(321, 123, 100);
        Assert.Equal((321, 123), DimensoesImagem.Ler(png));

        var bmp = System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(png));
        var enc = new System.Windows.Media.Imaging.JpegBitmapEncoder();
        enc.Frames.Add(bmp);
        using var ms = new MemoryStream();
        enc.Save(ms);
        Assert.Equal((321, 123), DimensoesImagem.Ler(ms.ToArray()));
        Assert.Null(DimensoesImagem.Ler([1, 2, 3, 4, 5]));
    }

    [Fact]
    public void Dados_antigos_sem_formatacao_carregam_com_padrao()
    {
        var caminho = Path.Combine(PdfTestes.PastaSaida, $"antigo-{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(PdfTestes.PastaSaida);
        File.WriteAllText(caminho, """{"Prova":{"Titulo":"T","Questoes":[{"Enunciado":"E","Alternativas":["a","b","c","d","e"],"Correta":1}]},"TemaEscuro":false}""");
        var (estado, aviso) = Armazenamento.Carregar(caminho);
        Assert.Null(aviso);
        Assert.Equal(ModeloFormatacao.Classico, estado.Prova.Formatacao.Modelo);
        Assert.Equal(1, estado.Prova.Formatacao.Colunas);
        Assert.False(string.IsNullOrEmpty(estado.Prova.Questoes[0].Id));
    }
}

public class BancoTestes
{
    static Questao Q(string enunciado, string disciplina, string conteudo, TipoQuestao tipo = TipoQuestao.Objetiva) => new()
    {
        Enunciado = enunciado, Disciplina = disciplina, Conteudo = conteudo, Tipo = tipo,
        Alternativas = ["Alfa", "Beta", "Gama", "Delta", "Épsilon"], Correta = 0,
    };

    static BancoQuestoes Exemplo()
    {
        var b = new BancoQuestoes();
        b.Gravar(Q("Qual organela produz energia na célula?", "Biologia", "Citologia"));
        b.Gravar(Q("O que é fotossíntese?", "Biologia", "Botânica", TipoQuestao.Aberta));
        b.Gravar(Q("Quanto vale a aceleração da gravidade?", "Física", "Mecânica"));
        b.Gravar(Q("Defina célula procarionte.", "biologia", "citologia"));
        b.Gravar(Q("Questão sem classificação", "", ""));
        return b;
    }

    [Fact]
    public void Montador_agrupa_e_sorteia_sem_repetir()
    {
        var b = Exemplo();
        for (int i = 0; i < 6; i++) b.Gravar(Q($"Mecânica {i}", "Física", "Mecânica"));

        var grupos = MontadorProva.Grupos(b);
        // "Biologia/Citologia" e "biologia/citologia" são o mesmo grupo; sem classificação fica por último.
        Assert.Equal(["Biologia|Botânica", "Biologia|Citologia", "Física|Mecânica", "|"],
            grupos.Select(g => $"{g.Disciplina}|{g.Conteudo}"));
        Assert.Equal(2, grupos[1].Disponiveis);
        Assert.Equal(7, grupos[2].Disponiveis);
        Assert.Equal(2, MontadorProva.Grupos(b, TipoQuestao.Objetiva).Count(g => g.Disciplina.Length > 0)); // botânica só tem aberta

        var naProva = b.Pesquisar("Mecânica 0").Select(q => q.Id).ToHashSet();
        var sorteadas = MontadorProva.Sortear(b,
            [new("Física", "Mecânica", 4), new("biologia", "CITOLOGIA", 5), new("Biologia", "Botânica", 1)],
            TipoQuestao.Objetiva, naProva, new Random(7));

        Assert.Equal(6, sorteadas.Count); // 4 + as 2 de citologia que existem; botânica só tem aberta
        Assert.Equal(sorteadas.Count, sorteadas.Select(q => q.Id).Distinct().Count());
        Assert.All(sorteadas.Take(4), q => Assert.Equal("Física", q.Disciplina));
        Assert.DoesNotContain(sorteadas, q => naProva.Contains(q.Id));

        // Sementes diferentes dão provas diferentes.
        var outras = Enumerable.Range(0, 10)
            .Select(s => string.Join(",", MontadorProva.Sortear(b, [new("Física", "Mecânica", 3)], aleatorio: new Random(s)).Select(q => q.Id)))
            .Distinct().Count();
        Assert.True(outras > 1);
    }

    [Fact]
    public void Pesquisa_ignora_acentos_e_maiusculas_e_aceita_frase()
    {
        var b = Exemplo();
        Assert.Equal(2, b.Pesquisar("CELULA").Count);
        Assert.Single(b.Pesquisar("fotossintese"));
        Assert.Single(b.Pesquisar("\"produz energia\""));
        Assert.Empty(b.Pesquisar("\"energia produz\""));
        Assert.Equal(4, b.Pesquisar("epsilon").Count); // alternativas das objetivas também entram na busca
        Assert.Single(b.Pesquisar("celula energia"));
    }

    [Fact]
    public void Filtra_por_disciplina_conteudo_e_tipo()
    {
        var b = Exemplo();
        Assert.Equal(["Biologia", "Física"], b.Disciplinas());
        Assert.Equal(["Botânica", "Citologia"], b.Conteudos("Biologia"));
        Assert.Equal(3, b.Pesquisar(null, disciplina: "Biologia").Count);
        Assert.Equal(2, b.Pesquisar(null, disciplina: "BIOLOGIA", conteudo: "Citologia").Count);
        Assert.Single(b.Pesquisar(null, disciplina: ""));
        Assert.Single(b.Pesquisar(null, tipo: TipoQuestao.Aberta));
    }

    [Fact]
    public void Gravar_atualiza_pelo_id_e_salva_em_arquivo()
    {
        var b = Exemplo();
        var q = b.Pesquisar("gravidade").Single().Clonar();
        q.Enunciado = "Quanto vale g na superfície da Terra?";
        q.Imagem = FormatacaoTestes.PngDeTeste(40, 30, 90);
        b.Gravar(q);
        Assert.Equal(5, b.Questoes.Count);
        Assert.Single(b.Pesquisar("superficie"));

        var caminho = Path.Combine(PdfTestes.PastaSaida, $"banco-{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(PdfTestes.PastaSaida);
        Armazenamento.SalvarBanco(b, caminho);
        var (lido, aviso) = Armazenamento.CarregarBanco(caminho);
        Assert.Null(aviso);
        Assert.Equal(5, lido.Questoes.Count);
        Assert.Equal(q.Imagem, lido.Buscar(q.Id)!.Imagem);

        // Uma prova exportada também serve para levar questões ao banco.
        var prova = GeradorVersoesTestes.Exemplo(3, abertas: 1);
        var arquivoProva = Path.Combine(PdfTestes.PastaSaida, $"prova-{Guid.NewGuid():N}.json");
        Armazenamento.ExportarProva(prova, arquivoProva);
        Assert.Equal(4, Armazenamento.LerQuestoesDeArquivo(arquivoProva).Count);
    }

    [Fact]
    public void Ids_repetidos_sao_separados_e_duplicar_cria_id_novo()
    {
        var b = new BancoQuestoes();
        var q = Q("a", "X", "Y");
        b.Questoes.Add(q);
        b.Questoes.Add(q.Clonar());
        b.Normalizar();
        Assert.Equal(2, b.Questoes.Select(x => x.Id).Distinct().Count());
        Assert.NotEqual(q.Id, q.ClonarComoNova().Id);
    }
}

public class CameraAoVivoTestes
{
    /// <summary>Folha com algumas questões marcadas, "fotografada" com rotação e perspectiva.</summary>
    static (ImagemCinza Foto, VersaoProva Versao, int?[] Marcadas) Folha(int semente)
    {
        var rnd = new Random(semente);
        var dados = GeradorVersoesTestes.Exemplo(8, versoes: 1);
        var versao = GeradorVersoes.Gerar(dados, "segredo", rnd).Single();
        var png = GeradorPdf.Criar(dados, [versao]).GenerateImages(new ImageGenerationSettings { RasterDpi = 150 }).First();
        var pagina = Imagens.DePng(png);
        var limpa = LeitorFolha.Ler(pagina);
        var marcadas = new int?[8];
        for (int q = 0; q < 8; q += 2)
        {
            marcadas[q] = q % 4 == 0 ? versao.Gabarito[q] : (versao.Gabarito[q] + 1) % 5;
            Imagens.Pintar(pagina, limpa, limpa.Layout.Bolhas[q, marcadas[q]!.Value]);
        }
        return (Imagens.SimularFoto(pagina, 6, 0.05, rnd), versao, marcadas);
    }

    [Fact]
    public void Confirma_com_duas_leituras_iguais_e_nao_repete_a_mesma_folha()
    {
        var (foto, versao, marcadas) = Folha(21);
        var aoVivo = new CorrecaoAoVivo();

        var a1 = aoVivo.Analisar(foto, "segredo", "celular01");
        Assert.Equal(EstadoAoVivo.Confirmando, a1.Estado);
        Assert.Equal(4, a1.Cantos!.Length);
        Assert.All(a1.Cantos, p => Assert.InRange(p.X, 0, foto.Largura));

        var a2 = aoVivo.Analisar(foto, "segredo", "celular01");
        Assert.Equal(EstadoAoVivo.Pronto, a2.Estado);
        Assert.Equal(versao.Id, a2.Leitura!.IdProva);
        Assert.Equal(Enumerable.Range(0, 8).Count(q => marcadas[q] == versao.Gabarito[q]), a2.Correcao!.Acertos);
        Assert.Equal(4, a2.Correcao.EmBranco);

        // A mesma folha continua na frente da câmera: não conta de novo...
        Assert.Equal(EstadoAoVivo.MesmaFolha, aoVivo.Analisar(foto, "segredo", "celular01").Estado);
        // ...a menos que o professor diga que é outra folha (outro aluno com as mesmas respostas).
        Assert.Equal(EstadoAoVivo.Confirmando, aoVivo.Analisar(foto, "segredo", "celular01", aceitarMesmaFolha: true).Estado);
        Assert.Equal(EstadoAoVivo.Pronto, aoVivo.Analisar(foto, "segredo", "celular01", aceitarMesmaFolha: true).Estado);

        // Outro celular tem sua própria confirmação; "Ler de novo" faz esquecer a última folha.
        Assert.Equal(EstadoAoVivo.Confirmando, aoVivo.Analisar(foto, "segredo", "celular02").Estado);
        aoVivo.Esquecer("celular01");
        Assert.Equal(EstadoAoVivo.Confirmando, aoVivo.Analisar(foto, "segredo", "celular01").Estado);
    }

    [Fact]
    public void Senha_errada_e_folha_ausente_orientam_o_usuario()
    {
        var (foto, versao, _) = Folha(22);
        var aoVivo = new CorrecaoAoVivo();

        var errada = aoVivo.Analisar(foto, "outra", "celular01");
        Assert.Equal(EstadoAoVivo.SenhaIncorreta, errada.Estado);
        Assert.Contains(versao.Id, errada.Mensagem);
        Assert.Equal(EstadoAoVivo.SenhaIncorreta, aoVivo.Analisar(foto, "outra", "celular01").Estado); // do cache
        Assert.Equal(EstadoAoVivo.SenhaIncorreta, aoVivo.Analisar(foto, "", "celular01").Estado);

        var branca = new ImagemCinza(640, 480);
        Array.Fill(branca.Pixels, (byte)230);
        Assert.Equal(EstadoAoVivo.Procurando, aoVivo.Analisar(branca, "segredo", "celular01").Estado);

        // Só o QR na imagem, sem os quadrados pretos: pede para afastar.
        var leitura = LeitorFolha.Ler(foto);
        var qr = leitura.LayoutParaImagem;
        var c = qr.Aplicar(leitura.Layout.Qr.Centro);
        var lado = (int)(leitura.Layout.Qr.Largura * qr.Escala(leitura.Layout.Qr.Centro) * 0.85);
        var recorte = new ImagemCinza(lado, lado);
        for (int y = 0; y < lado; y++)
            for (int x = 0; x < lado; x++)
                recorte[x, y] = foto[(int)c.X - lado / 2 + x, (int)c.Y - lado / 2 + y];
        var soQr = aoVivo.Analisar(recorte, "segredo", "celular01");
        Assert.True(soQr.Estado is EstadoAoVivo.Enquadrar or EstadoAoVivo.Procurando, soQr.Estado.ToString());
    }

    [Fact]
    public async Task Servidor_repassa_quadros_senha_e_descarte()
    {
        await using var sessao = await Celular.SessaoCelular.IniciarAsync(Celular.ModoSessao.Correcao, "Teste");
        using var http = new HttpClient();
        var baseUrl = $"http://localhost:{sessao.Porta}{sessao.CaminhoBase}";

        static ByteArrayContent Jpeg(byte[] b)
        {
            var c = new ByteArrayContent(b);
            c.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("image/jpeg");
            return c;
        }

        // Sem analisador (ex.: importação), a rota não existe e a página usa fotos.
        Assert.Contains("\"cameraAoVivo\":false", await http.GetStringAsync(baseUrl + "info"));
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.PostAsync(baseUrl + "quadro", Jpeg([1, 2, 3]))).StatusCode);

        Celular.QuadroCamera? recebido = null;
        sessao.AnalisarQuadro = q =>
        {
            recebido = q;
            return Task.FromResult(new Celular.RespostaQuadro("pronto", "ok", [0.1, 0.1, 0.9, 0.1, 0.9, 0.9, 0.1, 0.9], Id: "r7", Acertos: 3, Total: 4));
        };
        (string Disp, string Id)? descartado = null;
        sessao.Descartar = (d, id) => { descartado = (d, id); return Task.FromResult(id == "r7"); };
        Assert.Contains("\"cameraAoVivo\":true", await http.GetStringAsync(baseUrl + "info"));

        using (var pedido = new HttpRequestMessage(HttpMethod.Post, baseUrl + "quadro") { Content = Jpeg([1, 2, 3]) })
        {
            pedido.Headers.Add("X-Senha", Uri.EscapeDataString("señha çom acento"));
            pedido.Headers.Add("X-Dispositivo", "abc123def456");
            pedido.Headers.Add("X-Aceitar", "1");
            var r = await http.SendAsync(pedido);
            var json = await r.Content.ReadAsStringAsync();
            Assert.True(r.IsSuccessStatusCode, json);
            Assert.Contains("\"estado\":\"pronto\"", json);
            Assert.Contains("\"acertos\":3", json);
        }
        Assert.Equal("señha çom acento", recebido!.Senha);
        Assert.Equal("abc123def456", recebido.Dispositivo);
        Assert.True(recebido.AceitarMesmaFolha);
        Assert.Equal(new byte[] { 1, 2, 3 }, recebido.Imagem);

        // Sem identificação do celular, recusa.
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, (await http.PostAsync(baseUrl + "quadro", Jpeg([1]))).StatusCode);

        using (var pedido = new HttpRequestMessage(HttpMethod.Post, baseUrl + "descartar/r7"))
        {
            pedido.Headers.Add("X-Dispositivo", "abc123def456");
            Assert.True((await http.SendAsync(pedido)).IsSuccessStatusCode);
        }
        Assert.Equal(("abc123def456", "r7"), descartado);

        // A foto avulsa leva a senha digitada no celular.
        var fotos = new List<Celular.FotoRecebida>();
        sessao.FotoRecebida += f => fotos.Add(f);
        using (var pedido = new HttpRequestMessage(HttpMethod.Post, baseUrl + "foto") { Content = Jpeg([9, 9]) })
        {
            pedido.Headers.Add("X-Senha", Uri.EscapeDataString("segredo"));
            Assert.True((await http.SendAsync(pedido)).IsSuccessStatusCode);
        }
        Assert.Equal("segredo", Assert.Single(fotos).Senha);
    }
}