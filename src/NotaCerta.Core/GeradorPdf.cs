using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace NotaCerta.Core;

public static class GeradorPdf
{
    public const string NomeApp = "NotaCerta - gerador de provas | por Emanuel Lucas";

    const float MargemHorizontalCm = 1.6f, MargemVerticalCm = 1.2f;
    const float PontosPorCm = 72f / 2.54f;
    const float EspacoEntreColunas = 22;

    /// <summary>Largura útil da página A4 em pontos.</summary>
    static readonly float LarguraUtil = PageSizes.A4.Width - 2 * MargemHorizontalCm * PontosPorCm;

    /// <summary>Altura máxima de uma imagem de questão: maior que isso não caberia com o enunciado numa página.</summary>
    const float AlturaMaxImagem = 430;
    const float AlturaMaxCabecalho = 230;

    static GeradorPdf() => QuestPDF.Settings.License = LicenseType.Community;

    public static void Salvar(DadosProva dados, IReadOnlyList<VersaoProva> versoes, string caminho, bool previa = false) =>
        Criar(dados, versoes, previa).GeneratePdf(caminho);

    /// <param name="previa">Marca d'água "PRÉ-VISUALIZAÇÃO" em todas as páginas.</param>
    public static IDocument Criar(DadosProva dados, IReadOnlyList<VersaoProva> versoes, bool previa = false) =>
        Document.Create(doc =>
        {
            foreach (var versao in versoes)
                doc.Page(pagina => ComporVersao(pagina, dados, versao, previa));
        })
        .WithMetadata(new DocumentMetadata { Title = dados.Titulo, Creator = NomeApp, Producer = NomeApp });

