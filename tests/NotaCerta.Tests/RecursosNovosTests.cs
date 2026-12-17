using System.IO;
using System.Text.Json;
using NotaCerta.Core;

namespace NotaCerta.Tests;

/// <summary>Verdadeiro ou falso, valores, texto formatado, equações, imagens nas alternativas e gabarito liberado.</summary>
public class RecursosNovosTests
{
    const string Senha = "senha-de-teste";

    static byte[] Png => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "logo-teste.png"));

    static Questao Objetiva(int i, double valor = 1) => new()
    {
        Enunciado = $"Objetiva {i}", Alternativas = [$"a{i}", $"b{i}", $"c{i}", $"d{i}", $"e{i}"], Correta = i % 5, Valor = valor,
    };

    static Questao VF(int i, int itens, double valor = 1) => new()
    {
        Tipo = TipoQuestao.VerdadeiroFalso, Enunciado = $"VF {i}", Valor = valor,
        Itens = Enumerable.Range(0, itens).Select(k => new ItemVF { Texto = $"afirmação {i}.{k}", Verdadeiro = (i + k) % 3 != 0 }).ToList(),
    };

    static DadosProva Prova(bool valores) => new()
    {
        Titulo = "Prova mista", Versoes = 3, DigitosMatricula = 4, UsarValores = valores,
        Questoes = [Objetiva(1, 0.5), VF(1, 4, 2), Objetiva(2, 1.25), VF(2, 3, 1.5), Objetiva(3, 0.5),
            new Questao { Tipo = TipoQuestao.Aberta, Enunciado = "Discorra", Valor = 3 }],
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Codigo_com_verdadeiro_ou_falso_e_valores_vai_e_volta(bool valores)
    {
        foreach (var v in GeradorVersoes.Gerar(Prova(valores), Senha))
        {
            var g = GabaritoCrypto.Decodificar(v.CodigoQr!, Senha);
            Assert.Equal(v.Gabarito, g.Respostas);
            Assert.Equal(v.Layout, g.Layout);
            Assert.Equal(10, g.Layout.Linhas);
            Assert.Equal((v.Id, g.Layout), GabaritoCrypto.LerCabecalho(v.CodigoQr!));
            if (valores)
            {
                Assert.Equal(v.Questoes.Where(q => q.Tipo != TipoQuestao.Aberta).Select(q => q.Valor), g.Valores!.Questoes);
                Assert.Equal(3, g.Valores.Abertas);
            }
            else Assert.Null(g.Valores);
            var erro = Assert.Throws<GabaritoInvalidoException>(() => GabaritoCrypto.Decodificar(v.CodigoQr!, "outra"));
            Assert.True(erro.SenhaIncorreta);
        }
    }

    [Fact]
    public void Prova_so_com_objetivas_iguais_continua_no_codigo_que_as_versoes_anteriores_leem()
    {
        var dados = new DadosProva { Titulo = "T", Questoes = Enumerable.Range(1, 12).Select(i => Objetiva(i)).ToList() };
        var v = GeradorVersoes.Gerar(dados, Senha)[0];
        var pacote = System.Numerics.BigInteger.Parse(v.CodigoQr!).ToByteArray(isUnsigned: true, isBigEndian: true);
        Assert.Equal(4, pacote[0]);
        dados.UsarValores = true;
        v = GeradorVersoes.Gerar(dados, Senha)[0];
        Assert.Equal(5, System.Numerics.BigInteger.Parse(v.CodigoQr!).ToByteArray(isUnsigned: true, isBigEndian: true)[0]);
    }

    [Fact]
    public void Folha_com_verdadeiro_ou_falso_e_lida_e_corrigida_com_os_pontos()
    {
        var dados = Prova(valores: true);
        var v = GeradorVersoes.Gerar(dados, Senha)[0];
        // Tudo certo, menos o primeiro item de V ou F (linha 4), marcado ao contrário, e a primeira objetiva, em branco.
        var marcadas = v.Gabarito.Select(g => (int?)g).ToArray();
        marcadas[0] = null;
        marcadas[3] = 1 - marcadas[3];

        var leitura = LeitorFolha.Ler(Desenhar(v, marcadas));
        Assert.Equal(marcadas, leitura.Alternativas);
        var r = Corretor.Corrigir(GabaritoCrypto.Decodificar(leitura.CodigoQr, Senha), leitura);

        var objetiva = v.Questoes[0].Valor;
        var vf = v.Questoes[3];
        Assert.Equal(10, r.Total);
        Assert.Equal(8, r.Acertos);
        Assert.Equal(1, r.EmBranco);
        Assert.Equal(5.75, r.PontosPossiveis, 6);
        Assert.Equal(5.75 - objetiva - vf.Valor / vf.Itens.Count, r.Pontos, 5);
        Assert.Equal(r.Pontos, r.Nota);
        Assert.Equal(3, r.ValorAbertas);
        Assert.Equal("4a", r.Itens[3].Rotulo);
        Assert.Contains(r.Itens[3].LetraCorreta, "VF");
        Assert.Equal(10, leitura.RespostasLidas.Length);
        Assert.Matches("^-[A-E]{2}[VF]{7}$", leitura.RespostasLidas);
    }

    [Fact]
    public void Sem_valores_cada_questao_vale_igual_e_o_item_vale_a_fracao()
    {
        var dados = new DadosProva { Titulo = "T", Questoes = [Objetiva(1), VF(1, 4)] };
        var v = GeradorVersoes.Gerar(dados, Senha)[0];
        var g = GabaritoCrypto.Decodificar(v.CodigoQr!, Senha);
        var letras = g.Letras.ToCharArray();
        letras[1] = letras[1] == 'V' ? 'F' : 'V';
        var r = Corretor.Corrigir(g, new string(letras));
        Assert.Equal(8.75, r.Nota, 6);
        Assert.Equal(10, r.NotaMaxima);
        Assert.Throws<FormatException>(() => Corretor.Corrigir(g, "AB"));
    }

    [Fact]
    public void Gabarito_cheio_com_valores_variados_ainda_tem_qr_legivel()
    {
        var dados = new DadosProva
        {
            Titulo = "T", UsarValores = true,
            Questoes = [.. Enumerable.Range(1, 50).Select(i => Objetiva(i, 0.1 + i % 8 * 0.05)), .. Enumerable.Range(1, 8).Select(i => VF(i, 5, i * 0.25))],
        };
        Assert.Empty(dados.Validar());
        var v = GeradorVersoes.Gerar(dados, Senha)[0];
        Assert.InRange(LayoutGabarito.MatrizQr(v.CodigoQr!).Count, 1, 73);
        var leitura = LeitorFolha.Ler(Desenhar(v, v.Gabarito.Select(g => (int?)g).ToArray()));
        Assert.Equal(dados.ValorTotal, Corretor.Corrigir(GabaritoCrypto.Decodificar(leitura.CodigoQr, Senha), leitura).Pontos, 5);
    }

    [Fact]
    public void Embaralhar_respeita_as_opcoes()
    {
        var dados = new DadosProva { Titulo = "T", Versoes = 6, Questoes = [.. Enumerable.Range(1, 10).Select(i => Objetiva(i)), VF(1, 6)] };
        dados.EmbaralharQuestoes = dados.EmbaralharAlternativas = false;
        foreach (var v in GeradorVersoes.Gerar(dados, Senha))
        {
            Assert.Equal(dados.Questoes.Select(q => q.Enunciado), v.Questoes.Select(q => q.Enunciado));
            Assert.Equal(dados.Questoes.Take(10).Select(q => q.Correta), v.Gabarito.Take(10));
            Assert.Equal(dados.Questoes[10].Itens.Select(i => i.Texto), v.Questoes[10].Itens.Select(i => i.Texto));
        }
        dados.EmbaralharAlternativas = true;
        var so = GeradorVersoes.Gerar(dados, Senha);
        Assert.All(so, v => Assert.Equal(dados.Questoes.Select(q => q.Enunciado), v.Questoes.Select(q => q.Enunciado)));
        Assert.True(so.Select(v => string.Join(',', v.Gabarito)).Distinct().Count() > 1);
        dados.EmbaralharQuestoes = true;
        dados.EmbaralharAlternativas = false;
        var ordem = GeradorVersoes.Gerar(dados, Senha);
        Assert.True(ordem.Select(v => v.Questoes[0].Enunciado).Distinct().Count() > 1);
        Assert.All(ordem.SelectMany(v => v.Questoes.Take(10)), q => Assert.StartsWith("a", q.Alternativas[0]));
    }

    [Fact]
    public void Texto_formatado_so_vale_com_etiqueta_fechada()
    {
        Assert.Equal([new TrechoTexto("H"), new TrechoTexto("2", Posicao: PosicaoTexto.Subscrito), new TrechoTexto("O é "),
                      new TrechoTexto("água ", Negrito: true), new TrechoTexto("pura", Negrito: true, Italico: true)],
            TextoRico.Ler("H<sub>2</sub>O é <b>água <i>pura</i></b>"));
        foreach (var comum in new[] { "a < b e b > c", "custa R$ 5,00 ou R$ 10,00", "2 * 3 * 4", "solto <b> aqui", "fim </i> solto", "List<int>" })
        {
            Assert.Equal([new TrechoTexto(comum)], TextoRico.Ler(comum));
            Assert.False(TextoRico.TemFormatacao(comum));
        }
        Assert.Equal("x^2", Assert.Single(TextoRico.Equacoes("Resolva <eq>x^2</eq> = 0")));
        Assert.Equal("Resolva x^2 = 0", TextoRico.Simples("<b>Resolva</b> <eq>x^2</eq> = 0"));
    }

    [Theory]
    [InlineData(@"\frac{-b \pm \sqrt{b^2-4ac}}{2a}")]
    [InlineData(@"\int_0^1 x^2 \, dx")]
    [InlineData(@"\sum_{i=1}^{n} i = \frac{n(n+1)}{2}")]
    [InlineData(@"\vec{F} = m\vec{a}")]
    [InlineData(@"\begin{pmatrix} 1 & 2 \\ 3 & 4 \end{pmatrix}")]
    [InlineData(@"2,5 \times 10^{-3}\ \text{m/s}")]
    public void Equacao_vira_desenho(string latex)
    {
        Assert.Null(Equacao.Erro(latex));
        var e = Equacao.Desenhar(latex)!;
        Assert.StartsWith("M", e.Caminho);
        Assert.DoesNotContain("Z Z", e.Caminho);
        Assert.InRange(e.Largura, 0.5, 20);
        Assert.InRange(e.Acima, 0.3, 4);
        Assert.StartsWith("M", e.Caminho);
    }

    [Theory]
    [InlineData(@"\frac{1}{")]
    [InlineData(@"\naoexiste")]
    [InlineData("")]
    public void Equacao_errada_explica_o_erro(string latex)
    {
        Assert.Null(Equacao.Desenhar(latex));
        Assert.False(string.IsNullOrEmpty(Equacao.Erro(latex)));
    }

    [Fact]
    public void Imagem_vale_como_alternativa_e_acompanha_o_embaralhamento()
    {
        var q = Objetiva(1);
        q.Alternativas = ["", "b", "c", "d", "e"];
        Assert.Contains("a alternativa A está vazia", q.Validar(5));
        q.ImagensAlternativas[0] = Png;
        Assert.Empty(q.Validar(5));
        q.Correta = 0;

        var dados = new DadosProva { Titulo = "T", Versoes = 8, Questoes = [q] };
        foreach (var v in GeradorVersoes.Gerar(dados, Senha))
        {
            var e = v.Questoes[0];
            Assert.NotNull(e.ImagensAlternativas[e.Correta]);
            Assert.Equal(1, e.ImagensAlternativas.Count(i => i is not null));
        }
    }

    [Fact]
    public void Dados_antigos_abrem_com_o_comportamento_de_antes()
    {
        var prova = JsonSerializer.Deserialize<DadosProva>("""{"Titulo":"Antiga","Questoes":[{"Tipo":0,"Enunciado":"E","Alternativas":["1","2","3","4","5"],"Correta":2}]}""")!;
        prova.Normalizar();
        Assert.True(prova.EmbaralharQuestoes && prova.EmbaralharAlternativas);
        Assert.False(prova.UsarValores);
        Assert.Equal(1, prova.Questoes[0].Valor);
        Assert.Equal(5, prova.Questoes[0].ImagensAlternativas.Length);
        Assert.Empty(prova.Validar());

        var ida = Prova(true);
        ida.Questoes[0].ImagensAlternativas[1] = Png;
        var volta = JsonSerializer.Deserialize<DadosProva>(JsonSerializer.Serialize(ida))!;
        volta.Normalizar();
        Assert.Equal(JsonSerializer.Serialize(ida), JsonSerializer.Serialize(volta));
        Assert.Equal(JsonSerializer.Serialize(ida), JsonSerializer.Serialize(ida.Clonar()));
    }

    [Fact]
    public void Pdf_com_tudo_junto_e_gabarito_em_pdf_sao_gerados()
    {
        var dados = Prova(true);
        dados.Questoes[0].Enunciado = @"Resolva <eq>x=\frac{1}{2}</eq> com <b>H<sub>2</sub>O</b>.";
        dados.Questoes[0].ImagensAlternativas[1] = Png;
        var versoes = GeradorVersoes.Gerar(dados, Senha);
        var pdf = Path.Combine(Path.GetTempPath(), $"nc-{Guid.NewGuid():N}.pdf");
        try
        {
            GeradorPdf.Salvar(dados, versoes, pdf);
            Assert.True(new FileInfo(pdf).Length > 10_000);
            GeradorPdf.SalvarGabarito(GabaritoLiberado.Abrir(new ProvaGerada { Titulo = "T", Codigos = versoes.Select(v => v.CodigoQr!).ToList() }, Senha), pdf);
            Assert.True(new FileInfo(pdf).Length > 3_000);
        }
        finally { File.Delete(pdf); }
    }

    [Fact]
    public void Gabarito_liberado_sai_das_provas_registradas_so_com_a_senha()
    {
        var arquivo = Path.Combine(Path.GetTempPath(), $"nc-{Guid.NewGuid():N}.json");
        try
        {
            var versoes = GeradorVersoes.Gerar(Prova(true), Senha);
            Armazenamento.RegistrarGerada("Prova </script> 1", versoes, arquivo);
            var prova = Assert.Single(Armazenamento.CarregarGeradas(arquivo));
            Assert.True(Assert.Throws<GabaritoInvalidoException>(() => GabaritoLiberado.Abrir(prova, "errada")).SenhaIncorreta);

            var g = GabaritoLiberado.Abrir(prova, Senha);
            Assert.Equal(3, g.Versoes.Count);
            Assert.Equal(versoes[1].Gabarito, g.Versoes[1].Respostas);
            var qs = GabaritoLiberado.Questoes(g.Versoes[0]).ToList();
            Assert.Equal(5, qs.Count);
            Assert.Equal(7, qs[3].Respostas.Length + qs[4].Respostas.Length);

            var html = g.Html();
            Assert.DoesNotContain("/*DADOS*/", html);
            Assert.DoesNotContain("</script> 1", html);
            Assert.Contains(versoes[0].Id, html);
            Assert.Contains(GabaritoLiberado.MarcaDaPagina, html);

            var link = g.Link();
            Assert.StartsWith(GabaritoLiberado.PaginaPublica + "#", link);
            using var deflate = new System.IO.Compression.DeflateStream(
                new MemoryStream(System.Buffers.Text.Base64Url.DecodeFromChars(link[(link.IndexOf('#') + 1)..])), System.IO.Compression.CompressionMode.Decompress);
            Assert.Equal(g.Json(), new StreamReader(deflate).ReadToEnd());
        }
        finally { File.Delete(arquivo); }
    }

    /// <summary>Desenha a folha como uma foto reta, com as bolinhas pedidas preenchidas.</summary>
    static ImagemCinza Desenhar(VersaoProva v, IReadOnlyList<int?> marcadas)
    {
        const double k = 3, margem = 30;
        var layout = LayoutGabarito.Criar(v.Layout!);
        var img = new ImagemCinza((int)((LayoutGabarito.Largura + 2 * margem) * k), (int)((layout.Altura + 2 * margem) * k));
        Array.Fill(img.Pixels, (byte)235);
        void Ret(double x, double y, double w, double h)
        {
            for (int py = (int)Math.Round((y + margem) * k); py < (int)Math.Round((y + h + margem) * k); py++)
                for (int px = (int)Math.Round((x + margem) * k); px < (int)Math.Round((x + w + margem) * k); px++)
                    img.Pixels[py * img.Largura + px] = 25;
        }
        var t = LayoutGabarito.TamMarcador;
        foreach (var m in layout.Marcadores) Ret(m.X - t / 2, m.Y - t / 2, t, t);
        var matriz = LayoutGabarito.MatrizQr(v.CodigoQr!);
        var mod = layout.Qr.Largura / matriz.Count;
        for (int y = 0; y < matriz.Count; y++)
            for (int x = 0; x < matriz[y].Count; x++)
                if (matriz[y][x]) Ret(layout.Qr.X + x * mod, layout.Qr.Y + y * mod, mod, mod);
        for (int i = 0; i < marcadas.Count; i++)
            if (marcadas[i] is int a) Ret(layout.Bolhas[i, a].X - 4.5, layout.Bolhas[i, a].Y - 4.5, 9, 9);
        return img;
    }
}
