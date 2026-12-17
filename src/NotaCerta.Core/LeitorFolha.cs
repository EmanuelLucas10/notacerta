namespace NotaCerta.Core;

/// <summary>Até onde a leitura chegou antes de falhar (para orientar quem está com a câmera).</summary>
public enum EtapaLeitura { Qr, CodigoInvalido, Marcadores, Contraste }

public sealed class LeituraFolhaException(string mensagem, EtapaLeitura etapa = EtapaLeitura.Qr) : Exception(mensagem)
{
    public EtapaLeitura Etapa { get; } = etapa;
}

public enum SituacaoMarcacao { Marcada, EmBranco, Multipla }

public sealed record MarcacaoLida(SituacaoMarcacao Situacao, int? Alternativa, double[] Preenchimento);

/// <summary>Resultado da leitura óptica de uma foto da folha de respostas.</summary>
public sealed record LeituraFolha(
    string CodigoQr,
    string IdProva,
    LayoutGabarito Layout,
    IReadOnlyList<MarcacaoLida> Marcacoes,
    string? Matricula,
    Homografia LayoutParaImagem)
{
    public IReadOnlyList<int?> Alternativas => Marcacoes.Select(m => m.Situacao == SituacaoMarcacao.Marcada ? m.Alternativa : null).ToArray();
    /// <summary>Uma letra por linha do gabarito (A–E, ou V e F), "*" para mais de uma marca e "-" para em branco.</summary>
    public string RespostasLidas => new(Marcacoes.Select((m, i) => m.Situacao switch
    {
        SituacaoMarcacao.Marcada => Layout.Info.Linha(i).Letra(m.Alternativa!.Value),
        SituacaoMarcacao.Multipla => '*',
        _ => '-',
    }).ToArray());

    public IReadOnlyList<bool> Anuladas => Marcacoes.Select(m => m.Situacao == SituacaoMarcacao.Multipla).ToArray();
}

/// <summary>
/// Leitura óptica da folha: acha o QR, usa-o para prever onde estão os quatro marcadores dos cantos,
/// localiza cada marcador e, com eles, mapeia o layout para a foto (corrigindo perspectiva e rotação).
/// Por fim mede o preenchimento de cada bolinha.
/// </summary>
public static class LeitorFolha
{
    /// <summary>Preenchimento mínimo (0 = papel, 1 = tinta) para considerar uma bolinha marcada.</summary>
    public const double LimiarMarcada = 0.38;

