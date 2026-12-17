using System.Collections;
using System.Globalization;
using System.Text;
using QRCoder;

namespace NotaCerta.Core;

public readonly record struct Ponto(double X, double Y)
{
    public static Ponto operator +(Ponto a, Ponto b) => new(a.X + b.X, a.Y + b.Y);
    public static Ponto operator -(Ponto a, Ponto b) => new(a.X - b.X, a.Y - b.Y);
    public double Distancia(Ponto o) => Math.Sqrt((X - o.X) * (X - o.X) + (Y - o.Y) * (Y - o.Y));
}

public readonly record struct Retangulo(double X, double Y, double Largura, double Altura)
{
    public Ponto Centro => new(X + Largura / 2, Y + Altura / 2);
}

public enum AlinhamentoTexto { Esquerda, Centro, Direita }

public sealed record TextoLayout(Retangulo Area, string Texto, float Tamanho, AlinhamentoTexto Alinhamento,
    bool Negrito = false, bool Italico = false, string Cor = "#000000");

/// <summary>
/// Geometria do quadro de respostas, em pontos (1/72 pol.). É a mesma função que desenha o PDF e que a
/// leitura óptica usa para saber onde cada bolinha está, então as duas nunca se desencontram.
///
/// Os quatro quadrados pretos nos cantos são os marcadores de alinhamento. Entre eles e o conteúdo fica
/// uma margem branca, e o quadro inteiro tem respiro em volta na página.
/// </summary>
public sealed class LayoutGabarito
{
    public const double Largura = 500;
    public const double TamMarcador = 16;
    public const double RaioBolha = 5.6;
    public const double TamQr = 120;

    /// <summary>
    /// Correção de erro do QR. O código atual é curto o bastante para o nível máximo (H: até ~30% do
    /// QR danificado) num QR de poucos módulos; o antigo (NC3) era impresso com o nível Q.
    /// </summary>
    public static QRCodeGenerator.ECCLevel NivelQr(string conteudo) =>
        GabaritoCrypto.Antigo(conteudo) ? QRCodeGenerator.ECCLevel.Q : QRCodeGenerator.ECCLevel.H;

    // Quadro compacto: o QR fica fora dos marcadores, à esquerda, com título e instrução embaixo dele.
    const double EspacoQrQuadro = 28;      // longe o bastante para o QR não ficar na busca do marcador
    const double MargemCompacta = 16;
    const double NumeroCompacto = 16;
    const double EspacoColunasCompacto = 8;
    const double TopoCorpoCompacto = 50;

    const double MargemInterna = 24;     // dos cantos do quadro ao conteúdo
    const double PassoBolha = 15;        // distância entre alternativas
    const double PassoLinha = 14.5;      // distância entre questões
    const double LarguraNumero = 20;
    const double EspacoColunas = 12;
    const double PassoMatricula = 15;
    const double LinhaMatricula = 13;
    const int MaxLinhasPorColuna = 30;
    const double TopoCorpo = 82;

    public InfoLayout Info { get; }
    public double Altura { get; private set; }
    public Retangulo Qr { get; private set; }
    public Retangulo AreaNome { get; private set; }
    public Retangulo AreaEscritaNome { get; private set; }

    /// <summary>Altura (y) da linha impressa onde o aluno escreve o nome.</summary>
    public double LinhaNome { get; private set; }

    /// <summary>Retângulo delimitado pelos quatro marcadores (onde ficam as bolinhas).</summary>
    public Retangulo Moldura { get; private set; }

    /// <summary>Centros dos marcadores: superior esquerdo, superior direito, inferior direito, inferior esquerdo.</summary>
    public Ponto[] Marcadores { get; private set; } = [];

    /// <summary>[linha, alternativa] → centro da bolinha. Nos itens de V ou F só valem as duas primeiras.</summary>
    public Ponto[,] Bolhas { get; private set; } = new Ponto[0, 0];

    /// <summary>[dígito da matrícula, valor 0–9] → centro da bolinha.</summary>
    public Ponto[,] BolhasMatricula { get; private set; } = new Ponto[0, 0];

