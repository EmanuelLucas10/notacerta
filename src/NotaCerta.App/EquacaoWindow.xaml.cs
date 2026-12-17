using System.Windows;
using System.Windows.Controls;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>Monta uma equação com botões ou LaTeX, com a prévia na hora.</summary>
public partial class EquacaoWindow : Window
{
    /// <summary>Botão (em LaTeX) e o que ele insere; "|" marca onde fica o cursor ou o trecho selecionado.</summary>
    static readonly (string Rotulo, string Insere, string Dica)[] Botoes =
    [
        (@"\frac{a}{b}", @"\frac{|}{}", "Fração"),
        (@"x^{n}", @"^{|}", "Expoente"),
        (@"x_{n}", @"_{|}", "Índice"),
        (@"\sqrt{x}", @"\sqrt{|}", "Raiz quadrada"),
        (@"\sqrt[3]{x}", @"\sqrt[3]{|}", "Raiz de outro índice"),
        (@"(x)", @"\left( | \right)", "Parênteses que crescem com o conteúdo"),
        (@"|x|", @"\left\vert | \right\vert", "Módulo"),
        (@"\vec{v}", @"\vec{|}", "Vetor"),
        (@"\sum", @"\sum_{i=1}^{n} |", "Somatório"),
        (@"\int", @"\int_{a}^{b} | \, dx", "Integral"),
        (@"\lim", @"\lim_{x \to 0} |", "Limite"),
        (@"\begin{cases}x\\y\end{cases}", @"\begin{cases} | \\ \end{cases}", "Sistema (uma linha para cada equação, separadas por \\\\)"),
        (@"\begin{pmatrix}a&b\\c&d\end{pmatrix}", @"\begin{pmatrix} | & \\ & \end{pmatrix}", "Matriz (& separa colunas, \\\\ separa linhas)"),
        (@"\times", @"\times ", "Vezes"),
        (@"\div", @"\div ", "Dividido"),
        (@"\cdot", @"\cdot ", "Ponto de multiplicação"),
        (@"\pm", @"\pm ", "Mais ou menos"),
        (@"\neq", @"\neq ", "Diferente"),
        (@"\leq", @"\leq ", "Menor ou igual"),
        (@"\geq", @"\geq ", "Maior ou igual"),
        (@"\approx", @"\approx ", "Aproximadamente"),
        (@"\infty", @"\infty ", "Infinito"),
        (@"\rightarrow", @"\rightarrow ", "Seta (reação, implicação)"),
        (@"\rightleftharpoons", @"\rightleftharpoons ", "Equilíbrio químico"),
        (@"^{\circ}", @"^{\circ}", "Grau"),
        (@"\in", @"\in ", "Pertence"),
        (@"\pi", @"\pi ", "Pi"),
        (@"\alpha", @"\alpha ", "Alfa"),
        (@"\beta", @"\beta ", "Beta"),
        (@"\theta", @"\theta ", "Teta"),
        (@"\lambda", @"\lambda ", "Lambda"),
        (@"\Delta", @"\Delta ", "Delta"),
        (@"\Omega", @"\Omega ", "Ômega"),
        (@"\text{Aa}", @"\text{|}", "Texto comum dentro da equação"),
    ];

    readonly bool _editando;

    public string Latex => TxtLatex.Text.Trim();

    public EquacaoWindow(string latex)
    {
        InitializeComponent();
        foreach (var (rotulo, insere, dica) in Botoes)
        {
            if (Equacao.Desenhar(rotulo) is null) continue;
            var t = new TextBlock { FontSize = 14 };
            t.SetResourceReference(TextBlock.ForegroundProperty, "CorTexto");
            TextoRicoWpf.Mostrar(t, $"<eq>{rotulo}</eq>");
            var b = new Button { Content = t, ToolTip = dica, MinWidth = 42, MinHeight = 36, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 5, 5), Focusable = false };
            System.Windows.Automation.AutomationProperties.SetName(b, dica);
            b.Click += (_, _) => Inserir(insere);
            PainelBotoes.Children.Add(b);
        }
        _editando = latex.Length > 0;
        TxtLatex.Text = latex;
        Atualizar();
        Loaded += (_, _) => { TxtLatex.Focus(); TxtLatex.CaretIndex = TxtLatex.Text.Length; };
    }

    void Inserir(string modelo)
    {
        var selecionado = TxtLatex.SelectedText;
        var ini = TxtLatex.SelectionStart;
        var cursor = modelo.IndexOf('|');
        TxtLatex.SelectedText = cursor < 0 ? modelo : modelo.Replace("|", selecionado);
        // Com algo já selecionado (o numerador, por exemplo), o cursor vai para o próximo espaço vazio.
        var vazio = selecionado.Length > 0 ? TxtLatex.Text.IndexOf("{}", ini, StringComparison.Ordinal) : -1;
        TxtLatex.Select(vazio >= 0 ? vazio + 1 : cursor < 0 ? ini + modelo.Length : ini + cursor + selecionado.Length, 0);
        TxtLatex.Focus();
    }

    void TxtLatex_TextChanged(object sender, TextChangedEventArgs e) => Atualizar();

    void Atualizar()
    {
        var erro = Latex.Length == 0 ? null : Equacao.Erro(Latex);
        BtnInserir.IsEnabled = Latex.Length == 0 ? _editando : erro is null;
        BtnInserir.Content = _editando && Latex.Length == 0 ? "Remover" : "Inserir";

        // "{}" é um espaço por preencher e aparece como quadradinho; antes de ^ ou _ é de propósito, como em {}^{14}C.
        var previa = Vazios().Replace(Latex.Replace(@"\text{}", @"\square "), @"{\square}");
        TxtErro.Text = previa != Latex && Equacao.Erro(previa) is null ? "Preencha os quadradinhos: digite entre as chaves { } vazias."
            : erro is null ? "" : "Ainda não dá para desenhar: confira se toda chave { tem a sua } e se os comandos estão certos.";
        if (Latex.Length == 0 || Equacao.Erro(previa) is null) TextoRicoWpf.Mostrar(TxtPrevia, Latex.Length == 0 ? "" : $"<eq>{previa}</eq>");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\{\}(?![\^_])")]
    private static partial System.Text.RegularExpressions.Regex Vazios();

    void BtnInserir_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
