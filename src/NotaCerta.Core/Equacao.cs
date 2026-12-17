using System.Collections.Concurrent;
using System.Drawing;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CSharpMath.Atom;
using CSharpMath.Rendering.FrontEnd;

namespace NotaCerta.Core;

/// <summary>
/// Equação desenhada: um caminho vetorial (sintaxe do atributo <c>d</c> do SVG) com todas as medidas em "em"
/// multiplicadas por <see cref="Equacao.Escala"/>, com a origem no começo da linha de base e o y para baixo.
/// </summary>
/// <param name="Largura">Em "em" (1 = tamanho da fonte).</param>
/// <param name="Acima">Quanto sobe acima da linha de base, em "em".</param>
/// <param name="Abaixo">Quanto desce abaixo da linha de base, em "em".</param>
public sealed record EquacaoDesenhada(string Caminho, double Largura, double Acima, double Abaixo)
{
    /// <summary>
    /// SVG do tamanho exato. <paramref name="centro"/> é a altura (em "em", acima da linha de base) que fica no
    /// meio vertical do desenho, para alinhar com o meio da linha de texto.
    /// </summary>
    public (string Svg, double Largura, double Altura) Svg(double fonte, double centro)
    {
        var meia = Math.Max(Acima - centro, Abaixo + centro) + 0.04;
        double w = Largura * Equacao.Escala, h = 2 * meia * Equacao.Escala;
        var ci = CultureInfo.InvariantCulture;
        var svg = string.Create(ci, $"<svg xmlns='http://www.w3.org/2000/svg' width='{w:0.##}' height='{h:0.##}' viewBox='0 {-(meia + centro) * Equacao.Escala:0.##} {w:0.##} {h:0.##}'><path d='{Caminho}' fill='#000'/></svg>");
        return (svg, Largura * fonte, 2 * meia * fonte);
    }
}

/// <summary>Desenha equações em LaTeX (CSharpMath, com a fonte Latin Modern Math embutida nele).</summary>
public static partial class Equacao
{
    public const float Escala = 100;

    static readonly ConcurrentDictionary<string, (EquacaoDesenhada? Desenho, string? Erro)> Cache = new();
    static readonly object Trava = new();

    /// <summary>Nulo quando o LaTeX tem erro (ver <see cref="Erro"/>).</summary>
    public static EquacaoDesenhada? Desenhar(string latex) => Obter(latex).Desenho;

    /// <summary>O que há de errado no LaTeX, ou nulo se ele está certo.</summary>
    public static string? Erro(string latex) => Obter(latex).Erro;

    static (EquacaoDesenhada? Desenho, string? Erro) Obter(string latex)
    {
        if (Cache.TryGetValue(latex, out var pronto)) return pronto;
        if (Cache.Count > 2000) Cache.Clear(); // a prévia do editor passa por muitos textos incompletos
        lock (Trava) return Cache[latex] = Compor(latex);
    }

    // Vírgula decimal: sem isso, o LaTeX deixa um espaço depois dela, como numa lista.
    [GeneratedRegex(@"(?<=\d),(?=\d)")]
    private static partial Regex VirgulaDecimal();

    static (EquacaoDesenhada?, string?) Compor(string latex)
    {
        try
        {
            // O CSharpMath trata o tamanho como pontos e desenha em pixels (96/72 maior).
            var pintor = new Pintor { FontSize = Escala * 72 / 96, LineStyle = LineStyle.Display, DisplayErrorInline = false,
                TextColor = Color.Black, HighlightColor = Color.Transparent,
                LaTeX = VirgulaDecimal().Replace(latex.ReplaceLineEndings(" "), @"\text{,}") };
            if (pintor.ErrorMessage is { Length: > 0 } erro) return (null, erro);
            var r = pintor.Measure(float.MaxValue);
            if (r.Width <= 0) return (null, "A equação está vazia.");
            var tela = new Tela();
            pintor.Draw(tela, 0f, 0f);
            return (new EquacaoDesenhada(tela.Caminho.ToString().TrimEnd(), tela.Direita > r.Width ? tela.Direita / Escala : r.Width / Escala,
                Math.Max(0, -tela.Topo / Escala), Math.Max(0, tela.Fundo / Escala)), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, ex.Message); // LaTeX incompleto pode derrubar o interpretador
        }
    }