    public IReadOnlyList<TextoLayout> Textos { get; private set; } = [];

    readonly List<(Ponto A, Ponto B, double Espessura, string Cor)> _linhas = [];
    readonly List<Retangulo> _caixas = [];

    LayoutGabarito(InfoLayout info)
    {
        Info = info;
        if (info.Modelo == ModeloQuadro.Compacto) MontarCompacto(info);
        else MontarClassico(info);
    }

    /// <summary>
    /// Quadro atual: QR do lado de fora dos marcadores (à esquerda), com "GABARITO" e a instrução embaixo
    /// dele; dentro dos marcadores só a linha do nome, a matrícula (se houver) e as bolinhas.
    /// </summary>
    void MontarCompacto(InfoLayout info)
    {
        var textos = new List<TextoLayout>();
        int n = info.Linhas, a = info.Alternativas, d = info.Digitos;

        Qr = new Retangulo(0, 0, TamQr, TamQr);
        textos.Add(new(new(0, TamQr + 2, TamQr, 14), "GABARITO", 11, AlinhamentoTexto.Centro, Negrito: true));
        textos.Add(new(new(0, TamQr + 17, TamQr, 30),
            "Preencha toda a bolinha com caneta azul ou preta. Não rasure nem dobre esta área.",
            6.8f, AlinhamentoTexto.Centro, Italico: true));
        const double fundoQr = TamQr + 47;

        // Tudo abaixo em coordenadas do quadro (somadas a fx).
        var fx = TamQr + EspacoQrQuadro;
        var largura = Largura - fx;
        double x0 = fx + MargemCompacta, x1 = fx + largura - MargemCompacta;

        textos.Add(new(new(x0, 18, 40, 16), "Nome:", 9.5f, AlinhamentoTexto.Esquerda, Negrito: true));
        LinhaNome = 36;
        _linhas.Add((new(x0 + 36, LinhaNome), new(x1, LinhaNome), 0.7, "#000000"));
        AreaNome = new Retangulo(x0, 15, x1 - x0, 25);
        // Onde o aluno escreve, para o OCR: sem o rótulo, abaixo da moldura (y = 8) e acima das bolinhas.
        AreaEscritaNome = new Retangulo(x0 + 37, 14.5, x1 - x0 - 37, 33);

        var larguraMat = d * PassoMatricula;
        BolhasMatricula = new Ponto[d, 10];
        double fundoMat = TopoCorpoCompacto;
        if (d > 0)
        {
            var y = TopoCorpoCompacto;
            textos.Add(new(new(x0, y, larguraMat, 12), "Matrícula", 8.5f, AlinhamentoTexto.Centro, Negrito: true));
            y += 14;
            for (int j = 0; j < d; j++)
                _caixas.Add(new Retangulo(x0 + j * PassoMatricula + 1, y, PassoMatricula - 2, 13));
            y += 17;
            for (int j = 0; j < d; j++)
                for (int v = 0; v < 10; v++)
                    BolhasMatricula[j, v] = new Ponto(x0 + j * PassoMatricula + PassoMatricula / 2, y + LinhaMatricula / 2 + v * LinhaMatricula);
            fundoMat = y + 10 * LinhaMatricula;
        }

        var xDir = x0 + (d > 0 ? larguraMat + 8 : 0);
        var larguraColuna = NumeroCompacto + a * PassoBolha;
        var colunas = ColunasCompacto(a, d);
        var linhasPorColuna = Math.Max(5, (int)Math.Ceiling(n / (double)colunas));
        Bolhas = new Ponto[n, a];
        for (int i = 0; i < n; i++)
        {
            int col = i / linhasPorColuna, lin = i % linhasPorColuna;
            var xc = xDir + col * (larguraColuna + EspacoColunasCompacto);
            var yc = TopoCorpoCompacto + PassoLinha / 2 + lin * PassoLinha;
            var linha = info.Linha(i);
            textos.Add(linha.VerdadeiroFalso
                ? new(new(xc - 7, yc - 6, NumeroCompacto + 2, 12), linha.Rotulo, 7.5f, AlinhamentoTexto.Direita, Negrito: true)
                : new(new(xc - 2, yc - 6, NumeroCompacto - 3, 12), linha.Numero.ToString("00"), 8.5f, AlinhamentoTexto.Direita, Negrito: true));
            for (int j = 0; j < linha.Bolhas; j++)
            {
                var c = new Ponto(xc + NumeroCompacto + PassoBolha / 2 + j * PassoBolha, yc);
                Bolhas[i, j] = c;
                textos.Add(new(new(c.X - 5, c.Y - 4, 10, 8), linha.Letra(j).ToString(), 6, AlinhamentoTexto.Centro, Cor: "#666666"));
            }
        }
        for (int j = 0; j < d; j++)
            for (int v = 0; v < 10; v++)
            {
                var c = BolhasMatricula[j, v];
                textos.Add(new(new(c.X - 5, c.Y - 4, 10, 8), v.ToString(), 6, AlinhamentoTexto.Centro, Cor: "#666666"));
            }

        var fundo = Math.Max(fundoMat, TopoCorpoCompacto + linhasPorColuna * PassoLinha);
        var alturaQuadro = Math.Ceiling(fundo + 10 + TamMarcador);
        Moldura = new Retangulo(fx, 0, largura, alturaQuadro);
        Altura = Math.Max(alturaQuadro, fundoQr);
        DesenharMoldura();
        Textos = textos;
    }

