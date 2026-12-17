using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>
/// Monta uma prova sorteando questões do banco: uma linha por disciplina/conteúdo, com quantas
/// questões tirar de cada uma.
/// </summary>
public partial class MontarProvaWindow : Window
{
    /// <summary>Uma linha da lista: um grupo do banco e a quantidade pedida.</summary>
    public sealed class LinhaGrupo(string disciplina, string conteudo, int disponiveis, int quantidade, Action aoMudar)
        : INotifyPropertyChanged
    {
        int _quantidade = Math.Min(quantidade, disponiveis);

        public string ChaveDisciplina { get; } = disciplina;
        public string ChaveConteudo { get; } = conteudo;
        public int Maximo { get; } = disponiveis;
        public string Disciplina => ChaveDisciplina.Length > 0 ? ChaveDisciplina : BancoQuestoes.SemClassificacao;
        public string Conteudo => ChaveConteudo.Length > 0 ? ChaveConteudo : "(sem conteúdo)";
        public string Disponiveis => Maximo == 1 ? "1 disponível" : $"{Maximo} disponíveis";

        /// <summary>Texto da caixa: aceita só números de 0 até o disponível.</summary>
        public string Quantidade
        {
            get => _quantidade.ToString();
            set
            {
                var n = int.TryParse(value.Trim(), out var x) ? Math.Clamp(x, 0, Maximo) : 0;
                if (n == _quantidade && value.Trim() == n.ToString()) return;
                _quantidade = n;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Quantidade)));
                aoMudar();
            }
        }

        public int Valor => _quantidade;

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    readonly BancoQuestoes _banco;
    readonly IReadOnlyList<Questao> _prova;
    /// <summary>Quantidades escolhidas, guardadas por grupo enquanto o filtro ou o tipo mudam.</summary>
    readonly Dictionary<(string, string), int> _pedidos = [];
    List<LinhaGrupo> _linhas = [];
    bool _carregando = true;

    /// <summary>Questões sorteadas, quando a janela fecha com "Sortear e montar".</summary>
    public List<Questao> Sorteadas { get; } = [];
    public bool Substituir => RbSubstituir.IsChecked == true;

    public MontarProvaWindow(BancoQuestoes banco, IReadOnlyList<Questao> prova, string? disciplinaInicial)
    {
        InitializeComponent();
        _banco = banco;
        _prova = prova;
        if (prova.Count == 0)
        {
            RbAcrescentar.IsEnabled = false;
            ChkEvitarDaProva.IsEnabled = false;
            ChkEvitarDaProva.IsChecked = false;
        }
        if (!string.IsNullOrEmpty(disciplinaInicial)) TxtFiltro.Text = disciplinaInicial;
        _carregando = false;
        Recarregar();
    }

    TipoQuestao? Tipo => CmbTipo.SelectedIndex switch { 1 => TipoQuestao.Objetiva, 2 => TipoQuestao.Aberta, 3 => TipoQuestao.VerdadeiroFalso, _ => null };

    HashSet<string> Excluidas() =>
        ChkEvitarDaProva.IsChecked == true ? _prova.Select(q => q.Id).ToHashSet() : [];

    void Recarregar()
    {
        if (_carregando) return;
        GuardarPedidos();
        var excluidas = Excluidas();
        var filtro = BancoQuestoes.ChaveBusca(TxtFiltro.Text.Trim());
        var semProva = new BancoQuestoes { Questoes = _banco.Questoes.Where(q => !excluidas.Contains(q.Id)).ToList() };
        _linhas = MontadorProva.Grupos(semProva, Tipo)
            .Where(g => filtro.Length == 0 || BancoQuestoes.ChaveBusca(g.Disciplina + " " + g.Conteudo).Contains(filtro))
            .Select(g => new LinhaGrupo(g.Disciplina, g.Conteudo, g.Disponiveis,
                _pedidos.GetValueOrDefault(Chave(g.Disciplina, g.Conteudo)), AtualizarTotal))
            .ToList();
        LstGrupos.ItemsSource = _linhas;
        TxtVazio.Text = _banco.Questoes.Count == 0
            ? "O banco está vazio. Guarde questões nele primeiro (por exemplo, com “Adicionar todas as questões ao banco”)."
            : _linhas.Count == 0 ? "Nenhuma disciplina ou conteúdo com esses filtros." : "";
        TxtVazio.Visibility = _linhas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AtualizarTotal();
    }

    static (string, string) Chave(string d, string c) => (d.Trim().ToUpperInvariant(), c.Trim().ToUpperInvariant());

    /// <summary>Passa o que está nas linhas visíveis para o dicionário de pedidos.</summary>
    void GuardarPedidos()
    {
        foreach (var l in _linhas) _pedidos[Chave(l.ChaveDisciplina, l.ChaveConteudo)] = l.Valor;
    }

    /// <summary>Pedidos de todos os grupos, inclusive os escondidos pelo filtro.</summary>
    List<PedidoMontagem> Pedidos()
    {
        GuardarPedidos();
        var excluidas = Excluidas();
        var semProva = new BancoQuestoes { Questoes = _banco.Questoes.Where(q => !excluidas.Contains(q.Id)).ToList() };
        return MontadorProva.Grupos(semProva, Tipo)
            .Select(g => new PedidoMontagem(g.Disciplina, g.Conteudo,
                Math.Min(g.Disponiveis, _pedidos.GetValueOrDefault(Chave(g.Disciplina, g.Conteudo)))))
            .Where(p => p.Quantidade > 0)
            .ToList();
    }

    void AtualizarTotal()
    {
        if (_carregando) return;
        var total = Pedidos().Sum(p => p.Quantidade);
        TxtTotal.Text = total switch { 0 => "Nenhuma questão escolhida", 1 => "1 questão", _ => $"{total} questões" };
        BtnMontar.IsEnabled = total > 0;

        var fora = _prova.Count(q => _banco.Buscar(q.Id) is null);
        TxtAviso.Text = Substituir && _prova.Count > 0
            ? $"As {_prova.Count} questões atuais saem da prova." +
              (fora > 0 ? $" {fora} delas não estão no banco e serão perdidas: use antes “Adicionar todas as questões ao banco”." : " Todas continuam no banco.")
            : "";
        TxtAviso.SetResourceReference(TextBlock.ForegroundProperty, fora > 0 && Substituir ? "CorErro" : "CorTextoSuave");
    }

    void CmbTipo_SelectionChanged(object sender, SelectionChangedEventArgs e) => Recarregar();
    void TxtFiltro_TextChanged(object sender, TextChangedEventArgs e)
    {
        TxtDicaFiltro.Visibility = TxtFiltro.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Recarregar();
    }

    void Opcao_Changed(object sender, RoutedEventArgs e)
    {
        if (sender == ChkEvitarDaProva) Recarregar();
        else AtualizarTotal();
    }

    void BtnMenos_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LinhaGrupo l) l.Quantidade = Math.Max(0, l.Valor - 1).ToString();
    }

    void BtnMais_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LinhaGrupo l) l.Quantidade = (l.Valor + 1).ToString();
    }

    void BtnTodas_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is LinhaGrupo l) l.Quantidade = l.Maximo.ToString();
    }

    void BtnMontar_Click(object sender, RoutedEventArgs e)
    {
        var sorteadas = MontadorProva.Sortear(_banco, Pedidos(), Tipo, Excluidas());
        if (sorteadas.Count == 0) return;
        if (Substituir && _prova.Count > 0 && _prova.Any(q => _banco.Buscar(q.Id) is null))
        {
            var r = MessageBox.Show(this,
                "Algumas questões da prova atual não estão no banco e serão perdidas ao substituir. Continuar mesmo assim?",
                "Montar prova", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) return;
        }
        Sorteadas.AddRange(sorteadas);
        DialogResult = true;
    }
}
