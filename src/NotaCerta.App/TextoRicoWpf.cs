using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>Mostra e edita, na tela, os textos com a marcação de <see cref="TextoRico"/>.</summary>
static class TextoRicoWpf
{
    /// <summary>Preenche o bloco com o texto formatado; <paramref name="antes"/> vem primeiro, em seminegrito ("A) ").</summary>
    public static void Mostrar(TextBlock bloco, string texto, string antes = "")
    {
        bloco.Inlines.Clear();
        if (antes.Length > 0) bloco.Inlines.Add(new Run(antes) { FontWeight = FontWeights.SemiBold });
        foreach (var t in TextoRico.Ler(texto))
        {
            if (t.Equacao)
            {
                bloco.Inlines.Add(Equacao.Desenhar(t.Texto) is { } e ? Desenho(bloco, e, bloco.FontSize) : Erro(t.Texto));
                continue;
            }
            var run = new Run(t.Texto);
            if (t.Negrito) run.FontWeight = FontWeights.Bold;
            if (t.Italico) run.FontStyle = FontStyles.Italic;
            if (t.Sublinhado) run.TextDecorations = TextDecorations.Underline;
            if (t.Posicao != PosicaoTexto.Normal)
            {
                run.FontSize = bloco.FontSize * 0.72;
                run.BaselineAlignment = t.Posicao == PosicaoTexto.Subscrito ? BaselineAlignment.Subscript : BaselineAlignment.Superscript;
            }
            bloco.Inlines.Add(run);
        }
    }

    static Run Erro(string latex)
    {
        var run = new Run(latex) { FontFamily = new FontFamily("Consolas") };
        run.SetResourceReference(TextElement.ForegroundProperty, "CorErro");
        return run;
    }

    static InlineUIContainer Desenho(TextBlock bloco, EquacaoDesenhada e, double fonte)
    {
        var k = fonte / Equacao.Escala;
        var geometria = Geometry.Parse("F1 " + e.Caminho).Clone(); // F1: contornos sobrepostos contam como cheios
        geometria.Transform = new MatrixTransform(k, 0, 0, k, 0, e.Acima * fonte);
        geometria.Freeze();
        var desenho = new Path
        {
            Data = geometria,
            Width = e.Largura * fonte,
            Height = (e.Acima + e.Abaixo) * fonte,
            Margin = new Thickness(1),
        };
        // Sem isto o WPF apoiaria a parte de baixo do desenho (o denominador) na linha de base.
        TextBlock.SetBaselineOffset(desenho, e.Acima * fonte + 1);
        desenho.SetBinding(Shape.FillProperty, new Binding(nameof(TextBlock.Foreground)) { Source = bloco });
        return new InlineUIContainer(desenho) { BaselineAlignment = BaselineAlignment.Baseline };
    }

    /// <summary>Põe (ou tira, se já tem) uma etiqueta em volta do trecho selecionado.</summary>
    public static void Alternar(TextBox campo, string etiqueta)
    {
        string abre = $"<{etiqueta}>", fecha = $"</{etiqueta}>";
        int ini = campo.SelectionStart, tam = campo.SelectionLength;
        var texto = campo.Text;
        // Espaços das pontas ficam fora da etiqueta (o duplo clique do Windows seleciona o espaço depois da palavra).
        while (tam > 0 && char.IsWhiteSpace(texto[ini + tam - 1])) tam--;
        while (tam > 0 && char.IsWhiteSpace(texto[ini])) { ini++; tam--; }
        var trecho = texto.Substring(ini, tam);

        if (trecho.StartsWith(abre, StringComparison.Ordinal) && trecho.EndsWith(fecha, StringComparison.Ordinal) && tam >= abre.Length + fecha.Length)
        {
            Trocar(campo, ini, tam, trecho[abre.Length..^fecha.Length]);
            return;
        }
        if (ini >= abre.Length && texto.AsSpan(ini - abre.Length).StartsWith(abre) && texto.AsSpan(ini + tam).StartsWith(fecha))
        {
            Trocar(campo, ini - abre.Length, abre.Length + tam + fecha.Length, trecho);
            return;
        }
        Trocar(campo, ini, tam, abre + trecho + fecha);
        campo.Select(ini + abre.Length, tam);
    }

    /// <summary>Troca um pedaço do campo (com desfazer) e deixa o texto novo selecionado.</summary>
    static void Trocar(TextBox campo, int inicio, int tamanho, string novo)
    {
        campo.Select(inicio, tamanho);
        campo.SelectedText = novo;
        campo.Select(inicio, novo.Length);
        campo.Focus();
    }

    /// <summary>A equação onde está o cursor (para editar), ou o trecho selecionado como ponto de partida de uma nova.</summary>
    public static (int Inicio, int Tamanho, string Latex) EquacaoNoCursor(TextBox campo)
    {
        const string abre = "<eq>", fecha = "</eq>";
        var texto = campo.Text;
        var cursor = campo.SelectionStart;
        for (int i = texto.IndexOf(abre, StringComparison.Ordinal); i >= 0; i = texto.IndexOf(abre, i + 1, StringComparison.Ordinal))
        {
            var f = texto.IndexOf(fecha, i, StringComparison.Ordinal);
            if (f < 0) break;
            if (cursor >= i && cursor + campo.SelectionLength <= f + fecha.Length && cursor < f + fecha.Length)
                return (i, f + fecha.Length - i, texto[(i + abre.Length)..f]);
        }
        return (cursor, campo.SelectionLength, campo.SelectedText.Trim());
    }

    public static void PorEquacao(TextBox campo, int inicio, int tamanho, string latex)
    {
        Trocar(campo, inicio, tamanho, latex.Length == 0 ? "" : $"<eq>{latex}</eq>");
        campo.Select(campo.SelectionStart + campo.SelectionLength, 0);
    }
}