    /// <summary>Quatro marcadores nos cantos da moldura e a linha fina entre eles, sem encostar.</summary>
    void DesenharMoldura()
    {
        var m = TamMarcador / 2;
        double l = Moldura.X, t = Moldura.Y, r = Moldura.X + Moldura.Largura, b = Moldura.Y + Moldura.Altura;
        Marcadores = [new(l + m, t + m), new(r - m, t + m), new(r - m, b - m), new(l + m, b - m)];
        const double folga = TamMarcador + 6;
        _linhas.Add((new(l + folga, t + m), new(r - folga, t + m), 0.6, "#808080"));
        _linhas.Add((new(l + folga, b - m), new(r - folga, b - m), 0.6, "#808080"));
        _linhas.Add((new(l + m, t + folga), new(l + m, b - folga), 0.6, "#808080"));
        _linhas.Add((new(r - m, t + folga), new(r - m, b - folga), 0.6, "#808080"));
    }

    static int ColunasCompacto(int alternativas, int digitos)
    {
        var disponivel = Largura - TamQr - EspacoQrQuadro - 2 * MargemCompacta - (digitos > 0 ? digitos * PassoMatricula + 8 : 0);
        var larguraColuna = NumeroCompacto + alternativas * PassoBolha;
        return Math.Max(1, (int)Math.Floor((disponivel + EspacoColunasCompacto) / (larguraColuna + EspacoColunasCompacto)));
    }