    public static LeituraFolha Ler(ImagemCinza imagem)
    {
        var qr = LeitorQr.Localizar(imagem)
            ?? throw new LeituraFolhaException("QR Code não encontrado. Fotografe o quadro do gabarito inteiro, bem iluminado e em foco.");

        string id;
        InfoLayout info;
        try
        {
            (id, info) = GabaritoCrypto.LerCabecalho(qr.Texto);
        }
        catch (GabaritoInvalidoException ex)
        {
            throw new LeituraFolhaException(ex.Message, EtapaLeitura.CodigoInvalido);
        }

        var layout = LayoutGabarito.Criar(info);
        var modulos = LayoutGabarito.MatrizQr(qr.Texto).Count;
        var localizadores = layout.CentrosLocalizadoresQr(modulos);
        var afim = Homografia.DeTresPontos(localizadores, [qr.InferiorEsquerdo, qr.SuperiorEsquerdo, qr.SuperiorDireito]);

        // Localiza os marcadores a partir da previsão afim, do mais próximo ao mais distante do QR,
        // refinando a previsão dos seguintes com os já encontrados.
        var achados = new Ponto?[4];
        var centroQr = afim.Aplicar(layout.Qr.Centro);
        // O QR tem quadrados pretos parecidos com os marcadores; a busca nunca aceita uma mancha dentro dele.
        var rq = layout.Qr;
        Ponto[] areaQr = [afim.Aplicar(new(rq.X - 2, rq.Y - 2)), afim.Aplicar(new(rq.X + rq.Largura + 2, rq.Y - 2)),
                          afim.Aplicar(new(rq.X + rq.Largura + 2, rq.Y + rq.Altura + 2)), afim.Aplicar(new(rq.X - 2, rq.Y + rq.Altura + 2))];
        var ordem = Enumerable.Range(0, 4).OrderBy(i => afim.Aplicar(layout.Marcadores[i]).Distancia(centroQr)).ToArray();
        string[] nomes = ["superior esquerdo", "superior direito", "inferior direito", "inferior esquerdo"];
        var previsor = afim;
        foreach (var i in ordem)
        {
            var previsto = previsor.Aplicar(layout.Marcadores[i]);
            var lado = LayoutGabarito.TamMarcador * previsor.Escala(layout.Marcadores[i]);
            achados[i] = AcharMarcador(imagem, previsto, lado, Math.Max(3 * lado, 0.12 * previsto.Distancia(centroQr)), areaQr)
                ?? throw new LeituraFolhaException($"Marcador do canto {nomes[i]} do gabarito não encontrado. " +
                                                   "Enquadre o quadro inteiro, com os quatro quadrados pretos visíveis.", EtapaLeitura.Marcadores);
            previsor = Refinar(afim, layout, achados) ?? previsor;
        }

        var h = Homografia.DeQuatroPontos(layout.Marcadores, achados.Select(p => p!.Value).ToArray());
        var (papel, tinta) = NiveisDeReferencia(imagem, layout, h, achados);
        if (papel - tinta < 40)
            throw new LeituraFolhaException("Contraste insuficiente. Tire a foto com mais luz e sem sombra sobre a folha.", EtapaLeitura.Contraste);

        var marcacoes = new MarcacaoLida[info.Linhas];
        for (int q = 0; q < info.Linhas; q++)
        {
            var fills = new double[info.Linha(q).Bolhas];
            for (int a = 0; a < fills.Length; a++)
                fills[a] = Preenchimento(imagem, h, layout.Bolhas[q, a], papel, tinta);
            marcacoes[q] = Classificar(fills);
        }

        string? matricula = null;
        if (info.Digitos > 0)
        {
            var digitos = new char[info.Digitos];
            for (int d = 0; d < info.Digitos; d++)
            {
                var fills = new double[10];
                for (int v = 0; v < 10; v++)
                    fills[v] = Preenchimento(imagem, h, layout.BolhasMatricula[d, v], papel, tinta);
                var m = Classificar(fills);
                digitos[d] = m.Situacao == SituacaoMarcacao.Marcada ? (char)('0' + m.Alternativa!.Value) : '?';
            }
            matricula = digitos.All(c => c == '?') ? null : new string(digitos);
        }

        return new LeituraFolha(qr.Texto, id, layout, marcacoes, matricula, h);
    }

    /// <summary>Decide entre marcada, em branco ou múltipla a partir do preenchimento de cada bolinha.</summary>
    public static MarcacaoLida Classificar(double[] fills)
    {
        var max = fills.Max();
        if (max < LimiarMarcada) return new MarcacaoLida(SituacaoMarcacao.EmBranco, null, fills);
        var candidatas = Enumerable.Range(0, fills.Length)
            .Where(i => fills[i] >= LimiarMarcada && fills[i] >= 0.6 * max)
            .ToArray();
        return candidatas.Length > 1
            ? new MarcacaoLida(SituacaoMarcacao.Multipla, null, fills)
            : new MarcacaoLida(SituacaoMarcacao.Marcada, Array.IndexOf(fills, max), fills);
    }

    /// <summary>Com 3 ou mais marcadores achados, faz uma previsão melhor que a afim do QR.</summary>
    static Homografia? Refinar(Homografia afim, LayoutGabarito layout, Ponto?[] achados)
    {
        var idx = Enumerable.Range(0, 4).Where(i => achados[i] is not null).ToArray();
        if (idx.Length < 3) return null;
        if (idx.Length == 4) return Homografia.DeQuatroPontos(layout.Marcadores, achados.Select(p => p!.Value).ToArray());
        try
        {
            return Homografia.DeTresPontos(idx.Select(i => layout.Marcadores[i]).ToArray(), idx.Select(i => achados[i]!.Value).ToArray());
        }
        catch (InvalidOperationException)
        {
            return afim;
        }
    }