    static void ComporVersao(PageDescriptor pagina, DadosProva dados, VersaoProva versao, bool previa)
    {
        var secao = "versao-" + versao.Id;
        var f = dados.Formatacao;

        pagina.Size(PageSizes.A4);
        pagina.MarginHorizontal(MargemHorizontalCm, Unit.Centimetre);
        pagina.MarginVertical(MargemVerticalCm, Unit.Centimetre);
        pagina.DefaultTextStyle(t => t.FontSize((float)f.TamanhoFonte).LineHeight(1.2f));

        if (previa)
            pagina.Foreground().AlignCenter().AlignMiddle().Rotate(-35)
                .Text("PRÉ-VISUALIZAÇÃO").FontSize(64).Bold().FontColor("#22FF0000");

        pagina.Header().Element(c => Cabecalho(c, dados, versao));
        pagina.Content().Section(secao).PaddingTop(10).Column(col =>
        {
            col.Spacing(10);
            if (versao.CodigoQr is not null && versao.Layout is not null)
            {
                // Respiro branco em volta do quadro ajuda a câmera a separá-lo do resto da página.
                // O quadro tem tamanhos fixos (não segue a fonte escolhida), senão a leitura por foto falharia.
                col.Item().PaddingVertical(4).AlignCenter().Element(c => QuadroGabarito(c, versao.Layout, versao.CodigoQr));
            }
            col.Item().AlignCenter().Text(t =>
            {
                t.Span("Código da prova: ").FontSize(9);
                t.Span(versao.Id).FontSize(9).Bold();
            });

            if (f.Colunas == 2)
            {
                var larguraColuna = (LarguraUtil - EspacoEntreColunas) / 2;
                col.Item().MultiColumn(m =>
                {
                    m.Columns(2);
                    m.Spacing(EspacoEntreColunas);
                    m.Spacer().AlignCenter().LineVertical(0.5f).LineColor(Colors.Grey.Lighten1);
                    m.Content().Element(c => ListaQuestoes(c, versao, f, larguraColuna));
                });
            }
            else
            {
                col.Item().Element(c => ListaQuestoes(c, versao, f, LarguraUtil));
            }
        });
        pagina.Footer().AlignCenter().Text(t =>
        {
            t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Darken1));
            t.Span($"Prova {versao.Id} · Página ");
            t.PageNumberWithinSection(secao);
            t.Span(" de ");
            t.TotalPagesWithinSection(secao);
        });
    }

    static void Cabecalho(IContainer c, DadosProva dados, VersaoProva versao)
    {
        c.Column(col =>
        {
            // Primeira página da versão: cabeçalho completo (ou a imagem anexada no lugar dele).
            if (dados.UsarCabecalhoAnexo && dados.CabecalhoAnexo is { } anexo)
            {
                col.Item().ShowOnce().Element(x => ImagemProporcional(x, anexo, LarguraUtil, AlturaMaxCabecalho));
            }
            else
            {
                col.Item().ShowOnce().Element(x => CabecalhoPadrao(x, dados));
            }

            // Páginas de continuação: identificação compacta, para não perder folhas soltas.
            col.Item().SkipOnce().Column(h =>
            {
                h.Item().BorderBottom(0.75f).PaddingBottom(3).Row(r =>
                {
                    var titulo = string.IsNullOrWhiteSpace(dados.Instituicao)
                        ? dados.Titulo.Trim()
                        : $"{dados.Instituicao.Trim()} · {dados.Titulo.Trim()}";
                    r.RelativeItem().Text(titulo).FontSize(9).SemiBold();
                    r.AutoItem().PaddingLeft(10).Text($"Prova {versao.Id}").FontSize(9).Bold();
                });
                h.Item().PaddingTop(6).Element(x => Campo(x, "Aluno(a)"));
            });
        });
    }

    static void CabecalhoPadrao(IContainer c, DadosProva dados)
    {
        c.Column(h =>
        {
            h.Item().Row(r =>
            {
                const float ladoLogo = 58;
                if (dados.Logo is not null)
                    r.ConstantItem(ladoLogo).Height(ladoLogo).AlignMiddle().AlignCenter().Image(dados.Logo).FitArea();

                r.RelativeItem().AlignMiddle().PaddingHorizontal(6).Column(t =>
                {
                    if (!string.IsNullOrWhiteSpace(dados.Instituicao))
                        t.Item().AlignCenter().Text(dados.Instituicao.Trim()).Bold().FontSize(14);
                    t.Item().AlignCenter().Text(dados.Titulo.Trim()).SemiBold().FontSize(12);
                });

                // Espaço simétrico mantém o título centralizado na página.
                if (dados.Logo is not null) r.ConstantItem(ladoLogo);
            });

            h.Item().PaddingTop(10).Row(r =>
            {
                r.RelativeItem(3).Element(x => Campo(x, "Curso"));
                r.ConstantItem(14);
                r.RelativeItem(2).Element(x => Campo(x, "Disciplina"));
            });
            h.Item().PaddingTop(6).Row(r =>
            {
                r.RelativeItem(3).Element(x => Campo(x, "Aluno(a)"));
                r.ConstantItem(14);
                r.RelativeItem(2).Element(x => Campo(x, "Data"));
            });
            h.Item().PaddingTop(6).Element(x => Campo(x, "Professor(a)/Tutor(a)"));
        });
    }

    static void Campo(IContainer c, string rotulo)
    {
        c.Row(r =>
        {
            r.AutoItem().AlignBottom().Text(rotulo + ":").FontSize(9.5f).SemiBold();
            r.RelativeItem().PaddingLeft(4).Height(15).BorderBottom(0.6f);
        });
    }

    /// <summary>Imagem centralizada, com a largura pedida, sem distorcer e sem passar da altura máxima.</summary>
    static void ImagemProporcional(IContainer c, byte[] imagem, float largura, float alturaMax)
    {
        var (w, h) = DimensoesImagem.Ler(imagem) ?? (4, 3);
        var altura = largura * h / w;
        if (altura > alturaMax)
        {
            largura *= alturaMax / altura;
            altura = alturaMax;
        }
        c.AlignCenter().Width(largura).Height(altura).Image(imagem).FitArea();
    }

    /// <summary>Desenha o quadro exatamente como <see cref="LayoutGabarito"/> descreve.</summary>
    static void QuadroGabarito(IContainer c, InfoLayout info, string codigoQr)
    {
        var layout = LayoutGabarito.Criar(info);
        c.Width((float)LayoutGabarito.Largura).Height((float)layout.Altura).Layers(camadas =>
        {
            camadas.PrimaryLayer().Svg(layout.Svg(codigoQr));
            foreach (var t in layout.Textos)
            {
                camadas.Layer()
                    .TranslateX((float)t.Area.X).TranslateY((float)t.Area.Y)
                    .Width((float)t.Area.Largura).Height((float)t.Area.Altura)
                    .AlignMiddle()
                    .Element(x => t.Alinhamento switch
                    {
                        AlinhamentoTexto.Centro => x.AlignCenter(),
                        AlinhamentoTexto.Direita => x.AlignRight(),
                        _ => x.AlignLeft(),
                    })
                    .Text(texto =>
                    {
                        var span = texto.Span(t.Texto).FontSize(t.Tamanho).FontColor(t.Cor).LineHeight(1);
                        if (t.Negrito) span.Bold();
                        if (t.Italico) span.Italic();
                    });
            }
        });
    }

    static (float EntreQuestoes, float Interno) Espacos(Formatacao f)
    {
        var escala = (float)f.TamanhoFonte / 10.5f;
        var (q, i) = f.Espacamento switch
        {
            Espacamento.Compacto => (6f, 1.5f),
            Espacamento.Amplo => (18f, 6f),
            _ => (11f, 3f),
        };
        return (q * escala, i * escala);
    }

    static void ListaQuestoes(IContainer c, VersaoProva versao, Formatacao f, float larguraColuna)
    {
        var (entre, _) = Espacos(f);
        var caixa = f.QuestoesEmCaixa;
        // Dentro da caixa sobra menos largura para texto e imagem.
        var larguraTexto = caixa ? larguraColuna - 2 * 7 - 1.5f : larguraColuna;

        c.Column(col =>
        {
            col.Spacing(entre);
            var primeiraAberta = true;
            var primeira = true;
            foreach (var questao in versao.Questoes)
            {
                if (questao.Tipo == TipoQuestao.Aberta && primeiraAberta)
                {
                    primeiraAberta = false;
                    if (versao.Questoes.Any(q => q.Tipo == TipoQuestao.Objetiva))
                    {
                        col.Item().PaddingTop(6).BorderBottom(0.75f).PaddingBottom(2)
                            .Text("Questões discursivas").Bold().FontSize((float)f.TamanhoFonte + 0.5f);
                        primeira = true;
                    }
                }

                var item = col.Item();
                if (f.LinhaEntreQuestoes && !primeira && !caixa)
                    item = item.BorderTop(0.5f).BorderColor(Colors.Grey.Lighten1).PaddingTop(entre * 0.6f);
                primeira = false;

                item.Element(x =>
                {
                    // Mantém enunciado, imagem e alternativas juntos quando cabem numa página/coluna;
                    // uma questão maior que a página ainda pode ser dividida.
                    var bloco = x.PreventPageBreak();
                    if (caixa) bloco = bloco.Border(0.75f).BorderColor(Colors.Grey.Darken1).Padding(7);
                    if (questao.Tipo == TipoQuestao.Aberta) ComporAberta(bloco, questao, f, larguraTexto);
                    else ComporObjetiva(bloco, questao, f, larguraTexto);
                });
            }
        });
    }

    static void Enunciado(ColumnDescriptor col, QuestaoEmbaralhada q, float larguraTexto)
    {
        col.Item().Text(t =>
        {
            t.Span($"{q.Numero}. ").Bold();
            t.Span(q.Enunciado);
        });
        if (q.Imagem is not null)
            col.Item().PaddingVertical(2)
                .Element(x => ImagemProporcional(x, q.Imagem, larguraTexto * q.LarguraImagem / 100f, AlturaMaxImagem));
    }

    static void ComporObjetiva(IContainer c, QuestaoEmbaralhada q, Formatacao f, float larguraTexto)
    {
        var (_, interno) = Espacos(f);
        var fonte = (float)f.TamanhoFonte;
        var recuo = fonte * 1.3f;
        var larguraLetra = fonte * 1.8f;

        c.Column(col =>
        {
            col.Spacing(interno);
            Enunciado(col, q, larguraTexto);

            var disposicao = f.Alternativas == DisposicaoAlternativas.Automatica
                ? EscolherDisposicao(q.Alternativas, fonte, larguraTexto - recuo)
                : f.Alternativas;

            switch (disposicao)
            {
                case DisposicaoAlternativas.EmLinha:
                    col.Item().PaddingLeft(recuo).Inlined(linha =>
                    {
                        linha.HorizontalSpacing(fonte * 2);
                        linha.VerticalSpacing(interno);
                        for (int i = 0; i < q.Alternativas.Count; i++)
                        {
                            var (letra, texto) = (Letras.De(i), q.Alternativas[i]);
                            linha.Item().Text(t =>
                            {
                                t.Span($"{letra}) ").SemiBold();
                                t.Span(texto);
                            });
                        }
                    });
                    break;

                case DisposicaoAlternativas.DuasColunas:
                    col.Item().PaddingLeft(recuo).Table(tabela =>
                    {
                        tabela.ColumnsDefinition(d => { d.RelativeColumn(); d.RelativeColumn(); });
                        for (int i = 0; i < q.Alternativas.Count; i++)
                        {
                            var (letra, texto) = (Letras.De(i), q.Alternativas[i]);
                            tabela.Cell().PaddingBottom(interno).PaddingRight(8)
                                .Element(x => Alternativa(x, letra, texto, larguraLetra));
                        }
                    });
                    break;

                default:
                    for (int i = 0; i < q.Alternativas.Count; i++)
                    {
                        var (letra, texto) = (Letras.De(i), q.Alternativas[i]);
                        col.Item().PaddingLeft(recuo).Element(x => Alternativa(x, letra, texto, larguraLetra));
                    }
                    break;
            }
        });
    }

    static void Alternativa(IContainer c, char letra, string texto, float larguraLetra) =>
        c.Row(r =>
        {
            r.ConstantItem(larguraLetra).Text($"{letra})").SemiBold();
            r.RelativeItem().Text(texto);
        });

    /// <summary>
    /// Escolha automática: tudo numa linha se couber, duas colunas se cada alternativa couber em meia
    /// largura, senão uma embaixo da outra. A largura do texto é estimada (meio "em" por caractere).
    /// </summary>
    public static DisposicaoAlternativas EscolherDisposicao(IReadOnlyList<string> alternativas, float fonte, float largura)
    {
        var porLinha = largura / (fonte * 0.5f);
        if (alternativas.Any(a => a.Contains('\n'))) return DisposicaoAlternativas.Lista;
        var total = alternativas.Sum(a => a.Length + 3 + 4); // "A) " + espaço entre alternativas
        // Folga de 20%: a estimativa é aproximada e uma linha que quase não cabe quebraria de forma irregular.
        if (total <= porLinha * 0.8f) return DisposicaoAlternativas.EmLinha;
        var maior = alternativas.Max(a => a.Length + 3);
        if (maior <= porLinha / 2 - 3) return DisposicaoAlternativas.DuasColunas;
        return DisposicaoAlternativas.Lista;
    }

    static void ComporAberta(IContainer c, QuestaoEmbaralhada q, Formatacao f, float larguraTexto)
    {
        var alturaLinha = Math.Max(18f, (float)f.TamanhoFonte * 2f);
        c.Column(col =>
        {
            col.Spacing(2);
            Enunciado(col, q, larguraTexto);
            for (int i = 0; i < q.LinhasResposta; i++)
                col.Item().Height(alturaLinha).BorderBottom(0.5f).BorderColor(Colors.Grey.Medium);
        });
    }
}