    /// <summary>Quadro das provas impressas com o código antigo (NC3): QR dentro dos marcadores.</summary>
    void MontarClassico(InfoLayout info)
    {
        var textos = new List<TextoLayout>();
        int n = info.Questoes, a = info.Alternativas, d = info.Digitos;

        double x0 = MargemInterna, x1 = Largura - MargemInterna;

        textos.Add(new(new(x0, 20, x1 - x0, 16), "GABARITO", 12, AlinhamentoTexto.Centro, Negrito: true));
        textos.Add(new(new(x0, 37, x1 - x0, 12),
            "Preencha completamente uma bolinha por questão, com caneta azul ou preta. Não rasure nem dobre esta área.",
            7.8f, AlinhamentoTexto.Centro, Italico: true));

        // Linha do nome (recortada na correção para identificar a folha).
        textos.Add(new(new(x0, 54, 40, 16), "Nome:", 9.5f, AlinhamentoTexto.Esquerda, Negrito: true));
        LinhaNome = 68;
        _linhas.Add((new(x0 + 36, LinhaNome), new(x1, LinhaNome), 0.7, "#000000"));
        AreaNome = new Retangulo(x0, 50, x1 - x0, 22);
        // Só onde o aluno escreve, para o OCR: sem o rótulo "Nome:", entre a instrução (acaba em ~48)
        // e o QR (começa em 82), com folga para letras altas e para as que descem abaixo da linha.
        AreaEscritaNome = new Retangulo(x0 + 37, 48.5, x1 - x0 - 37, 32.5);

        // Coluna esquerda: QR e matrícula.
        var larguraEsq = Math.Max(TamQr, d * PassoMatricula);
        var xEsq = x0;
        Qr = new Retangulo(xEsq + (larguraEsq - TamQr) / 2, TopoCorpo, TamQr, TamQr);
        double fundoEsq = TopoCorpo + TamQr;

        BolhasMatricula = new Ponto[d, 10];
        if (d > 0)
        {
            var y = fundoEsq + 6;
            textos.Add(new(new(xEsq, y, larguraEsq, 12), "Matrícula", 8.5f, AlinhamentoTexto.Centro, Negrito: true));
            var xm = xEsq + (larguraEsq - d * PassoMatricula) / 2;
            y += 14;
            for (int j = 0; j < d; j++)   // caixinhas para escrever o número
                _caixas.Add(new Retangulo(xm + j * PassoMatricula + 1, y, PassoMatricula - 2, 13));
            y += 17;
            for (int j = 0; j < d; j++)
                for (int v = 0; v < 10; v++)
                    BolhasMatricula[j, v] = new Ponto(xm + j * PassoMatricula + PassoMatricula / 2, y + LinhaMatricula / 2 + v * LinhaMatricula);
            fundoEsq = y + 10 * LinhaMatricula;
        }

        // Grade de respostas à direita.
        var xDir = xEsq + larguraEsq + 20;
        var larguraColuna = LarguraNumero + a * PassoBolha;
        var colunas = ColunasClassico(a, d);
        var linhasPorColuna = Math.Max(5, (int)Math.Ceiling(n / (double)colunas));
        colunas = (int)Math.Ceiling(n / (double)linhasPorColuna);

        Bolhas = new Ponto[n, a];
        for (int i = 0; i < n; i++)
        {
            int col = i / linhasPorColuna, lin = i % linhasPorColuna;
            var xc = xDir + col * (larguraColuna + EspacoColunas);
            var yc = TopoCorpo + PassoLinha / 2 + lin * PassoLinha;
            textos.Add(new(new(xc - 2, yc - 6, LarguraNumero - 3, 12), (i + 1).ToString("00"), 8.5f, AlinhamentoTexto.Direita, Negrito: true));
            for (int j = 0; j < a; j++)
            {
                var c = new Ponto(xc + LarguraNumero + PassoBolha / 2 + j * PassoBolha, yc);
                Bolhas[i, j] = c;
                textos.Add(new(new(c.X - 5, c.Y - 4, 10, 8), Letras.De(j).ToString(), 6, AlinhamentoTexto.Centro, Cor: "#666666"));
            }
        }
        if (d > 0)
            for (int j = 0; j < d; j++)
                for (int v = 0; v < 10; v++)
                {
                    var c = BolhasMatricula[j, v];
                    textos.Add(new(new(c.X - 5, c.Y - 4, 10, 8), v.ToString(), 6, AlinhamentoTexto.Centro, Cor: "#666666"));
                }

        double fundoDir = TopoCorpo + linhasPorColuna * PassoLinha;
        var fundo = Math.Max(fundoEsq, fundoDir);
        Altura = Math.Ceiling(fundo + 14 + TamMarcador);
        Moldura = new Retangulo(0, 0, Largura, Altura);
        DesenharMoldura();
        Textos = textos;
    }

    public static LayoutGabarito Criar(InfoLayout info) => new(info);

    static int ColunasClassico(int alternativas, int digitos)
    {
        var larguraEsq = Math.Max(TamQr, digitos * PassoMatricula);
        var disponivel = Largura - 2 * MargemInterna - larguraEsq - 20;
        var larguraColuna = LarguraNumero + alternativas * PassoBolha;
        return Math.Max(1, (int)Math.Floor((disponivel + EspacoColunas) / (larguraColuna + EspacoColunas)));
    }