    /// <summary>
    /// Procura, numa janela em volta do ponto previsto, uma mancha escura quadrada e cheia do tamanho
    /// esperado. Devolve o centro de massa dela.
    /// </summary>
    static Ponto? AcharMarcador(ImagemCinza img, Ponto previsto, double lado, double raio, Ponto[] proibida)
    {
        int x0 = Math.Max(0, (int)(previsto.X - raio)), x1 = Math.Min(img.Largura - 1, (int)(previsto.X + raio));
        int y0 = Math.Max(0, (int)(previsto.Y - raio)), y1 = Math.Min(img.Altura - 1, (int)(previsto.Y + raio));
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        if (w < 4 || h < 4) return null;

        var janela = new byte[w * h];
        for (int y = 0; y < h; y++)
            Array.Copy(img.Pixels, (y0 + y) * img.Largura + x0, janela, y * w, w);
        var fora = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                fora[y * w + x] = !DentroDoQuadrilatero(proibida, x0 + x, y0 + y);

        // 1ª tentativa: limiar único (Otsu) na imagem como veio. Resolve a maioria das fotos.
        var limiar = Otsu(img, x0, y0, w, h);
        var escuro = new bool[w * h];
        for (int i = 0; i < escuro.Length; i++) escuro[i] = fora[i] && janela[i] < limiar;
        var achado = ProcurarMancha(escuro, w, h, x0, y0, lado, previsto);
        if (achado is not null) return achado;

        // Realce de contraste: divide cada pixel pelo nível do papel em volta dele. Sombra, pouca luz,
        // reflexo e impressão desbotada deixam de importar; sobra só "mais escuro que o papel ao lado".
        // Dois jeitos de estimar o papel: o fechamento morfológico acompanha bordas nítidas de sombra;
        // o máximo suavizado lida melhor com quadrado desbotado ou com brilho em cima.
        var r = Math.Max(2, (int)Math.Ceiling(lado * 0.85));
        var dilatada = FiltroJanela(janela, w, h, r, maximo: true);
        byte[][] fundos = [FiltroJanela(dilatada, w, h, r, maximo: false), MediaJanela(dilatada, w, h, r)];
        foreach (var fundo in fundos)
            foreach (var fracao in (ReadOnlySpan<double>)[0.5, 0.35, 0.65, 0.8])
            {
                for (int i = 0; i < escuro.Length; i++)
                    escuro[i] = fora[i] && fundo[i] >= 25 && janela[i] < fracao * fundo[i];
                achado = ProcurarMancha(escuro, w, h, x0, y0, lado, previsto);
                if (achado is not null) return achado;
            }
        return null;
    }

    /// <summary>O ponto está dentro do quadrilátero convexo (em qualquer sentido de giro)?</summary>
    static bool DentroDoQuadrilatero(Ponto[] p, double x, double y)
    {
        int positivos = 0, negativos = 0;
        for (int i = 0; i < p.Length; i++)
        {
            var a = p[i];
            var b = p[(i + 1) % p.Length];
            var cruz = (b.X - a.X) * (y - a.Y) - (b.Y - a.Y) * (x - a.X);
            if (cruz > 0) positivos++;
            else if (cruz < 0) negativos++;
        }
        return positivos == 0 || negativos == 0;
    }

    /// <summary>Máximo (dilatação) ou mínimo (erosão) numa janela quadrada de raio <paramref name="r"/>, em O(n).</summary>
    static byte[] FiltroJanela(byte[] origem, int w, int h, int r, bool maximo)
    {
        var tmp = new byte[origem.Length];
        var saida = new byte[origem.Length];
        var linha = new byte[Math.Max(w, h)];
        var res = new byte[Math.Max(w, h)];
        for (int y = 0; y < h; y++)
        {
            Array.Copy(origem, y * w, linha, 0, w);
            Filtro1D(linha, res, w, r, maximo);
            Array.Copy(res, 0, tmp, y * w, w);
        }
        for (int x = 0; x < w; x++)
        {
            for (int y = 0; y < h; y++) linha[y] = tmp[y * w + x];
            Filtro1D(linha, res, h, r, maximo);
            for (int y = 0; y < h; y++) saida[y * w + x] = res[y];
        }
        return saida;
    }

    /// <summary>Máximo/mínimo deslizante com fila monotônica.</summary>
    static void Filtro1D(byte[] v, byte[] saida, int n, int r, bool maximo)
    {
        var fila = new int[n];
        int ini = 0, fim = 0, proximo = 0;
        for (int i = 0; i < n; i++)
        {
            var limite = Math.Min(n - 1, i + r);
            for (; proximo <= limite; proximo++)
            {
                while (fim > ini && (maximo ? v[fila[fim - 1]] <= v[proximo] : v[fila[fim - 1]] >= v[proximo])) fim--;
                fila[fim++] = proximo;
            }
            while (fila[ini] < i - r) ini++;
            saida[i] = v[fila[ini]];
        }
    }

