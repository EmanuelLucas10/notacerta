using Microsoft.JSInterop;
using NotaCerta.Core;
using NotaCerta.Core.Importacao;

namespace NotaCerta.Web.Servicos;

/// <summary>
/// Leitura do nome escrito à mão, no aparelho. Prepara o recorte como o Indra OCR faz para as linhas
/// manuscritas (rec_preproc.crop_line: a caixa da tinta com margem, 48 px de altura de letra numa janela
/// de 3) e roda o rec_hw.onnx pelo ONNX Runtime Web (js/nome.js). O detector de linhas do Indra não é
/// usado: o recorte já é uma linha só, e a caixa da tinta faz o papel dele (nos testes, a leitura ficou
/// igual à do Indra completo). Como no app do PC, lê três versões da imagem e
/// <see cref="NomesAlunos.Escolher"/> decide o nome.
/// </summary>
public sealed class LeitorNome(IJSRuntime js)
{
    const int AlturaLetra = 48, Janela = 3, Altura = AlturaLetra * Janela;
    const double MargemY = 0.2, MargemX = 0.3;

    /// <summary>O leitor está baixado e carregado: ler um nome é imediato.</summary>
    public bool Ativo { get; private set; }
    /// <summary>Baixando ou carregando o leitor; <see cref="Progresso"/> vai de 0 a 1.</summary>
    public bool Preparando { get; private set; }
    public double Progresso { get; private set; }
    public string? Erro { get; private set; }
    /// <summary>Resultados (Id) cujo nome está sendo lido agora.</summary>
    public HashSet<string> Lendo { get; } = [];
    /// <summary>Resultados (Id) cujo nome já se tentou ler (para dizer "não consegui ler").</summary>
    public HashSet<string> Tentados { get; } = [];
    public event Action? Mudou;

    DotNetObjectReference<LeitorNome>? _ref;
    readonly SemaphoreSlim _uma = new(1, 1);   // o modelo lê uma prova de cada vez
    Task<bool>? _preparo;

    /// <summary>
    /// Baixa (só na primeira vez; depois vem do aparelho) e carrega o leitor. O site chama ao abrir, em
    /// segundo plano; o botão "Ler o nome escrito" espera o mesmo preparo. Devolve false se não deu
    /// (sem internet na primeira vez, por exemplo); a próxima chamada tenta de novo.
    /// </summary>
    public Task<bool> AtivarAsync()
    {
        if (Ativo) return Task.FromResult(true);
        return _preparo ??= PrepararAsync();
    }

    async Task<bool> PrepararAsync()
    {
        Preparando = true; Erro = null; Progresso = 0;
        Avisar();
        _ref ??= DotNetObjectReference.Create(this);
        try
        {
            var erro = await js.InvokeAsync<string?>("ncNome.iniciar", _ref);
            Ativo = erro is null;
            Erro = erro is null ? null : "Não foi possível baixar o leitor de nomes: " + erro;
        }
        catch (JSException e) { Ativo = false; Erro = "Não foi possível carregar o leitor de nomes: " + e.Message; }
        Preparando = false;
        if (!Ativo) _preparo = null;
        Avisar();
        return Ativo;
    }

    [JSInvokable]
    public void AoProgredir(double p) { Progresso = p; Avisar(); }

    /// <summary>
    /// Lê o recorte da área de escrita do nome (sem o "Nome:" impresso). Devolve as leituras das três
    /// versões da imagem, ou null se não há nada escrito ou o leitor não está ativo.
    /// </summary>
    public async Task<IReadOnlyList<LeituraOcrNome>?> LerAsync(ImagemCinza recorte)
    {
        if (!Ativo || !NomesAlunos.TemEscrita(recorte)) return null;
        var variantes = new (string Nome, ImagemCinza Img)[]
        {
            ("original", recorte),
            ("realcada", Realcar(recorte)),
            ("menor", Redimensionar(recorte, (int)Math.Round(recorte.Largura * 0.7), (int)Math.Round(recorte.Altura * 0.7))),
        };
        var linhas = new List<object>();
        var nomes = new List<string>();
        foreach (var (nome, img) in variantes)
        {
            if (CaixaDaTinta(img) is not { } caixa) continue;
            var (tinta, largura) = Linha(img, caixa);
            linhas.Add(new { tinta, largura, altura = Altura });
            nomes.Add(nome);
        }
        if (linhas.Count == 0) return null;
        await _uma.WaitAsync();
        try
        {
            var lidas = await js.InvokeAsync<Lida[]>("ncNome.ler", linhas);
            return lidas.Select((l, i) => new LeituraOcrNome(l.Texto, l.Conf, nomes[i])).ToList();
        }
        finally { _uma.Release(); }
    }