    sealed class Pintor : MathPainter<Tela, Color>
    {
        public override Color WrapColor(Color color) => color;
        public override Color UnwrapColor(Color color) => color;
        public override ICanvas WrapCanvas(Tela canvas) => canvas;
    }

    /// <summary>Tela que só anota os contornos, já nas coordenadas finais.</summary>
    sealed class Tela : ICanvas
    {
        readonly Stack<(float, float, float, float)> _salvos = new();
        float _ex = 1, _ey = 1, _dx, _dy;

        public StringBuilder Caminho { get; } = new();
        public float Topo { get; private set; } = float.MaxValue;
        public float Fundo { get; private set; } = float.MinValue;
        public float Direita { get; private set; } = float.MinValue;

        public float Width => 0;
        public float Height => 0;
        public Color DefaultColor { get; set; }
        public Color? CurrentColor { get; set; }
        public PaintStyle CurrentStyle { get; set; }

        public void Save() => _salvos.Push((_ex, _ey, _dx, _dy));
        public void Restore() => (_ex, _ey, _dx, _dy) = _salvos.Pop();
        public void Translate(float dx, float dy) { _dx += dx * _ex; _dy += dy * _ey; }
        public void Scale(float sx, float sy) { _ex *= sx; _ey *= sy; }

        public void Ponto(float x, float y)
        {
            x = x * _ex + _dx;
            y = y * _ey + _dy;
            Topo = Math.Min(Topo, y);
            Fundo = Math.Max(Fundo, y);
            Direita = Math.Max(Direita, x);
            Caminho.Append(CultureInfo.InvariantCulture, $"{x:0.##} {y:0.##} ");
        }

        public CSharpMath.Rendering.FrontEnd.Path StartNewPath() => new Contorno(this);

        public void DrawLine(float x1, float y1, float x2, float y2, float lineThickness)
        {
            float dx = x2 - x1, dy = y2 - y1, tam = MathF.Sqrt(dx * dx + dy * dy);
            if (tam == 0) return;
            float nx = -dy / tam * lineThickness / 2, ny = dx / tam * lineThickness / 2;
            Poligono((x1 + nx, y1 + ny), (x2 + nx, y2 + ny), (x2 - nx, y2 - ny), (x1 - nx, y1 - ny));
        }

        public void FillRect(float left, float top, float width, float height)
        {
            if (CurrentColor is { A: 0 }) return; // fundo transparente atrás de cada símbolo
            Poligono((left, top), (left + width, top), (left + width, top + height), (left, top + height));
        }

        public void StrokeRect(float left, float top, float width, float height)
        {
            const float e = 4;
            DrawLine(left, top, left + width, top, e);
            DrawLine(left, top + height, left + width, top + height, e);
            DrawLine(left, top, left, top + height, e);
            DrawLine(left + width, top, left + width, top + height, e);
        }

        void Poligono(params (float X, float Y)[] pontos)
        {
            for (int i = 0; i < pontos.Length; i++)
            {
                Caminho.Append(i == 0 ? 'M' : 'L');
                Ponto(pontos[i].X, pontos[i].Y);
            }
            Caminho.Append("Z ");
        }
    }

    sealed class Contorno(Tela tela) : CSharpMath.Rendering.FrontEnd.Path
    {
        public override Color? Foreground { get; set; }
        bool _aberto;
        public override void MoveTo(float x0, float y0) { _aberto = true; tela.Caminho.Append('M'); tela.Ponto(x0, y0); }
        public override void LineTo(float x1, float y1) { tela.Caminho.Append('L'); tela.Ponto(x1, y1); }
        public override void Curve3(float x1, float y1, float x2, float y2) { tela.Caminho.Append('Q'); tela.Ponto(x1, y1); tela.Ponto(x2, y2); }
        public override void Curve4(float x1, float y1, float x2, float y2, float x3, float y3)
        { tela.Caminho.Append('C'); tela.Ponto(x1, y1); tela.Ponto(x2, y2); tela.Ponto(x3, y3); }
        public override void CloseContour()
        {
            // A fonte fecha também contornos que não abriu; um "Z" solto invalida o caminho inteiro no navegador e no WPF.
            if (_aberto) tela.Caminho.Append("Z ");
            _aberto = false;
        }
        public override void Dispose() { }
    }
}
