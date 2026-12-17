using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>Pesquisa, organiza e escolhe questões do banco para a prova aberta.</summary>
public partial class BancoQuestoesWindow : Window
{
    /// <summary>Uma linha da lista de resultados.</summary>
    public sealed class ItemBanco(Questao questao, bool naProva, bool marcada, Action<ItemBanco> aoMarcar) : INotifyPropertyChanged
    {
        bool _marcada = marcada;
        public Questao Questao { get; } = questao;

        public bool Marcada
        {
            get => _marcada;
            set
            {
                if (_marcada == value) return;
                _marcada = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Marcada)));
                aoMarcar(this);
            }
        }

        public string Titulo => (Questao.Imagem is null && !Questao.TemImagemNasAlternativas ? "" : "🖼 ") + TextoRico.Simples(Questao.Enunciado).ReplaceLineEndings(" ").Trim();

        public string Detalhe
        {
            get
            {
                var partes = new List<string>
                {
                    Questao.Disciplina.Length > 0 ? Questao.Disciplina : BancoQuestoes.SemClassificacao,
                };
                if (Questao.Conteudo.Length > 0) partes.Add(Questao.Conteudo);
                partes.Add(Questao.Objetiva ? $"objetiva ({Letras.De(Math.Max(0, Questao.Correta))})" : Questao.VerdadeiroFalso ? $"verdadeiro ou falso ({Questao.Itens.Count} itens)" : "aberta");
                if (naProva) partes.Add("✓ já está na prova");
                return string.Join("  ·  ", partes);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    const string Todas = "\u0000todas";

    readonly BancoQuestoes _banco;
    readonly IReadOnlyList<Questao> _prova;
    readonly int _numAlternativas;
    readonly HashSet<string> _marcadas = [];
    bool _atualizando;

    /// <summary>Questões escolhidas para entrar na prova (vazio se o professor só fechou).</summary>
    public List<Questao> ParaAdicionar { get; } = [];

    /// <summary>A prova foi montada com "Montar prova" pedindo para trocar as questões atuais.</summary>
    public bool SubstituirProva { get; private set; }

    public BancoQuestoesWindow(BancoQuestoes banco, IReadOnlyList<Questao> prova, int numAlternativas)
    {
        InitializeComponent();
        _banco = banco;
        _prova = prova;
        _numAlternativas = numAlternativas;
        Loaded += (_, _) =>
        {
            AtualizarDisciplinas();
            TxtPesquisa.Focus();
        };
    }

    // ---------- Filtros ----------

    /// <summary>null = todas; "" = sem classificação.</summary>
    string? DisciplinaFiltro => (LstDisciplinas.SelectedItem as ListBoxItem)?.Tag as string is { } d && d != Todas ? d : null;
    string? ConteudoFiltro => (LstConteudos.SelectedItem as ListBoxItem)?.Tag as string is { } c && c != Todas ? c : null;

    static ListBoxItem Item(string texto, string tag) => new() { Content = texto, Tag = tag };

    void AtualizarDisciplinas()
    {
        var anterior = DisciplinaFiltro;
        _atualizando = true;
        LstDisciplinas.Items.Clear();
        LstDisciplinas.Items.Add(Item($"Todas ({_banco.Questoes.Count})", Todas));
        foreach (var d in _banco.Disciplinas())
            LstDisciplinas.Items.Add(Item($"{d} ({_banco.Pesquisar(null, disciplina: d).Count})", d));
        var sem = _banco.Pesquisar(null, disciplina: "").Count;
        if (sem > 0) LstDisciplinas.Items.Add(Item($"{BancoQuestoes.SemClassificacao} ({sem})", ""));
        LstDisciplinas.SelectedItem = LstDisciplinas.Items.Cast<ListBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == (anterior ?? Todas)) ?? LstDisciplinas.Items[0];
        _atualizando = false;
        LblTitulo.Text = $"Banco de questões ({_banco.Questoes.Count})";
        CmbDisciplina.ItemsSource = _banco.Disciplinas();
        AtualizarConteudos();
    }

    void AtualizarConteudos()
    {
        var anterior = ConteudoFiltro;
        var disciplina = DisciplinaFiltro;
        _atualizando = true;
        LstConteudos.Items.Clear();
        var daDisciplina = _banco.Pesquisar(null, disciplina: disciplina);
        LstConteudos.Items.Add(Item($"Todos ({daDisciplina.Count})", Todas));
        foreach (var c in _banco.Conteudos(disciplina))
            LstConteudos.Items.Add(Item($"{c} ({_banco.Pesquisar(null, disciplina, c).Count})", c));
        var sem = _banco.Pesquisar(null, disciplina, "").Count;
        if (sem > 0 && sem < daDisciplina.Count) LstConteudos.Items.Add(Item($"(sem conteúdo) ({sem})", ""));
        LstConteudos.SelectedItem = LstConteudos.Items.Cast<ListBoxItem>()
            .FirstOrDefault(i => (string)i.Tag == (anterior ?? Todas)) ?? LstConteudos.Items[0];
        _atualizando = false;
        AtualizarResultados();
    }

    void LstDisciplinas_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_atualizando) return;
        AtualizarConteudos();
        // Já sugere a disciplina escolhida para classificar.
        if (DisciplinaFiltro is { Length: > 0 } d) CmbDisciplina.Text = d;
    }

    void Filtro_Changed(object sender, RoutedEventArgs e)
    {
        if (_atualizando || !IsLoaded) return;
        AtualizarResultados();
    }

    void AtualizarResultados()
    {
        TxtDicaPesquisa.Visibility = TxtPesquisa.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        TipoQuestao? tipo = CmbTipo.SelectedIndex switch { 1 => TipoQuestao.Objetiva, 2 => TipoQuestao.Aberta, 3 => TipoQuestao.VerdadeiroFalso, _ => null };
        var naProva = _prova.Select(q => q.Id).ToHashSet();
        var achadas = _banco.Pesquisar(TxtPesquisa.Text, DisciplinaFiltro, ConteudoFiltro, tipo);

        var selecionada = (LstResultados.SelectedItem as ItemBanco)?.Questao.Id;
        LstResultados.ItemsSource = achadas
            .Select(q => new ItemBanco(q, naProva.Contains(q.Id), _marcadas.Contains(q.Id), AoMarcar))
            .ToList();
        LstResultados.SelectedItem = LstResultados.Items.Cast<ItemBanco>().FirstOrDefault(i => i.Questao.Id == selecionada);

        LblResultados.Text = achadas.Count == 1 ? "1 questão encontrada" : $"{achadas.Count} questões encontradas";
        TxtVazio.Text = _banco.Questoes.Count == 0
            ? "O banco está vazio.\n\nAs questões salvas com “Guardar no banco” marcado aparecem aqui. Use também “Guardar as questões da prova” ou “Importar para o banco”."
            : achadas.Count == 0 ? "Nenhuma questão com esses filtros." : "";
        TxtVazio.Visibility = achadas.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        AtualizarContagem();
        MostrarDetalhe();
    }

    void AoMarcar(ItemBanco item)
    {
        if (item.Marcada) _marcadas.Add(item.Questao.Id);
        else _marcadas.Remove(item.Questao.Id);
        AtualizarContagem();
    }

    void AtualizarContagem()
    {
        var n = _marcadas.Count;
        BtnAdicionar.Content = n == 0 ? "Adicionar marcadas à prova" : $"Adicionar {n} à prova";
        BtnAdicionar.IsEnabled = n > 0;
        LblClassificar.Text = n switch { 0 => "Classificar as marcadas", 1 => "Classificar a marcada", _ => $"Classificar as {n} marcadas" };
    }

    void BtnMarcarTodas_Click(object sender, RoutedEventArgs e)
    {
        foreach (ItemBanco i in LstResultados.Items) i.Marcada = true;
    }

    void BtnDesmarcar_Click(object sender, RoutedEventArgs e)
    {
        _marcadas.Clear();
        foreach (ItemBanco i in LstResultados.Items) i.Marcada = false;
        AtualizarContagem();
    }

    // ---------- Detalhe ----------

    void LstResultados_SelectionChanged(object sender, SelectionChangedEventArgs e) => MostrarDetalhe();

    void MostrarDetalhe()
    {
        PainelAlternativas.Children.Clear();
        if (LstResultados.SelectedItem is not ItemBanco item)
        {
            TxtDetalheOrigem.Text = "Clique numa questão para ver como ela está. Marque a caixa para escolhê-la.";
            TxtDetalheEnunciado.Text = "";
            MolduraImagem.Visibility = Visibility.Collapsed;
            return;
        }
        var q = item.Questao;
        TxtDetalheOrigem.Text = item.Detalhe + (q.AlteradaEm is { } quando ? $"  ·  salva em {quando:dd/MM/yyyy}" : "");
        TextoRicoWpf.Mostrar(TxtDetalheEnunciado, q.Enunciado);
        MolduraImagem.Visibility = q.Imagem is null ? Visibility.Collapsed : Visibility.Visible;
        ImgDetalhe.Source = q.Imagem is null ? null : Imagens.DeBytes(q.Imagem);

        if (q.VerdadeiroFalso)
        {
            for (int i = 0; i < q.Itens.Count; i++)
            {
                var t = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) };
                TextoRicoWpf.Mostrar(t, q.Itens[i].Texto, $"{Letras.DeItem(i)}) [{(q.Itens[i].Verdadeiro switch { true => "V", false => "F", _ => "?" })}] ");
                PainelAlternativas.Children.Add(t);
            }
            return;
        }
        if (!q.Objetiva)
        {
            PainelAlternativas.Children.Add(new TextBlock
            {
                Text = $"Questão aberta, {q.LinhasResposta} linhas para a resposta.",
                Foreground = (Brush)FindResource("CorTextoSuave"),
            });
            return;
        }
        for (int i = 0; i < Questao.MaxAlternativas; i++)
        {
            var figura = q.ImagensAlternativas[i];
            if (string.IsNullOrWhiteSpace(q.Alternativas[i]) && figura is null) continue;
            var certa = i == q.Correta;
            var t = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 2),
                FontWeight = certa ? FontWeights.SemiBold : FontWeights.Normal,
            };
            TextoRicoWpf.Mostrar(t, q.Alternativas[i] + (certa ? "   ✓" : ""), $"{Letras.De(i)}) ");
            if (certa) t.SetResourceReference(TextBlock.ForegroundProperty, "CorSucesso");
            if (i >= _numAlternativas) t.Opacity = 0.5; // não entra numa prova com menos alternativas
            PainelAlternativas.Children.Add(t);
            if (figura is not null)
                PainelAlternativas.Children.Add(new Image
                {
                    Source = Imagens.DeBytes(figura), MaxHeight = 90, HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(20, 0, 0, 4), Opacity = t.Opacity,
                });
        }
        var problemas = q.Validar(_numAlternativas);
        if (problemas.Count > 0)
        {
            var aviso = new TextBlock
            {
                Text = $"Numa prova com {_numAlternativas} alternativas: " + string.Join("; ", problemas) + ". Dá para ajustar no editor depois de adicionar.",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 8, 0, 0),
            };
            aviso.SetResourceReference(TextBlock.ForegroundProperty, "CorErro");
            PainelAlternativas.Children.Add(aviso);
        }
    }

    // ---------- Classificar e excluir ----------

    void CmbConteudo_DropDownOpened(object? sender, EventArgs e)
    {
        var atual = CmbConteudo.Text;
        var d = CmbDisciplina.Text.Trim();
        CmbConteudo.ItemsSource = _banco.Conteudos(d.Length > 0 ? d : null);
        CmbConteudo.Text = atual;
    }

    List<Questao> Marcadas() => _banco.Questoes.Where(q => _marcadas.Contains(q.Id)).ToList();

    void BtnClassificar_Click(object sender, RoutedEventArgs e)
    {
        var marcadas = Marcadas();
        if (marcadas.Count == 0)
        {
            Status("Marque as questões que quer classificar.", erro: true);
            return;
        }
        var disciplina = CmbDisciplina.Text.Trim();
        var conteudo = CmbConteudo.Text.Trim();
        if (disciplina.Length == 0 && conteudo.Length == 0)
        {
            Status("Escreva ou escolha a disciplina e/ou o conteúdo.", erro: true);
            return;
        }
        foreach (var q in marcadas)
        {
            if (disciplina.Length > 0) q.Disciplina = disciplina;
            if (conteudo.Length > 0) q.Conteudo = conteudo;
            q.AlteradaEm = DateTime.Now;
        }
        Salvar();
        AtualizarDisciplinas();
        Status($"✓ {marcadas.Count} questão(ões) classificada(s).");
    }

    void BtnExcluir_Click(object sender, RoutedEventArgs e)
    {
        var alvo = Marcadas();
        if (alvo.Count == 0 && LstResultados.SelectedItem is ItemBanco item) alvo = [item.Questao];
        if (alvo.Count == 0)
        {
            Status("Marque (ou clique em) uma questão para excluir.", erro: true);
            return;
        }
        var r = MessageBox.Show(this,
            $"Excluir {alvo.Count} questão(ões) do banco? Isso não pode ser desfeito.\n\nAs cópias que estiverem na prova aberta continuam nela.",
            "Excluir do banco", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (r != MessageBoxResult.Yes) return;
        foreach (var q in alvo)
        {
            _banco.Remover(q.Id);
            _marcadas.Remove(q.Id);
        }
        Salvar();
        AtualizarDisciplinas();
        Status($"{alvo.Count} questão(ões) excluída(s) do banco.");
    }

    // ---------- Entrada e saída ----------

    void BtnGuardarProva_Click(object sender, RoutedEventArgs e)
    {
        if (_prova.Count == 0)
        {
            Status("A prova aberta não tem questões.", erro: true);
            return;
        }
        var novas = _prova.Count(q => _banco.Buscar(q.Id) is null);
        foreach (var q in _prova) _banco.Gravar(q);
        Salvar();
        AtualizarDisciplinas();
        Status($"✓ {novas} questão(ões) nova(s) no banco, {_prova.Count - novas} atualizada(s).");
    }

    void BtnImportar_Click(object sender, RoutedEventArgs e)
    {
        var escolha = MessageBox.Show(this,
            "De onde vêm as questões?\n\nSim: de um PDF, Word, texto ou fotos (reconhecimento automático).\nNão: de um banco exportado pelo NotaCerta (.json).",
            "Importar para o banco", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (escolha == MessageBoxResult.Cancel) return;

        List<Questao> novas;
        if (escolha == MessageBoxResult.Yes)
        {
            var janela = new ImportarQuestoesWindow(_numAlternativas, "Banco de questões", permitirCabecalho: false) { Owner = this };
            if (janela.ShowDialog() != true) return;
            novas = janela.Escolhidas;
        }
        else
        {
            var dialogo = new OpenFileDialog
            {
                Title = "Importar banco de questões",
                Filter = "Banco ou prova do NotaCerta (*.json)|*.json",
            };
            if (dialogo.ShowDialog(this) != true) return;
            try
            {
                novas = Armazenamento.LerQuestoesDeArquivo(dialogo.FileName);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Status(ex.Message, erro: true);
                return;
            }
        }
        if (novas.Count == 0) return;

        // Classificação do filtro atual (ou digitada ao lado) já vale para as importadas.
        var disciplina = CmbDisciplina.Text.Trim();
        var conteudo = CmbConteudo.Text.Trim();
        var atualizadas = 0;
        foreach (var q in novas)
        {
            if (q.Disciplina.Length == 0) q.Disciplina = disciplina;
            if (q.Conteudo.Length == 0) q.Conteudo = conteudo;
            if (_banco.Buscar(q.Id) is not null) atualizadas++;
            _banco.Gravar(q);
            _marcadas.Add(q.Id);
        }
        Salvar();
        TxtPesquisa.Text = "";
        AtualizarDisciplinas();
        var sem = novas.Count(q => q.Disciplina.Length == 0);
        Status($"✓ {novas.Count - atualizadas} questão(ões) importada(s)" + (atualizadas > 0 ? $", {atualizadas} atualizada(s)" : "") +
               ". Elas ficaram marcadas" + (sem > 0 ? ": classifique-as ao lado." : "."));
    }

    void BtnExportar_Click(object sender, RoutedEventArgs e)
    {
        var lista = _marcadas.Count > 0 ? Marcadas() : _banco.Questoes;
        if (lista.Count == 0)
        {
            Status("Não há questões para exportar.", erro: true);
            return;
        }
        var dialogo = new SaveFileDialog
        {
            Title = _marcadas.Count > 0 ? $"Exportar {lista.Count} questões marcadas" : "Exportar o banco inteiro",
            Filter = "Banco NotaCerta (*.json)|*.json",
            FileName = "banco-de-questoes.json",
        };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            Armazenamento.SalvarBanco(new BancoQuestoes { Questoes = lista }, dialogo.FileName);
            Status($"✓ {lista.Count} questão(ões) exportada(s).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status("Falha ao exportar: " + ex.Message, erro: true);
        }
    }

    void BtnAdicionar_Click(object sender, RoutedEventArgs e)
    {
        var ordem = (LstResultados.ItemsSource as IEnumerable<ItemBanco>)?.Select(i => i.Questao.Id).ToList() ?? [];
        // Mantém a ordem em que aparecem na lista; marcadas fora do filtro atual vão para o fim.
        ParaAdicionar.AddRange(Marcadas().OrderBy(q => ordem.IndexOf(q.Id) is var i && i >= 0 ? i : int.MaxValue));
        Close();
    }

    void BtnMontar_Click(object sender, RoutedEventArgs e)
    {
        var janela = new MontarProvaWindow(_banco, _prova, DisciplinaFiltro is { Length: > 0 } d ? d : null) { Owner = this };
        if (janela.ShowDialog() != true) return;
        ParaAdicionar.Clear();
        ParaAdicionar.AddRange(janela.Sorteadas);
        SubstituirProva = janela.Substituir;
        Close();
    }

    void BtnFechar_Click(object sender, RoutedEventArgs e) => Close();

    void Salvar()
    {
        try
        {
            Armazenamento.SalvarBanco(_banco);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status("Não foi possível salvar o banco: " + ex.Message, erro: true);
        }
    }

    void Status(string texto, bool erro = false)
    {
        TxtStatus.Text = texto;
        TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, erro ? "CorErro" : "CorSucesso");
    }
}
