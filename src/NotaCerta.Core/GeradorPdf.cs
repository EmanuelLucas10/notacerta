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
                    m.Content().Element(c => ListaQuestoes(c, versao, f, larguraColuna, dados.UsarValores));
                });
            }
            else
            {
                col.Item().Element(c => ListaQuestoes(c, versao, f, LarguraUtil, dados.UsarValores));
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
                if (dados.UsarValores)
                    col.Item().ShowOnce().PaddingTop(4).AlignRight().Text("Valor total: " + Pontos(dados.ValorTotal)).FontSize(9.5f).SemiBold();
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
            h.Item().PaddingTop(6).Row(r =>
            {
                r.RelativeItem(3).Element(x => Campo(x, "Professor(a)/Tutor(a)"));
                if (!dados.UsarValores) return;
                r.ConstantItem(14);
                r.RelativeItem(2).AlignBottom().Text("Valor total: " + Pontos(dados.ValorTotal)).FontSize(9.5f).SemiBold();
            });
        });
    }

    /// <summary>"1,5 ponto", "2 pontos".</summary>
    public static string Pontos(double valor) =>
        valor.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("pt-BR")) + (valor < 2 ? " ponto" : " pontos");

    static void Campo(IContainer c, string rotulo)
    {
        c.Row(r =>
        {
            r.AutoItem().AlignBottom().Text(rotulo + ":").FontSize(9.5f).SemiBold();
            r.RelativeItem().PaddingLeft(4).Height(15).BorderBottom(0.6f);
        });
    }

    /// <summary>Gabarito de todas as versões, para entregar aos alunos depois da prova.</summary>
    public static void SalvarGabarito(GabaritoLiberado gabarito, string caminho) =>
        Document.Create(doc => doc.Page(pagina =>
        {
            pagina.Size(PageSizes.A4);
            pagina.Margin(1.6f, Unit.Centimetre);
            pagina.DefaultTextStyle(t => t.FontSize(10));
            pagina.Header().PaddingBottom(10).Column(col =>
            {
                col.Item().Text("Gabarito — " + gabarito.Titulo).FontSize(15).Bold();
                col.Item().Text("Procure o código impresso na sua prova (em “Código da prova” e no rodapé de cada página).").FontSize(9.5f).FontColor(Colors.Grey.Darken2);
            });
            pagina.Content().Column(col =>
            {
                col.Spacing(8);
                foreach (var v in gabarito.Versoes.OrderBy(v => v.IdProva, StringComparer.Ordinal))
                    col.Item().ShowEntire().Border(0.5f).BorderColor(Colors.Grey.Medium).Padding(6).Row(r =>
                    {
                        r.ConstantItem(74).Text(v.IdProva).Bold().FontSize(11);
                        r.RelativeItem().Text(t =>
                        {
                            foreach (var (numero, respostas, valor) in GabaritoLiberado.Questoes(v))
                            {
                                t.Span($"{numero}\u00A0").FontColor(Colors.Grey.Darken1);
                                t.Span(respostas).Bold();
                                if (valor is double p) t.Span($"\u00A0({p.ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("pt-BR"))})").FontSize(8).FontColor(Colors.Grey.Darken1);
                                t.Span("    ");
                            }
                        });
                    });
                col.Item().Text("Em verdadeiro ou falso, as letras seguem a ordem dos itens a, b, c…" +
                                (gabarito.Versoes.Any(v => v.Valores is not null) ? " Entre parênteses, os pontos da questão." : ""))
                    .FontSize(8.5f).FontColor(Colors.Grey.Darken1);
            });
            pagina.Footer().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(s => s.FontSize(8).FontColor(Colors.Grey.Darken1));
                t.CurrentPageNumber();
                t.Span(" de ");
                t.TotalPages();
            });
        })).WithMetadata(new DocumentMetadata { Title = "Gabarito — " + gabarito.Titulo, Creator = NomeApp, Producer = NomeApp }).GeneratePdf(caminho);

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

    static void ListaQuestoes(IContainer c, VersaoProva versao, Formatacao f, float larguraColuna, bool comValor)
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
                    if (versao.Questoes.Any(q => q.Tipo != TipoQuestao.Aberta))
                    {
                        col.Item().EnsureSpace(90).PaddingTop(6).BorderBottom(0.75f).PaddingBottom(2)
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
                    switch (questao.Tipo)
                    {
                        case TipoQuestao.Aberta: ComporAberta(bloco, questao, f, larguraTexto, comValor); break;
                        case TipoQuestao.VerdadeiroFalso: ComporVerdadeiroFalso(bloco, questao, f, larguraTexto, comValor); break;
                        default: ComporObjetiva(bloco, questao, f, larguraTexto, comValor); break;
                    }
                });
            }
        });
    }

    /// <summary>
    /// Onde o QuestPDF centraliza um elemento na linha de texto, em pontos acima da linha de base. É fixo: ele usa
    /// a fonte padrão dele (12 pt), seja qual for a do texto. Medido com a versão 2025.12.4.
    /// </summary>
    const double MeioDaLinha = 5.55;

    /// <summary>Escreve um texto com negrito, itálico, índices e equações (ver <see cref="TextoRico"/>).</summary>
    static void Escrever(TextDescriptor t, string texto, float fonte, float larguraMax)
    {
        foreach (var trecho in TextoRico.Ler(texto))
        {
            if (trecho.Equacao && Equacao.Desenhar(trecho.Texto) is { } equacao)
            {
                var escala = Math.Min(1, larguraMax / (equacao.Largura * fonte)); // equação maior que a linha encolhe
                var (svg, largura, altura) = equacao.Svg(fonte * escala, MeioDaLinha / (fonte * escala));
                t.Element(e => e.Width((float)largura).Height((float)altura).Svg(svg), TextInjectedElementAlignment.Middle);
                continue;
            }
            var span = t.Span(trecho.Texto);
            if (trecho.Negrito) span.Bold();
            if (trecho.Italico) span.Italic();
            if (trecho.Sublinhado) span.Underline();
            // Entrelinha menor no índice e no expoente, senão a linha deles fica mais alta que as outras.
            if (trecho.Posicao == PosicaoTexto.Subscrito) span.Subscript().LineHeight(EntrelinhaIndice);
            if (trecho.Posicao == PosicaoTexto.Sobrescrito) span.Superscript().LineHeight(EntrelinhaIndice);
        }
    }

    const float EntrelinhaIndice = 0.6f;

    /// <summary>Letra da alternativa, na mesma altura do texto dela mesmo quando ele começa com algo alto (uma fração).</summary>
    static void LetraAlternativa(IContainer c, string letra, string texto, float fonte, float larguraMax) =>
        c.Text(t =>
        {
            t.Span(letra).SemiBold();
            var altura = TextoRico.Equacoes(texto).Select(Equacao.Desenhar).OfType<EquacaoDesenhada>()
                .Select(e => (Fonte: fonte * Math.Min(1, larguraMax / (e.Largura * fonte)), Eq: e)).Select(x => x.Eq.Svg(x.Fonte, MeioDaLinha / x.Fonte).Altura).DefaultIfEmpty(0).Max();
            // O mesmo para índices e expoentes: uma marca invisível deixa as duas linhas com a mesma altura.
            foreach (var trecho in TextoRico.Ler(texto))
            {
                if (trecho.Posicao == PosicaoTexto.Subscrito) t.Span("\u200B").Subscript().LineHeight(EntrelinhaIndice);
                if (trecho.Posicao == PosicaoTexto.Sobrescrito) t.Span("\u200B").Superscript().LineHeight(EntrelinhaIndice);
            }
            if (altura > 0) t.Element(e => e.Width(0.1f).Height((float)altura), TextInjectedElementAlignment.Middle);
        });

    static void Enunciado(ColumnDescriptor col, QuestaoEmbaralhada q, float fonte, float larguraTexto, bool comValor)
    {
        col.Item().Text(t =>
        {
            t.Span($"{q.Numero}. ").Bold();
            if (comValor) t.Span($"({Pontos(q.Valor)}) ").SemiBold();
            Escrever(t, q.Enunciado, fonte, larguraTexto);
        });
        if (q.Imagem is not null)
            col.Item().PaddingVertical(2)
                .Element(x => ImagemProporcional(x, q.Imagem, larguraTexto * q.LarguraImagem / 100f, AlturaMaxImagem));
    }

    static void ComporObjetiva(IContainer c, QuestaoEmbaralhada q, Formatacao f, float larguraTexto, bool comValor)
    {
        var (_, interno) = Espacos(f);
        var fonte = (float)f.TamanhoFonte;
        var recuo = fonte * 1.3f;
        var larguraLetra = fonte * 1.8f;

        c.Column(col =>
        {
            col.Spacing(interno);
            Enunciado(col, q, fonte, larguraTexto, comValor);

            var largura = larguraTexto - recuo;
            var imagens = q.ImagensAlternativas;
            var alturaImagem = AlturaImagemAlternativa(q.TamanhoImagensAlternativas) * fonte / 10.5f;
            // Cinco imagens uma embaixo da outra tomariam quase a página: com imagem, "uma por linha" também é automático.
            var disposicao = imagens.Count > 0 && f.Alternativas is (DisposicaoAlternativas.Automatica or DisposicaoAlternativas.Lista)
                    ? EscolherDisposicaoComImagens(q, fonte, largura, larguraLetra, alturaImagem)
                : f.Alternativas == DisposicaoAlternativas.Automatica ? EscolherDisposicao(q.Alternativas, fonte, largura)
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
                            var (letra, texto, imagem) = (Letras.De(i), q.Alternativas[i], imagens.ElementAtOrDefault(i));
                            if (imagem is not null)
                            {
                                linha.Item().Width(Math.Min(largura, larguraLetra + LarguraComImagem(texto, imagem, fonte, alturaImagem)))
                                    .Element(x => Alternativa(x, letra, texto, imagem, fonte, largura, larguraLetra, alturaImagem));
                                continue;
                            }
                            linha.Item().Text(t =>
                            {
                                t.Span($"{letra}) ").SemiBold();
                                Escrever(t, texto, fonte, largura - larguraLetra);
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
                            var (letra, texto, imagem) = (Letras.De(i), q.Alternativas[i], imagens.ElementAtOrDefault(i));
                            tabela.Cell().PaddingBottom(interno).PaddingRight(8)
                                .Element(x => Alternativa(x, letra, texto, imagem, fonte, largura / 2 - 8, larguraLetra, alturaImagem));
                        }
                    });
                    break;

                default:
                    for (int i = 0; i < q.Alternativas.Count; i++)
                    {
                        var (letra, texto, imagem) = (Letras.De(i), q.Alternativas[i], imagens.ElementAtOrDefault(i));
                        col.Item().PaddingLeft(recuo).Element(x => Alternativa(x, letra, texto, imagem, fonte, largura, larguraLetra, alturaImagem));
                    }
                    break;
            }
        });
    }

    /// <param name="largura">Largura disponível para a letra e o conteúdo juntos.</param>
    static void Alternativa(IContainer c, char letra, string texto, byte[]? imagem, float fonte, float largura, float larguraLetra, float alturaImagem) =>
        c.Row(r =>
        {
            largura -= larguraLetra;
            r.ConstantItem(larguraLetra).Element(x => LetraAlternativa(x, $"{letra})", texto, fonte, largura));
            r.RelativeItem().Column(col =>
            {
                col.Spacing(2);
                if (texto.Length > 0) col.Item().Text(t => Escrever(t, texto, fonte, largura));
                if (imagem is null) return;
                var (w, h) = DimensoesImagem.Ler(imagem) ?? (4, 3);
                var escala = Math.Min(alturaImagem / h, largura / w);
                col.Item().Width(w * escala).Height(h * escala).Image(imagem).FitArea();
            });
        });

    static float AlturaImagemAlternativa(TamanhoImagens tamanho) => tamanho switch
    {
        TamanhoImagens.Pequena => 45,
        TamanhoImagens.Grande => 130,
        _ => 80,
    };

    /// <summary>Largura do conteúdo de uma alternativa com imagem, sem limite de coluna.</summary>
    static float LarguraComImagem(string texto, byte[]? imagem, float fonte, float alturaImagem)
    {
        var doTexto = (float)TextoRico.LarguraEmCaracteres(texto) * fonte * 0.55f;
        if (imagem is null) return doTexto;
        var (w, h) = DimensoesImagem.Ler(imagem) ?? (4, 3);
        // O texto é a legenda da imagem: se for mais largo que ela, quebra em linhas até o dobro.
        var daImagem = alturaImagem * w / h;
        return Math.Max(daImagem, Math.Min(doTexto, daImagem * 2)) + 1;
    }

    static DisposicaoAlternativas EscolherDisposicaoComImagens(QuestaoEmbaralhada q, float fonte, float largura, float larguraLetra, float alturaImagem)
    {
        var larguras = q.Alternativas.Select((a, i) => larguraLetra + LarguraComImagem(a, q.ImagensAlternativas[i], fonte, alturaImagem)).ToArray();
        if (larguras.Sum() + fonte * 2 * (larguras.Length - 1) <= largura) return DisposicaoAlternativas.EmLinha;
        return larguras.Max() <= largura / 2 - 8 ? DisposicaoAlternativas.DuasColunas : DisposicaoAlternativas.Lista;
    }

    static void ComporVerdadeiroFalso(IContainer c, QuestaoEmbaralhada q, Formatacao f, float larguraTexto, bool comValor)
    {
        var (_, interno) = Espacos(f);
        var fonte = (float)f.TamanhoFonte;
        float recuo = fonte * 1.3f, larguraLetra = fonte * 1.6f, larguraParenteses = fonte * 2.2f;
        c.Column(col =>
        {
            col.Spacing(interno);
            Enunciado(col, q, fonte, larguraTexto, comValor);
            for (int i = 0; i < q.Itens.Count; i++)
            {
                var (letra, texto) = (Letras.DeItem(i), q.Itens[i].Texto.Trim());
                col.Item().PaddingLeft(recuo).Row(r =>
                {
                    var largura = larguraTexto - recuo - larguraLetra - larguraParenteses;
                    r.ConstantItem(larguraLetra).Element(x => LetraAlternativa(x, $"{letra})", texto, fonte, largura));
                    r.ConstantItem(larguraParenteses).Element(x => LetraAlternativa(x, "(\u00A0\u00A0\u00A0\u00A0)", texto, fonte, largura));
                    r.RelativeItem().Text(t => Escrever(t, texto, fonte, largura));
                });
            }
        });
    }

    /// <summary>
    /// Escolha automática: tudo numa linha se couber, duas colunas se cada alternativa couber em meia
    /// largura, senão uma embaixo da outra. A largura do texto é estimada (meio "em" por caractere).
    /// </summary>
    public static DisposicaoAlternativas EscolherDisposicao(IReadOnlyList<string> alternativas, float fonte, float largura)
    {
        var porLinha = largura / (fonte * 0.5f);
        if (alternativas.Any(a => a.Contains('\n'))) return DisposicaoAlternativas.Lista;
        var total = alternativas.Sum(a => TextoRico.LarguraEmCaracteres(a) + 3 + 4); // "A) " + espaço entre alternativas
        // Folga de 20%: a estimativa é aproximada e uma linha que quase não cabe quebraria de forma irregular.
        if (total <= porLinha * 0.8f) return DisposicaoAlternativas.EmLinha;
        var maior = alternativas.Max(a => TextoRico.LarguraEmCaracteres(a) + 3);
        if (maior <= porLinha / 2 - 3) return DisposicaoAlternativas.DuasColunas;
        return DisposicaoAlternativas.Lista;
    }

    static void ComporAberta(IContainer c, QuestaoEmbaralhada q, Formatacao f, float larguraTexto, bool comValor)
    {
        var alturaLinha = Math.Max(18f, (float)f.TamanhoFonte * 2f);
        c.Column(col =>
        {
            col.Spacing(2);
            Enunciado(col, q, (float)f.TamanhoFonte, larguraTexto, comValor);
            for (int i = 0; i < q.LinhasResposta; i++)
                col.Item().Height(alturaLinha).BorderBottom(0.5f).BorderColor(Colors.Grey.Medium);
        });
    }
}
