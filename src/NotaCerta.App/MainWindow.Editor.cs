using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>Um item de verdadeiro ou falso no editor.</summary>
public sealed class ItemVFEditor : INotifyPropertyChanged
{
    string _texto = "";
    bool? _verdadeiro;
    char _letra;

    public string Texto { get => _texto; set { _texto = value; Avisar(); } }
    public char Letra { get => _letra; set { _letra = value; Avisar(); Avisar(nameof(Rotulo)); } }
    public string Rotulo => $"{Letra})";
    public bool? Verdadeiro => _verdadeiro;
    public bool V { get => _verdadeiro == true; set { if (value) Marcar(true); } }
    public bool F { get => _verdadeiro == false; set { if (value) Marcar(false); } }

    public ItemVFEditor() { }
    public ItemVFEditor(ItemVF item) => (_texto, _verdadeiro) = (item.Texto, item.Verdadeiro);

    void Marcar(bool valor)
    {
        if (_verdadeiro == valor) return;
        _verdadeiro = valor;
        Avisar(nameof(V));
        Avisar(nameof(F));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Avisar([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

// Partes do editor: verdadeiro ou falso, formatação do texto, equações, imagens das alternativas, valor e prévia.
public partial class MainWindow
{
    const string EnunciadoVF = "Marque V para as afirmações verdadeiras e F para as falsas.";

    static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    readonly ObservableCollection<ItemVFEditor> _itensVF = [];
    byte[]?[] _imagensAlternativas = new byte[]?[Questao.MaxAlternativas];
    Button[] _botoesImagem = [];
    TextBox? _campoAtivo;

    void PrepararEditor()
    {
        _botoesImagem = [BtnImgA, BtnImgB, BtnImgC, BtnImgD, BtnImgE];
        LstItensVF.ItemsSource = _itensVF;
        _itensVF.CollectionChanged += (_, e) =>
        {
            foreach (ItemVFEditor i in e.NewItems ?? Array.Empty<object>()) i.PropertyChanged += (_, p) => { if (p.PropertyName != nameof(ItemVFEditor.Letra)) EditorMudou(); };
            for (int i = 0; i < _itensVF.Count; i++) _itensVF[i].Letra = Letras.DeItem(i);
            BtnMaisItem.IsEnabled = _itensVF.Count < Questao.MaxItens;
            EditorMudou();
        };
        // Os botões de formatação agem no último campo de texto da questão em que o professor esteve.
        PainelEditor.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is TextBox campo && EhCampoDeTexto(campo)) _campoAtivo = campo;
        }));
    }

    /// <summary>Limita o editor ao espaço que sobra da lista, para ele rolar em vez de sair da janela.</summary>
    void ColunaDireita_SizeChanged(object sender, SizeChangedEventArgs e) =>
        CaixaEditor.MaxHeight = Math.Max(200, ColunaDireita.ActualHeight - LblContagem.ActualHeight - BotoesLista.ActualHeight - 20 - 120);

    bool EhCampoDeTexto(TextBox campo) => campo == TxtEnunciado || _alternativas.Contains(campo) || campo.DataContext is ItemVFEditor;

    TextBox CampoAtivo => _campoAtivo is { IsVisible: true } campo ? campo : TxtEnunciado;

    void EditorMudou()
    {
        if (_carregando) return;
        _editorAlterado = true;
        AtualizarPrevia();
    }

    TipoQuestao TipoNoEditor => RbAberta.IsChecked == true ? TipoQuestao.Aberta
        : RbVF.IsChecked == true ? TipoQuestao.VerdadeiroFalso : TipoQuestao.Objetiva;

    // ---------- Verdadeiro ou falso ----------

    /// <summary>Ao escolher V ou F numa questão em branco, já vêm o enunciado usual e quatro itens.</summary>
    void PrepararVerdadeiroFalso()
    {
        if (TipoNoEditor != TipoQuestao.VerdadeiroFalso)
        {
            if (TxtEnunciado.Text == EnunciadoVF && _itensVF.All(i => string.IsNullOrWhiteSpace(i.Texto))) TxtEnunciado.Clear();
            return;
        }
        if (string.IsNullOrWhiteSpace(TxtEnunciado.Text)) TxtEnunciado.Text = EnunciadoVF;
        while (_itensVF.Count == 0 || _itensVF.Count < 4 && _itensVF.All(i => i.Texto.Length == 0)) _itensVF.Add(new ItemVFEditor());
    }

    void BtnMaisItem_Click(object sender, RoutedEventArgs e)
    {
        if (_itensVF.Count >= Questao.MaxItens) return;
        _itensVF.Add(new ItemVFEditor());
        RolagemItens.ScrollToEnd();
    }