    /// <summary>Linhas que cabem no quadro (cada objetiva ocupa uma; cada item de V ou F, também).</summary>
    public static int MaxQuestoes(int alternativas, int digitos) =>
        ColunasCompacto(Math.Clamp(alternativas, DadosProva.MinAlternativas, Questao.MaxAlternativas), digitos) * MaxLinhasPorColuna;

    /// <summary>Matriz do QR (com zona de silêncio de 4 módulos), igual na geração e na leitura.</summary>
    public static List<BitArray> MatrizQr(string conteudo)
    {
        using var gerador = new QRCodeGenerator();
        using var dados = gerador.CreateQrCode(conteudo, NivelQr(conteudo));
        return dados.ModuleMatrix.Select(b => new BitArray(b)).ToList();
    }

    /// <summary>Centros dos padrões localizadores do QR no layout: inferior esquerdo, superior esquerdo, superior direito.</summary>
    public Ponto[] CentrosLocalizadoresQr(int modulos)
    {
        var tam = Qr.Largura / modulos;
        var perto = (4 + 3.5) * tam;
        var longe = (modulos - 4 - 3.5) * tam;
        return [new(Qr.X + perto, Qr.Y + longe), new(Qr.X + perto, Qr.Y + perto), new(Qr.X + longe, Qr.Y + perto)];
    }

    /// <summary>Gráficos do quadro (marcadores, moldura, QR, bolinhas) em SVG; os textos são sobrepostos pelo PDF.</summary>
    public string Svg(string conteudoQr)
    {
        var ci = CultureInfo.InvariantCulture;
        string F(double v) => v.ToString("0.###", ci);
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns='http://www.w3.org/2000/svg' width='{F(Largura)}' height='{F(Altura)}' viewBox='0 0 {F(Largura)} {F(Altura)}'>");

        foreach (var c in Marcadores)
            sb.Append($"<rect x='{F(c.X - TamMarcador / 2)}' y='{F(c.Y - TamMarcador / 2)}' width='{F(TamMarcador)}' height='{F(TamMarcador)}' fill='#000'/>");

        foreach (var (p, q, e, cor) in _linhas)
            sb.Append($"<line x1='{F(p.X)}' y1='{F(p.Y)}' x2='{F(q.X)}' y2='{F(q.Y)}' stroke='{cor}' stroke-width='{F(e)}'/>");

        foreach (var r in _caixas)
            sb.Append($"<rect x='{F(r.X)}' y='{F(r.Y)}' width='{F(r.Largura)}' height='{F(r.Altura)}' fill='none' stroke='#555' stroke-width='0.6'/>");

        void Bolha(Ponto c) =>
            sb.Append($"<circle cx='{F(c.X)}' cy='{F(c.Y)}' r='{F(RaioBolha)}' fill='none' stroke='#000' stroke-width='0.75'/>");
        for (int i = 0; i < Info.Linhas; i++)
            for (int j = 0; j < Info.Linha(i).Bolhas; j++) Bolha(Bolhas[i, j]);
        foreach (var c in BolhasMatricula) Bolha(c);

        // QR desenhado como retângulos, juntando módulos escuros vizinhos na mesma linha.
        var matriz = MatrizQr(conteudoQr);
        var mod = Qr.Largura / matriz.Count;
        sb.Append("<g fill='#000'>");
        for (int y = 0; y < matriz.Count; y++)
        {
            var linha = matriz[y];
            for (int x = 0; x < linha.Count;)
            {
                if (!linha[x]) { x++; continue; }
                int ini = x;
                while (x < linha.Count && linha[x]) x++;
                // leve sobreposição evita frestas de antialiasing entre módulos
                sb.Append($"<rect x='{F(Qr.X + ini * mod)}' y='{F(Qr.Y + y * mod)}' width='{F((x - ini) * mod + 0.02)}' height='{F(mod + 0.02)}'/>");
            }
        }
        sb.Append("</g></svg>");
        return sb.ToString();
    }
}