    sealed record Lida(string Texto, double Conf);

    void Avisar() => Mudou?.Invoke();

    // ---------------- preparo da imagem ----------------

    static int Percentil(ImagemCinza img, double q)
    {
        var hist = new int[256];
        foreach (var p in img.Pixels) hist[p]++;
        long alvo = (long)Math.Floor(q * (img.Pixels.Length - 1)), acumulado = 0;
        for (int v = 0; v < 256; v++) { acumulado += hist[v]; if (acumulado > alvo) return v; }
        return 255;
    }

    /// <summary>Estica o contraste (papel → branco, tinta → preto), para fotos lavadas ou caneta clara.</summary>
    static ImagemCinza Realcar(ImagemCinza g)
    {
        double claro = Percentil(g, 0.90), escuro = Percentil(g, 0.01);
        if (claro - escuro < 20) return g;
        var px = new byte[g.Pixels.Length];
        var k = 255.0 / (claro - escuro);
        for (int i = 0; i < px.Length; i++) px[i] = (byte)Math.Clamp((g.Pixels[i] - escuro) * k, 0, 255);
        return new ImagemCinza(g.Largura, g.Altura, px);
    }

    /// <summary>
    /// Caixa (x0, y0, x1, y1) da escrita: os pixels escuros sem as linhas impressas (quase toda a largura
    /// escura) e sem pontinhos soltos. null se não sobra tinta.
    /// </summary>
    static (int X0, int Y0, int X1, int Y1)? CaixaDaTinta(ImagemCinza g)
    {
        int w = g.Largura, h = g.Altura;
        var limiar = Percentil(g, 0.85) * 0.6;
        var escuro = new bool[w * h];
        var fracao = new double[h];
        for (int y = 0; y < h; y++)
        {
            int n = 0;
            for (int x = 0; x < w; x++) if (escuro[y * w + x] = g.Pixels[y * w + x] < limiar) n++;
            fracao[y] = (double)n / w;
        }
        var apagar = new bool[h];
        for (int y = 0; y < h; y++)
        {
            if (fracao[y] <= 0.45) continue;
            apagar[y] = true;
            // a borda borrada da linha impressa
            for (int d = -2; d <= 2; d++)
                if (y + d >= 0 && y + d < h && fracao[y + d] > 0.25) apagar[y + d] = true;
        }
        for (int y = 0; y < h; y++) if (apagar[y]) Array.Fill(escuro, false, y * w, w);

        // componentes ligados (8 vizinhos); só os com 12 pixels ou mais contam
        var visto = new bool[w * h];
        var pilha = new Stack<int>();
        var membros = new List<int>();
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = -1, y1 = -1;
        for (int i = 0; i < escuro.Length; i++)
        {
            if (!escuro[i] || visto[i]) continue;
            membros.Clear();
            visto[i] = true; pilha.Push(i);
            while (pilha.Count > 0)
            {
                var p = pilha.Pop(); membros.Add(p);
                int px = p % w, py = p / w;
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    int qx = px + dx, qy = py + dy;
                    if (qx < 0 || qy < 0 || qx >= w || qy >= h) continue;
                    var q = qy * w + qx;
                    if (escuro[q] && !visto[q]) { visto[q] = true; pilha.Push(q); }
                }
            }
            if (membros.Count < 12) continue;
            foreach (var p in membros)
            {
                int px = p % w, py = p / w;
                x0 = Math.Min(x0, px); x1 = Math.Max(x1, px + 1);
                y0 = Math.Min(y0, py); y1 = Math.Max(y1, py + 1);
            }
        }
        return x1 < 0 ? null : (x0, y0, x1, y1);
    }

    /// <summary>
    /// A linha como o reconhecedor espera (indra_ocr.rec_preproc.crop_line com janela 3): a caixa com
    /// margem de 0,3 × altura dos lados e a página acima e abaixo, branco fora da imagem, redimensionada
    /// para 144 px de altura. Devolve a tinta (0 = papel, 255 = tinta), linha a linha.
    /// </summary>
    static (byte[] Tinta, int Largura) Linha(ImagemCinza g, (int X0, int Y0, int X1, int Y1) caixa)
    {
        double h = Math.Max(1, caixa.Y1 - caixa.Y0);
        var margemY = (Janela * (1 + 2 * MargemY) - 1) / 2;
        int ix0 = (int)Math.Floor(caixa.X0 - MargemX * h), iy0 = (int)Math.Floor(caixa.Y0 - margemY * h);
        int ix1 = (int)Math.Ceiling(caixa.X1 + MargemX * h), iy1 = (int)Math.Ceiling(caixa.Y1 + margemY * h);
        int cw = Math.Max(1, ix1 - ix0), ch = Math.Max(1, iy1 - iy0);
        var recorte = new ImagemCinza(cw, ch);
        Array.Fill(recorte.Pixels, (byte)255);
        for (int y = Math.Max(0, iy0); y < Math.Min(g.Altura, iy1); y++)
            Array.Copy(g.Pixels, y * g.Largura + Math.Max(0, ix0), recorte.Pixels, (y - iy0) * cw + Math.Max(0, ix0) - ix0,
                Math.Max(0, Math.Min(g.Largura, ix1) - Math.Max(0, ix0)));
        var largura = Math.Max(8, Math.Min(4096, (int)Math.Round((double)cw * Altura / ch)));
        var linha = Redimensionar(recorte, largura, Altura);
        var tinta = new byte[linha.Pixels.Length];
        for (int i = 0; i < tinta.Length; i++) tinta[i] = (byte)(255 - linha.Pixels[i]);
        return (tinta, largura);
    }

    /// <summary>Redimensiona como o OpenCV: média da área ao reduzir, bilinear ao ampliar.</summary>
    static ImagemCinza Redimensionar(ImagemCinza g, int nw, int nh)
    {
        nw = Math.Max(1, nw); nh = Math.Max(1, nh);
        var saida = new ImagemCinza(nw, nh);
        double sx = (double)g.Largura / nw, sy = (double)g.Altura / nh;
        if (sx >= 1 && sy >= 1)
        {
            for (int y = 0; y < nh; y++)
            {
                double ya = y * sy, yb = ya + sy;
                for (int x = 0; x < nw; x++)
                {
                    double xa = x * sx, xb = xa + sx, soma = 0, peso = 0;
                    for (int yy = (int)ya; yy < Math.Min(g.Altura, (int)Math.Ceiling(yb)); yy++)
                    {
                        var wy = Math.Min(yb, yy + 1) - Math.Max(ya, yy);
                        for (int xx = (int)xa; xx < Math.Min(g.Largura, (int)Math.Ceiling(xb)); xx++)
                        {
                            var wgt = wy * (Math.Min(xb, xx + 1) - Math.Max(xa, xx));
                            soma += wgt * g.Pixels[yy * g.Largura + xx]; peso += wgt;
                        }
                    }
                    saida.Pixels[y * nw + x] = (byte)Math.Round(peso > 0 ? soma / peso : 255);
                }
            }
            return saida;
        }
        for (int y = 0; y < nh; y++)
        {
            var fy = Math.Clamp((y + 0.5) * sy - 0.5, 0, g.Altura - 1);
            int y0 = (int)fy, y1 = Math.Min(g.Altura - 1, y0 + 1); var ay = fy - y0;
            for (int x = 0; x < nw; x++)
            {
                var fx = Math.Clamp((x + 0.5) * sx - 0.5, 0, g.Largura - 1);
                int x0 = (int)fx, x1 = Math.Min(g.Largura - 1, x0 + 1); var ax = fx - x0;
                var v = (1 - ay) * ((1 - ax) * g.Pixels[y0 * g.Largura + x0] + ax * g.Pixels[y0 * g.Largura + x1])
                      + ay * ((1 - ax) * g.Pixels[y1 * g.Largura + x0] + ax * g.Pixels[y1 * g.Largura + x1]);
                saida.Pixels[y * nw + x] = (byte)Math.Round(v);
            }
        }
        return saida;
    }
}
