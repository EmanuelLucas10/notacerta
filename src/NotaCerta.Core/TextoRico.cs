using System.Text;
using System.Text.RegularExpressions;

namespace NotaCerta.Core;

public enum PosicaoTexto { Normal, Subscrito, Sobrescrito }

/// <summary>Um pedaço de texto com a mesma aparência. Em equações, <see cref="Texto"/> é o LaTeX.</summary>
public sealed record TrechoTexto(string Texto, bool Negrito = false, bool Italico = false, bool Sublinhado = false,
    PosicaoTexto Posicao = PosicaoTexto.Normal, bool Equacao = false);

/// <summary>
/// Formatação leve dentro dos textos das questões: <c>&lt;b&gt; &lt;i&gt; &lt;u&gt; &lt;sub&gt; &lt;sup&gt;</c> e
/// <c>&lt;eq&gt;LaTeX&lt;/eq&gt;</c>. Só vale a etiqueta que abre e fecha; qualquer outro sinal (como em
/// "a &lt; b") é texto comum, então as questões cadastradas antes continuam iguais. Cifrões e asteriscos não
/// têm efeito, porque aparecem em enunciados ("R$ 5,00", "2 * 3").
/// </summary>
public static partial class TextoRico
{
    [GeneratedRegex(@"<eq>(?<eq>.*?)</eq>|<(?<fim>/?)(?<tag>b|i|u|sub|sup)>", RegexOptions.Singleline)]
    private static partial Regex Etiquetas();

    public static List<TrechoTexto> Ler(string? texto)
    {
        texto ??= "";
        var marcas = Etiquetas().Matches(texto);

        // Primeiro casa cada abertura com o fechamento dela; as que sobram são texto comum.
        var validas = new HashSet<int>();
        var abertas = new Dictionary<string, Stack<int>>();
        foreach (Match m in marcas)
        {
            if (m.Groups["eq"].Success) { validas.Add(m.Index); continue; }
            var pilha = abertas.TryGetValue(m.Groups["tag"].Value, out var p) ? p : abertas[m.Groups["tag"].Value] = new();
            if (m.Groups["fim"].Length == 0) pilha.Push(m.Index);
            else if (pilha.Count > 0) { validas.Add(pilha.Pop()); validas.Add(m.Index); }
        }

        var trechos = new List<TrechoTexto>();
        var nivel = new Dictionary<string, int> { ["b"] = 0, ["i"] = 0, ["u"] = 0, ["sub"] = 0, ["sup"] = 0 };
        var atual = new StringBuilder();
        var pos = 0;
        foreach (Match m in marcas)
        {
            if (!validas.Contains(m.Index)) continue;
            atual.Append(texto, pos, m.Index - pos);
            pos = m.Index + m.Length;
            Fechar();
            if (m.Groups["eq"].Success)
            {
                if (m.Groups["eq"].Value.Trim() is { Length: > 0 } latex) trechos.Add(new TrechoTexto(latex, Equacao: true));
            }
            else nivel[m.Groups["tag"].Value] += m.Groups["fim"].Length == 0 ? 1 : -1;
        }
        atual.Append(texto, pos, texto.Length - pos);
        Fechar();
        return trechos;

        void Fechar()
        {
            if (atual.Length == 0) return;
            trechos.Add(new TrechoTexto(atual.ToString(), nivel["b"] > 0, nivel["i"] > 0, nivel["u"] > 0,
                nivel["sub"] > 0 ? PosicaoTexto.Subscrito : nivel["sup"] > 0 ? PosicaoTexto.Sobrescrito : PosicaoTexto.Normal));
            atual.Clear();
        }
    }

    /// <summary>O texto tem alguma formatação ou equação?</summary>
    public static bool TemFormatacao(string? texto) =>
        !string.IsNullOrEmpty(texto) && texto.Contains('<') && Ler(texto).Any(t => t != new TrechoTexto(t.Texto));

    /// <summary>Só o texto, sem as etiquetas (listas, pesquisa). As equações ficam em LaTeX.</summary>
    public static string Simples(string? texto) => string.Concat(Ler(texto).Select(t => t.Texto));

    public static IEnumerable<string> Equacoes(string? texto) => Ler(texto).Where(t => t.Equacao).Select(t => t.Texto);

    /// <summary>Largura aproximada em caracteres, para escolher a disposição das alternativas.</summary>
    public static double LarguraEmCaracteres(string? texto) => Ler(texto).Sum(t =>
        t.Equacao ? (Equacao.Desenhar(t.Texto)?.Largura ?? t.Texto.Length * 0.5) * 2
        : t.Posicao == PosicaoTexto.Normal ? t.Texto.Length : t.Texto.Length * 0.65);
}
