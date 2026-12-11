namespace NotaCerta.Core;

/// <summary>Imagem em tons de cinza, 8 bits por pixel, linha a linha.</summary>
public sealed class ImagemCinza
{
    public int Largura { get; }
    public int Altura { get; }
    public byte[] Pixels { get; }

    public ImagemCinza(int largura, int altura, byte[]? pixels = null)
    {
        if (largura <= 0 || altura <= 0) throw new ArgumentOutOfRangeException(nameof(largura));
        Largura = largura;
        Altura = altura;
        Pixels = pixels ?? new byte[largura * altura];
        if (Pixels.Length != largura * altura) throw new ArgumentException("Tamanho de pixels inválido.", nameof(pixels));
    }

    public byte this[int x, int y]
    {
        get => Pixels[y * Largura + x];
        set => Pixels[y * Largura + x] = value;
    }

    /// <summary>Converte BGRA (32 bits), compondo a transparência sobre fundo branco.</summary>
    public static ImagemCinza DeBgra(byte[] bgra, int largura, int altura, int stride)
    {
        var img = new ImagemCinza(largura, altura);
        for (int y = 0; y < altura; y++)
        {
            var linha = y * stride;
            for (int x = 0; x < largura; x++)
            {
                int i = linha + x * 4;
                double lum = 0.114 * bgra[i] + 0.587 * bgra[i + 1] + 0.299 * bgra[i + 2];
                double alfa = bgra[i + 3] / 255.0;
                img.Pixels[y * largura + x] = (byte)Math.Clamp(lum * alfa + 255 * (1 - alfa), 0, 255);
            }
        }
        return img;
    }

    /// <summary>Amostra com interpolação bilinear; fora da imagem devolve branco.</summary>
    public double Amostrar(double x, double y)
    {
        if (x < 0 || y < 0 || x > Largura - 1 || y > Altura - 1) return 255;
        int x0 = (int)x, y0 = (int)y;
        int x1 = Math.Min(x0 + 1, Largura - 1), y1 = Math.Min(y0 + 1, Altura - 1);
        double fx = x - x0, fy = y - y0;
        double a = this[x0, y0] * (1 - fx) + this[x1, y0] * fx;
        double b = this[x0, y1] * (1 - fx) + this[x1, y1] * fx;
        return a * (1 - fy) + b * fy;
    }

    /// <summary>Reduz para que o maior lado tenha no máximo <paramref name="maiorLado"/> pixels (média de área).</summary>
    public ImagemCinza Reduzir(int maiorLado)
    {
        var escala = maiorLado / (double)Math.Max(Largura, Altura);
        if (escala >= 1) return this;
        int w = Math.Max(1, (int)Math.Round(Largura * escala)), h = Math.Max(1, (int)Math.Round(Altura * escala));
        var saida = new ImagemCinza(w, h);
        double passoX = Largura / (double)w, passoY = Altura / (double)h;
        for (int y = 0; y < h; y++)
        {
            int ya = (int)(y * passoY), yb = Math.Max(ya + 1, Math.Min(Altura, (int)((y + 1) * passoY)));
            for (int x = 0; x < w; x++)
            {
                int xa = (int)(x * passoX), xb = Math.Max(xa + 1, Math.Min(Largura, (int)((x + 1) * passoX)));
                int soma = 0, n = 0;
                for (int yy = ya; yy < yb; yy++)
                {
                    var linha = yy * Largura;
                    for (int xx = xa; xx < xb; xx++) { soma += Pixels[linha + xx]; n++; }
                }
                saida.Pixels[y * w + x] = (byte)(soma / n);
            }
        }
        return saida;
    }
}

/// <summary>Transformação projetiva 3×3 (homografia) de um plano para outro.</summary>
public sealed class Homografia
{
    readonly double[] _h; // h0..h7, h8 = 1

    Homografia(double[] h) => _h = h;

    public Ponto Aplicar(Ponto p)
    {
        var w = _h[6] * p.X + _h[7] * p.Y + 1;
        return new Ponto((_h[0] * p.X + _h[1] * p.Y + _h[2]) / w, (_h[3] * p.X + _h[4] * p.Y + _h[5]) / w);
    }

    /// <summary>Escala local (pixels por unidade de origem) em torno de <paramref name="p"/>.</summary>
    public double Escala(Ponto p)
    {
        var o = Aplicar(p);
        return (Aplicar(p + new Ponto(1, 0)).Distancia(o) + Aplicar(p + new Ponto(0, 1)).Distancia(o)) / 2;
    }

    /// <summary>Resolve a homografia que leva os 4 pontos de <paramref name="origem"/> nos de <paramref name="destino"/>.</summary>
    public static Homografia DeQuatroPontos(IReadOnlyList<Ponto> origem, IReadOnlyList<Ponto> destino)
    {
        var a = new double[8, 9];
        for (int i = 0; i < 4; i++)
        {
            var (x, y) = (origem[i].X, origem[i].Y);
            var (u, v) = (destino[i].X, destino[i].Y);
            int r = 2 * i;
            double[] l1 = [x, y, 1, 0, 0, 0, -u * x, -u * y, u];
            double[] l2 = [0, 0, 0, x, y, 1, -v * x, -v * y, v];
            for (int k = 0; k < 9; k++) { a[r, k] = l1[k]; a[r + 1, k] = l2[k]; }
        }
        return new Homografia(Resolver(a, 8));
    }

    /// <summary>Transformação afim (homografia com h6 = h7 = 0) a partir de 3 pares de pontos.</summary>
    public static Homografia DeTresPontos(IReadOnlyList<Ponto> origem, IReadOnlyList<Ponto> destino)
    {
        var a = new double[6, 7];
        for (int i = 0; i < 3; i++)
        {
            var (x, y) = (origem[i].X, origem[i].Y);
            double[] l1 = [x, y, 1, 0, 0, 0, destino[i].X];
            double[] l2 = [0, 0, 0, x, y, 1, destino[i].Y];
            for (int k = 0; k < 7; k++) { a[2 * i, k] = l1[k]; a[2 * i + 1, k] = l2[k]; }
        }
        var s = Resolver(a, 6);
        return new Homografia([s[0], s[1], s[2], s[3], s[4], s[5], 0, 0]);
    }

    /// <summary>Eliminação de Gauss com pivotamento parcial sobre a matriz aumentada n×(n+1).</summary>
    static double[] Resolver(double[,] a, int n)
    {
        for (int c = 0; c < n; c++)
        {
            int piv = c;
            for (int r = c + 1; r < n; r++)
                if (Math.Abs(a[r, c]) > Math.Abs(a[piv, c])) piv = r;
            if (Math.Abs(a[piv, c]) < 1e-12) throw new InvalidOperationException("Pontos degenerados.");
            if (piv != c)
                for (int k = 0; k <= n; k++) (a[c, k], a[piv, k]) = (a[piv, k], a[c, k]);
            for (int r = 0; r < n; r++)
            {
                if (r == c) continue;
                var f = a[r, c] / a[c, c];
                if (f == 0) continue;
                for (int k = c; k <= n; k++) a[r, k] -= f * a[c, k];
            }
        }
        var x = new double[n];
        for (int i = 0; i < n; i++) x[i] = a[i, n] / a[i, i];
        return x;
    }
}