    /// <summary>Média numa janela quadrada de raio <paramref name="r"/> (somas acumuladas).</summary>
    static byte[] MediaJanela(byte[] origem, int w, int h, int r)
    {
        var integral = new long[(w + 1) * (h + 1)];
        for (int y = 0; y < h; y++)
        {
            long acc = 0;
            for (int x = 0; x < w; x++)
            {
                acc += origem[y * w + x];
                integral[(y + 1) * (w + 1) + x + 1] = integral[y * (w + 1) + x + 1] + acc;
            }
        }
        var saida = new byte[origem.Length];
        for (int y = 0; y < h; y++)
        {
            int ya = Math.Max(0, y - r), yb = Math.Min(h, y + r + 1);
            for (int x = 0; x < w; x++)
            {
                int xa = Math.Max(0, x - r), xb = Math.Min(w, x + r + 1);
                var soma = integral[yb * (w + 1) + xb] - integral[ya * (w + 1) + xb] - integral[yb * (w + 1) + xa] + integral[ya * (w + 1) + xa];
                saida[y * w + x] = (byte)(soma / ((yb - ya) * (xb - xa)));
            }
        }
        return saida;
    }

    /// <summary>
    /// Entre as manchas escuras da janela, a de tamanho e forma de um quadrado cheio do lado esperado
    /// mais perto do ponto previsto. Devolve o centro de massa dela, em coordenadas da imagem.
    /// </summary>
    static Ponto? ProcurarMancha(bool[] escuro, int w, int h, int x0, int y0, double lado, Ponto previsto)
    {
        var areaEsperada = lado * lado;
        var visitado = new bool[w * h];
        var fila = new Queue<int>();
        Ponto? melhor = null;
        var melhorDist = double.MaxValue;

        for (int inicio = 0; inicio < escuro.Length; inicio++)
        {
            if (!escuro[inicio] || visitado[inicio]) continue;
            int area = 0, minX = int.MaxValue, maxX = 0, minY = int.MaxValue, maxY = 0;
            double sx = 0, sy = 0;
            var tocaBorda = false;
            visitado[inicio] = true;
            fila.Enqueue(inicio);
            while (fila.Count > 0)
            {
                var p = fila.Dequeue();
                int px = p % w, py = p / w;
                area++; sx += px; sy += py;
                minX = Math.Min(minX, px); maxX = Math.Max(maxX, px);
                minY = Math.Min(minY, py); maxY = Math.Max(maxY, py);
                if (px == 0 || py == 0 || px == w - 1 || py == h - 1) tocaBorda = true;
                Visitar(px - 1, py); Visitar(px + 1, py); Visitar(px, py - 1); Visitar(px, py + 1);
            }

            void Visitar(int x, int y)
            {
                if (x < 0 || y < 0 || x >= w || y >= h) return;
                var i = y * w + x;
                if (!escuro[i] || visitado[i]) return;
                visitado[i] = true;
                fila.Enqueue(i);
            }

            if (tocaBorda) continue;
            double bw = maxX - minX + 1, bh = maxY - minY + 1;
            if (area < 0.3 * areaEsperada || area > 2.8 * areaEsperada) continue;
            var proporcao = bw / bh;
            if (proporcao < 0.55 || proporcao > 1.8) continue;
            if (area / (bw * bh) < 0.6) continue; // quadrado cheio, não contorno nem texto

            var centro = new Ponto(x0 + sx / area, y0 + sy / area);
            var dist = centro.Distancia(previsto);
            if (dist < melhorDist) { melhorDist = dist; melhor = centro; }
        }
        return melhor;
    }

    static int Otsu(ImagemCinza img, int x0, int y0, int w, int h)
    {
        var hist = new int[256];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                hist[img[x0 + x, y0 + y]]++;
        int total = w * h;
        double soma = 0;
        for (int i = 0; i < 256; i++) soma += i * hist[i];
        double somaB = 0, melhor = -1;
        int wB = 0, limiar = 128;
        for (int t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            int wF = total - wB;
            if (wF == 0) break;
            somaB += t * hist[t];
            double mB = somaB / wB, mF = (soma - somaB) / wF;
            double entre = (double)wB * wF * (mB - mF) * (mB - mF);
            if (entre > melhor) { melhor = entre; limiar = t + 1; }
        }
        return limiar;
    }