    void BtnTirarItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ItemVFEditor item }) _itensVF.Remove(item);
    }

    // ---------- Formatação do texto ----------

    void BtnFormatar_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string etiqueta }) TextoRicoWpf.Alternar(CampoAtivo, etiqueta);
    }

    void BtnEquacao_Click(object sender, RoutedEventArgs e) => EditarEquacao();

    void EditarEquacao()
    {
        var campo = CampoAtivo;
        var (inicio, tamanho, latex) = TextoRicoWpf.EquacaoNoCursor(campo);
        var janela = new EquacaoWindow(latex) { Owner = this };
        if (janela.ShowDialog() == true) TextoRicoWpf.PorEquacao(campo, inicio, tamanho, janela.Latex);
        campo.Focus();
    }

    /// <summary>Ctrl+B, Ctrl+I, Ctrl+U e Ctrl+E nos campos da questão.</summary>
    bool AtalhoDeFormatacao(Key tecla)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || Keyboard.FocusedElement is not TextBox campo || !EhCampoDeTexto(campo)) return false;
        switch (tecla)
        {
            case Key.B: TextoRicoWpf.Alternar(campo, "b"); return true;
            case Key.I: TextoRicoWpf.Alternar(campo, "i"); return true;
            case Key.U: TextoRicoWpf.Alternar(campo, "u"); return true;
            case Key.E: EditarEquacao(); return true;
            default: return false;
        }
    }

    /// <summary>Mostra a questão formatada quando há algo que o campo de texto não mostra como vai sair.</summary>
    void AtualizarPrevia()
    {
        var tipo = TipoNoEditor;
        var linhas = new List<(string Antes, string Texto)> { ("", TxtEnunciado.Text) };
        if (tipo == TipoQuestao.Objetiva)
            linhas.AddRange(_alternativas.Take(NumAlternativas).Select((t, i) => ($"{Letras.De(i)}) ", t.Text)));
        else if (tipo == TipoQuestao.VerdadeiroFalso)
            linhas.AddRange(_itensVF.Select(i => ($"{i.Rotulo} ", i.Texto)));

        var mostrar = linhas.Any(l => TextoRico.TemFormatacao(l.Texto));
        PainelPrevia.Visibility = mostrar ? Visibility.Visible : Visibility.Collapsed;
        LinhasPrevia.Children.Clear();
        if (!mostrar) return;
        foreach (var (antes, texto) in linhas.Where(l => !string.IsNullOrWhiteSpace(l.Texto)))
        {
            var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 14.5, Margin = new Thickness(antes.Length == 0 ? 0 : 14, 2, 0, 2) };
            TextoRicoWpf.Mostrar(t, texto, antes);
            LinhasPrevia.Children.Add(t);
        }
    }

    /// <summary>Equações que não dá para desenhar, com o lugar onde estão.</summary>
    static IEnumerable<string> EquacoesComErro(Questao q, int numAlternativas)
    {
        var campos = new List<(string Onde, string Texto)> { ("no enunciado", q.Enunciado) };
        if (q.Objetiva) campos.AddRange(q.Alternativas.Take(numAlternativas).Select((t, i) => ($"na alternativa {Letras.De(i)}", t)));
        if (q.VerdadeiroFalso) campos.AddRange(q.Itens.Select((t, i) => ($"no item {Letras.DeItem(i)}", t.Texto)));
        return campos.SelectMany(c => TextoRico.Equacoes(c.Texto).Where(eq => Equacao.Erro(eq) is not null).Select(eq => $"a equação “{eq}” {c.Onde} tem erro"));
    }

    // ---------- Imagens das alternativas ----------

    void BtnImagemAlternativa_Click(object sender, RoutedEventArgs e)
    {
        var i = Array.IndexOf(_botoesImagem, (Button)sender);
        var menu = new ContextMenu { PlacementTarget = (Button)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        Opcao("Escolher imagem…", () =>
        {
            var dialogo = new OpenFileDialog { Title = $"Imagem da alternativa {Letras.De(i)}", Filter = FiltroImagens };
            if (dialogo.ShowDialog(this) == true) UsarImagem(i, () => Imagens.Abrir(dialogo.FileName));
        });
        Opcao("Colar imagem copiada", () => ColarImagemNaAlternativa(i));
        if (_imagensAlternativas[i] is not null) Opcao("Remover", () => DefinirImagemAlternativa(i, null));
        menu.IsOpen = true;

        void Opcao(string texto, Action acao)
        {
            var item = new MenuItem { Header = texto };
            item.Click += (_, _) => acao();
            menu.Items.Add(item);
        }
    }

    void ColarImagemNaAlternativa(int i) => UsarImagem(i, () => Imagens.DaAreaDeTransferencia()
        ?? throw new InvalidOperationException("não há imagem copiada. Copie uma figura ou tire um print (Win+Shift+S)."));

    void UsarImagem(int i, Func<System.Windows.Media.Imaging.BitmapSource> obter)
    {
        try
        {
            DefinirImagemAlternativa(i, Imagens.PrepararImagemQuestao(obter()));
        }
        catch (Exception ex) when (ErroDeImagem(ex))
        {
            Status(TxtStatusEditor, $"Não foi possível usar a imagem na alternativa {Letras.De(i)}: {ex.Message}", erro: true);
        }
    }

    void DefinirImagemAlternativa(int i, byte[]? bytes)
    {
        _imagensAlternativas[i] = bytes;
        MostrarImagensAlternativas();
        EditorMudou();
    }

    void MostrarImagensAlternativas()
    {
        for (int i = 0; i < _botoesImagem.Length; i++)
        {
            var bytes = _imagensAlternativas[i];
            _botoesImagem[i].Content = bytes is null ? "🖼" : new Image { Source = Imagens.DeBytes(bytes), Height = 24, MaxWidth = 60, Stretch = Stretch.Uniform };
            _botoesImagem[i].ToolTip = bytes is null ? $"Pôr uma imagem na alternativa {Letras.De(i)}" : $"Trocar ou remover a imagem da alternativa {Letras.De(i)}";
        }
        PainelTamanhoImagens.Visibility = _imagensAlternativas.Any(b => b is not null) ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------- Valor das questões ----------

    static bool LerValor(string texto, out double valor)
    {
        var ok = double.TryParse(texto.Trim().Replace('.', ','), NumberStyles.AllowDecimalPoint, PtBr, out valor);
        valor = Math.Round(valor, 2);
        return ok && Questao.ValorValido(valor);
    }

    static string Valor(double valor) => valor.ToString("0.##", PtBr);

    void Opcoes_Changed(object sender, RoutedEventArgs e)
    {
        if (_carregando) return;
        _estado.Prova.EmbaralharQuestoes = ChkEmbaralharQuestoes.IsChecked == true;
        _estado.Prova.EmbaralharAlternativas = ChkEmbaralharAlternativas.IsChecked == true;
        _estado.Prova.UsarValores = ChkValores.IsChecked == true;
        MostrarOpcoes();
        Persistir();
        AtualizarLista(LstQuestoes.SelectedIndex);
    }

    /// <summary>Põe na tela as opções de embaralhar e de valor da prova atual.</summary>
    void MostrarOpcoes()
    {
        var antes = _carregando;
        _carregando = true;
        var p = _estado.Prova;
        ChkEmbaralharQuestoes.IsChecked = p.EmbaralharQuestoes;
        ChkEmbaralharAlternativas.IsChecked = p.EmbaralharAlternativas;
        ChkValores.IsChecked = p.UsarValores;
        PainelValores.Visibility = PainelValorQuestao.Visibility = p.UsarValores ? Visibility.Visible : Visibility.Collapsed;
        TxtAvisoEmbaralhar.Visibility = p.EmbaralharQuestoes || p.EmbaralharAlternativas ? Visibility.Collapsed : Visibility.Visible;
        _carregando = antes;
    }

    void BtnDividirValor_Click(object sender, RoutedEventArgs e)
    {
        if (Questoes.Count == 0) { Status(TxtStatus, "Cadastre as questões antes de dividir o valor.", erro: true); return; }
        if (!double.TryParse(TxtValorTotal.Text.Trim().Replace('.', ','), NumberStyles.AllowDecimalPoint, PtBr, out var total)
            || (int)Math.Round(total * 100) < Questoes.Count || total > Questao.MaxValor * Questoes.Count)
        {
            Status(TxtStatus, "Informe o valor total da prova, como 10 ou 7,5.", erro: true);
            return;
        }
        if (!PodeDescartarEditor()) return;
        // Em centésimos, para a soma dar exatamente o total: 10 pontos em 3 questões = 3,34 + 3,33 + 3,33.
        int centesimos = (int)Math.Round(total * 100), cada = centesimos / Questoes.Count, sobra = centesimos % Questoes.Count;
        for (int i = 0; i < Questoes.Count; i++) Questoes[i].Valor = (cada + (i < sobra ? 1 : 0)) / 100.0;
        Persistir();
        var aberta = _indiceEditando;
        if (aberta >= 0) AbrirNoEditor(aberta); else LimparEditor();
        AtualizarLista(aberta);
        Status(TxtStatus, $"✓ {Valor(total)} pontos divididos entre {Questoes.Count} questões.");
    }

    void BtnLiberarGabarito_Click(object sender, RoutedEventArgs e) => new LiberarGabaritoWindow { Owner = this }.ShowDialog();
}