    /// <summary>Nível do papel (percentil alto dentro do quadro) e da tinta (miolo dos marcadores).</summary>
    static (double Papel, double Tinta) NiveisDeReferencia(ImagemCinza img, LayoutGabarito layout, Homografia h, Ponto?[] marcadores)
    {
        var amostras = new List<double>();
        var mo = layout.Moldura;
        for (double y = mo.Y + LayoutGabarito.TamMarcador; y < mo.Y + mo.Altura - LayoutGabarito.TamMarcador; y += 3)
            for (double x = mo.X + LayoutGabarito.TamMarcador; x < mo.X + mo.Largura - LayoutGabarito.TamMarcador; x += 3)
            {
                var p = h.Aplicar(new Ponto(x, y));
                amostras.Add(img.Amostrar(p.X, p.Y));
            }
        amostras.Sort();
        var papel = amostras[(int)(amostras.Count * 0.9)];

        var tinta = new List<double>();
        foreach (var c in layout.Marcadores)
        {
            var meio = LayoutGabarito.TamMarcador * 0.25;
            for (double dy = -meio; dy <= meio; dy += meio / 3)
                for (double dx = -meio; dx <= meio; dx += meio / 3)
                {
                    var p = h.Aplicar(c + new Ponto(dx, dy));
                    tinta.Add(img.Amostrar(p.X, p.Y));
                }
        }
        tinta.Sort();
        return (papel, tinta[tinta.Count / 2]);
    }

    /// <summary>
    /// Fração de tinta no miolo da bolinha: 0 = papel limpo, 1 = tão escuro quanto os marcadores.
    /// A referência de papel é a do anel de papel em volta da própria bolinha, e a da tinta é escalada
    /// na mesma proporção: assim uma sombra sobre parte do quadro escurece papel e tinta juntos e não
    /// vira marcação.
    /// </summary>
    static double Preenchimento(ImagemCinza img, Homografia h, Ponto centro, double papel, double tinta)
    {
        // Só o miolo (65% do raio): o contorno impresso fica de fora.
        var r = LayoutGabarito.RaioBolha * 0.65;
        double soma = 0;
        int n = 0;
        const int passos = 7;
        for (int iy = -passos; iy <= passos; iy++)
            for (int ix = -passos; ix <= passos; ix++)
            {
                double dx = ix * r / passos, dy = iy * r / passos;
                if (dx * dx + dy * dy > r * r) continue;
                var p = h.Aplicar(centro + new Ponto(dx, dy));
                soma += img.Amostrar(p.X, p.Y);
                n++;
            }
        var media = soma / n;

        var papelLocal = PapelEmVolta(img, h, centro);
        // Sem sombra, papelLocal ≈ papel. Com sombra, os dois níveis caem na mesma proporção.
        var fator = papel > 1 ? Math.Clamp(papelLocal / papel, 0.2, 1.3) : 1;
        var tintaLocal = tinta * fator;
        if (papelLocal - tintaLocal < 12) { papelLocal = papel; tintaLocal = tinta; }
        return Math.Clamp((papelLocal - media) / (papelLocal - tintaLocal), 0, 1);
    }

    /// <summary>
    /// Nível do papel num anel em volta da bolinha (entre ela e as vizinhas). Usa um percentil alto
    /// para ignorar o contorno das bolinhas vizinhas e marcações que encostem no anel.
    /// </summary>
    static double PapelEmVolta(ImagemCinza img, Homografia h, Ponto centro)
    {
        Span<double> amostras = stackalloc double[48];
        int n = 0;
        foreach (var raio in (ReadOnlySpan<double>)[LayoutGabarito.RaioBolha * 1.3, LayoutGabarito.RaioBolha * 1.5])
            for (int k = 0; k < 24; k++)
            {
                var ang = k * Math.PI / 12;
                var p = h.Aplicar(centro + new Ponto(raio * Math.Cos(ang), raio * Math.Sin(ang)));
                amostras[n++] = img.Amostrar(p.X, p.Y);
            }
        amostras[..n].Sort();
        return amostras[(int)(n * 0.75)];
    }

    /// <summary>Recorta e endireita uma área do layout, com <paramref name="pixelsPorPonto"/> de resolução.</summary>
    public static ImagemCinza Retificar(ImagemCinza img, Homografia layoutParaImagem, Retangulo area, double pixelsPorPonto)
    {
        int w = Math.Max(1, (int)(area.Largura * pixelsPorPonto)), hh = Math.Max(1, (int)(area.Altura * pixelsPorPonto));
        var saida = new ImagemCinza(w, hh);
        for (int y = 0; y < hh; y++)
            for (int x = 0; x < w; x++)
            {
                var p = layoutParaImagem.Aplicar(new Ponto(area.X + x / pixelsPorPonto, area.Y + y / pixelsPorPonto));
                saida.Pixels[y * w + x] = (byte)img.Amostrar(p.X, p.Y);
            }
        return saida;
    }
}
