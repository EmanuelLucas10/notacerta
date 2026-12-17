using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NotaCerta.Core;

namespace NotaCerta;

public partial class MainWindow : Window
{
    static readonly double[] TamanhosFonte = [8, 9, 9.5, 10, 10.5, 11, 12, 13, 14, 16, 18];

    const string FiltroImagens = "Imagens|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp";

    readonly EstadoApp _estado;
    readonly BancoQuestoes _banco;
    readonly TextBox[] _alternativas;
    readonly RadioButton[] _corretas;

    /// <summary>Índice da questão aberta no editor, ou -1 para uma questão nova.</summary>
    int _indiceEditando = -1;
    bool _carregando = true; // os controles já disparam eventos enquanto a tela é montada
    bool _ignorarSelecao;
    bool _editorAlterado;
    byte[]? _imagemEditor;

    List<Questao> Questoes => _estado.Prova.Questoes;
    int NumAlternativas => _estado.Prova.NumAlternativas;
    Formatacao Formatacao => _estado.Prova.Formatacao;

    public MainWindow()
    {
        InitializeComponent();
        _alternativas = [TxtAltA, TxtAltB, TxtAltC, TxtAltD, TxtAltE];
        _corretas = [RbA, RbB, RbC, RbD, RbE];
        PrepararEditor();

        var (estado, aviso) = Armazenamento.Carregar();
        _estado = estado;
        var (banco, avisoBanco) = Armazenamento.CarregarBanco();
        _banco = banco;

        _carregando = true;
        TxtInstituicao.Text = _estado.Prova.Instituicao;
        TxtTitulo.Text = _estado.Prova.Titulo;
        TxtVersoes.Text = _estado.Prova.Versoes.ToString();
        TxtMatricula.Text = _estado.Prova.DigitosMatricula.ToString();
        switch (NumAlternativas)
        {
            case 4: RbAlt4.IsChecked = true; break;
            case 5: RbAlt5.IsChecked = true; break;
            default: RbAltOutro.IsChecked = true; TxtAltOutro.Text = NumAlternativas.ToString(); break;
        }
        RbCabAnexo.IsChecked = _estado.Prova.UsarCabecalhoAnexo;
        RbCabPadrao.IsChecked = !_estado.Prova.UsarCabecalhoAnexo;
        foreach (var (_, nome, _) in Formatacao.Modelos) CmbModelo.Items.Add(nome);
        foreach (var t in TamanhosFonte) CmbFonte.Items.Add(t.ToString("0.#", CultureInfo.CurrentCulture) + " pt");
        ChkTemaEscuro.IsChecked = _estado.TemaEscuro;
        _carregando = false;

        MostrarOpcoes();
        CarregarFormatacao();
        Tema.Aplicar(_estado.TemaEscuro);
        TxtCaminhoDados.Text = "Salvo automaticamente em " + Path.GetDirectoryName(Armazenamento.CaminhoPadrao);
        MostrarLogo();
        MostrarCabecalho();
        AtualizarLista();
        LimparEditor();

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SalvarQuestaoDoEditor();
                e.Handled = true;
            }
            else if (e.Key == Key.V && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                var alternativa = Array.IndexOf(_alternativas, Keyboard.FocusedElement as TextBox);
                if (alternativa >= 0) ColarImagemNaAlternativa(alternativa);
                else ColarImagemNaQuestao();
                e.Handled = true;
            }
            else if (AtalhoDeFormatacao(e.Key)) e.Handled = true;
        };

        BtnAtualizar.ToolTip = $"Versão {Atualizador.VersaoAtual}. Procura uma versão mais nova no GitHub e instala sozinho.";
        Loaded += async (_, _) =>
        {
            if (await Task.Run(Atualizador.LimparSobrasAsync) && TxtStatus.Text.Length == 0)
                Status(TxtStatus, $"✓ NotaCerta atualizado para a versão {Atualizador.VersaoAtual}.");
        };

        var avisos = string.Join("\n\n", new[] { aviso, avisoBanco }.Where(a => a is not null));
        if (avisos.Length > 0)
            Loaded += (_, _) => MessageBox.Show(this, avisos, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    // ---------- Atualização pelo GitHub ----------

    async void BtnAtualizar_Click(object sender, RoutedEventArgs e)
    {
        BtnAtualizar.IsEnabled = false;
        Status(TxtStatus, "Procurando versão nova…");
        try
        {
            var nova = await Atualizador.ConsultarAsync(CancellationToken.None);
            if (nova is null || nova.Versao <= Atualizador.VersaoAtual)
            {
                Status(TxtStatus, $"✓ Você já tem a versão mais recente ({Atualizador.VersaoAtual}).");
                return;
            }
            if (!Atualizador.ExecutavelUnico)
            {
                Status(TxtStatus, $"Há a versão {nova.Versao}, mas este app está rodando pelo código. Baixe em {Atualizador.Pagina}", erro: true);
                return;
            }
            InstalarAtualizacao(nova);
        }
        catch (Exception ex)
        {
            FalhaNaAtualizacao(ex);
        }
        finally
        {
            BtnAtualizar.IsEnabled = true;
        }
    }

    void InstalarAtualizacao(VersaoPublicada nova)
    {
        // Perguntas sobre trabalho não salvo vêm antes do download; as outras janelas fecham com os avisos delas.
        foreach (Window janela in OwnedWindows) janela.Close();
        if (!IsEnabled || OwnedWindows.Count > 0 || !PodeDescartarEditor())
        {
            Status(TxtStatus, $"Atualização para a versão {nova.Versao} adiada.");
            return;
        }

        var executavel = Environment.ProcessPath!;
        var download = new AtualizacaoWindow(nova, executavel) { Owner = this };
        if (download.ShowDialog() != true)
        {
            if (download.Erro is { } erro) FalhaNaAtualizacao(erro);
            else Status(TxtStatus, "Atualização cancelada.");
            return;
        }

        Atualizador.Substituir(executavel, download.Baixado!);
        try
        {
            Atualizador.Abrir(executavel);
        }
        catch
        {
            Atualizador.Desfazer(executavel);
            throw;
        }
        _editorAlterado = false;   // já perguntado acima
        Close();
    }

    void FalhaNaAtualizacao(Exception ex)
    {
        Status(TxtStatus, "Não foi possível atualizar.", erro: true);
        var motivo = ex switch
        {
            UnauthorizedAccessException => "O Windows não deixa gravar na pasta onde o NotaCerta está. Mova o NotaCerta.exe para outra pasta, como Documentos, e tente de novo.",
            System.Net.Http.HttpRequestException or TaskCanceledException => "Não foi possível falar com o GitHub. Confira a internet e tente de novo.",
            _ => ex.Message,
        };
        var abrir = MessageBox.Show(this, $"{motivo}\n\nA versão atual continua funcionando. Abrir a página de download no navegador?",
            "Atualizar o NotaCerta", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (abrir == MessageBoxResult.Yes) Process.Start(new ProcessStartInfo(Atualizador.Pagina) { UseShellExecute = true });
    }

    // ---------- Dados da prova ----------

    void DadosProva_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_carregando) return;
        _estado.Prova.Instituicao = TxtInstituicao.Text;
        _estado.Prova.Titulo = TxtTitulo.Text;
        if (int.TryParse(TxtVersoes.Text.Trim(), out var n) && n is >= 1 and <= DadosProva.MaxVersoes)
            _estado.Prova.Versoes = n;
        if (int.TryParse(TxtMatricula.Text.Trim(), out var d) && d is >= 0 and <= DadosProva.MaxDigitosMatricula)
            _estado.Prova.DigitosMatricula = d;
        Persistir();
    }

    void NumAlternativas_Changed(object sender, RoutedEventArgs e)
    {
        if (_carregando) return;
        int? n = RbAlt4.IsChecked == true ? 4
            : RbAlt5.IsChecked == true ? 5
            : int.TryParse(TxtAltOutro.Text.Trim(), out var x) && x is >= DadosProva.MinAlternativas and <= Questao.MaxAlternativas ? x
            : null;
        if (sender == TxtAltOutro && RbAltOutro.IsChecked != true) RbAltOutro.IsChecked = true;
        if (n is null || n == NumAlternativas) return;

        _estado.Prova.NumAlternativas = n.Value;
        Persistir();
        AjustarEditorAoTipo();
        AtualizarLista(LstQuestoes.SelectedIndex);
        var fora = Questoes.Count(q => q.Objetiva && q.Correta >= n.Value);
        Status(TxtStatus, fora == 0
            ? $"Provas com {n} alternativas por questão."
            : $"Provas com {n} alternativas. {fora} questão(ões) têm a resposta certa numa alternativa que saiu; ajuste antes de gerar.",
            erro: fora > 0);
    }

    void ChkTemaEscuro_Changed(object sender, RoutedEventArgs e)
    {
        if (_carregando) return;
        _estado.TemaEscuro = ChkTemaEscuro.IsChecked == true;
        Tema.Aplicar(_estado.TemaEscuro);
        Persistir();
    }

    void BtnLogo_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog { Title = "Logo ou símbolo da instituição", Filter = FiltroImagens };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            _estado.Prova.Logo = Imagens.PrepararLogo(dialogo.FileName);
            Persistir();
            MostrarLogo();
            Status(TxtStatus, "✓ Logo adicionada ao cabeçalho.");
        }
        catch (Exception ex) when (ErroDeImagem(ex))
        {
            Status(TxtStatus, "Não foi possível usar essa imagem: " + ex.Message, erro: true);
        }
    }

    void BtnRemoverLogo_Click(object sender, RoutedEventArgs e)
    {
        _estado.Prova.Logo = null;
        Persistir();
        MostrarLogo();
    }

    void MostrarLogo()
    {
        ImgLogo.Source = _estado.Prova.Logo is { } bytes ? Imagens.DeBytes(bytes) : null;
        BtnRemoverLogo.IsEnabled = _estado.Prova.Logo is not null;
    }

    static bool ErroDeImagem(Exception ex) =>
        ex is IOException or NotSupportedException or FileFormatException or ArgumentException
            or UnauthorizedAccessException or InvalidOperationException or InvalidDataException
            or System.Runtime.InteropServices.COMException;

    // ---------- Cabeçalho anexado ----------

    void Cabecalho_Changed(object sender, RoutedEventArgs e)
    {
        if (_carregando) return;
        _estado.Prova.UsarCabecalhoAnexo = RbCabAnexo.IsChecked == true;
        Persistir();
        MostrarCabecalho();
    }

    void MostrarCabecalho()
    {
        var anexo = RbCabAnexo.IsChecked == true;
        PainelCabAnexo.Visibility = anexo ? Visibility.Visible : Visibility.Collapsed;
        PainelCabPadrao.Visibility = anexo ? Visibility.Collapsed : Visibility.Visible;
        ImgCabecalho.Source = _estado.Prova.CabecalhoAnexo is { } b ? Imagens.DeBytes(b) : null;
        TxtSemCabecalho.Visibility = _estado.Prova.CabecalhoAnexo is null ? Visibility.Visible : Visibility.Collapsed;
    }

    async void BtnCabecalho_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog
        {
            Title = "Cabeçalho da prova (imagem ou PDF)",
            Filter = "Imagem ou PDF|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff;*.webp;*.pdf",
        };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            var bmp = await Imagens.AbrirImagemOuPdfAsync(dialogo.FileName);
            UsarCabecalho(bmp);
        }
        catch (Exception ex) when (ErroDeImagem(ex))
        {
            Status(TxtStatus, "Não foi possível usar esse arquivo como cabeçalho: " + ex.Message, erro: true);
        }
    }

    void BtnColarCabecalho_Click(object sender, RoutedEventArgs e)
    {
        var bmp = Imagens.DaAreaDeTransferencia();
        if (bmp is null)
        {
            Status(TxtStatus, "Não há imagem copiada. Copie o cabeçalho (ou tire um print com Win+Shift+S) e tente de novo.", erro: true);
            return;
        }
        UsarCabecalho(bmp);
    }

    void UsarCabecalho(BitmapSource bmp)
    {
        var bytes = Imagens.PrepararCabecalho(bmp);
        if (bytes.Length > DadosProva.MaxBytesCabecalho)
        {
            Status(TxtStatus, "A imagem do cabeçalho é grande demais mesmo depois de reduzida.", erro: true);
            return;
        }
        _estado.Prova.CabecalhoAnexo = bytes;
        _estado.Prova.UsarCabecalhoAnexo = true;
        _carregando = true;
        RbCabAnexo.IsChecked = true;
        _carregando = false;
        Persistir();
        MostrarCabecalho();

        var (w, h) = DimensoesImagem.Ler(bytes) ?? (1, 1);
        Status(TxtStatus, h > w * 0.45
            ? "✓ Cabeçalho anexado. Ele é alto: vai ocupar até 8 cm do topo da primeira página. Use “Pré-visualizar” para conferir."
            : "✓ Cabeçalho anexado. Use “Pré-visualizar” para conferir.");
    }

    // ---------- Formatação ----------

    void CarregarFormatacao()
    {
        _carregando = true;
        CmbModelo.SelectedIndex = IndiceModelo(Formatacao.Modelo);
        TxtDescricaoModelo.Text = Formatacao.Modelos[IndiceModelo(Formatacao.Modelo)].Descricao;
        var iFonte = Array.FindIndex(TamanhosFonte, t => Math.Abs(t - Formatacao.TamanhoFonte) < 0.01);
        if (iFonte < 0)
        {
            iFonte = Array.FindIndex(TamanhosFonte, t => t >= Formatacao.TamanhoFonte);
            if (iFonte < 0) iFonte = TamanhosFonte.Length - 1;
        }
        CmbFonte.SelectedIndex = iFonte;
        CmbColunas.SelectedIndex = Formatacao.Colunas - 1;
        CmbDisposicao.SelectedIndex = (int)Formatacao.Alternativas;
        CmbEspacamento.SelectedIndex = (int)Formatacao.Espacamento;
        ChkLinhaEntre.IsChecked = Formatacao.LinhaEntreQuestoes;
        ChkCaixas.IsChecked = Formatacao.QuestoesEmCaixa;
        _carregando = false;
    }

    static int IndiceModelo(ModeloFormatacao m)
    {
        for (int i = 0; i < Formatacao.Modelos.Count; i++)
            if (Formatacao.Modelos[i].Modelo == m) return i;
        return Formatacao.Modelos.Count - 1;
    }

    void CmbModelo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_carregando || CmbModelo.SelectedIndex < 0) return;
        var modelo = Formatacao.Modelos[CmbModelo.SelectedIndex].Modelo;
        if (Formatacao.DoModelo(modelo) is { } novo)
            _estado.Prova.Formatacao = novo;
        else
            Formatacao.Modelo = ModeloFormatacao.Personalizado;
        Persistir();
        CarregarFormatacao();
    }

    /// <summary>Qualquer ajuste feito à mão transforma o modelo em “Personalizado”.</summary>
    void Formatacao_Changed(object sender, RoutedEventArgs e)
    {
        if (_carregando) return;
        var f = Formatacao;
        if (CmbFonte.SelectedIndex >= 0) f.TamanhoFonte = TamanhosFonte[CmbFonte.SelectedIndex];
        if (CmbColunas.SelectedIndex >= 0) f.Colunas = CmbColunas.SelectedIndex + 1;
        if (CmbDisposicao.SelectedIndex >= 0) f.Alternativas = (DisposicaoAlternativas)CmbDisposicao.SelectedIndex;
        if (CmbEspacamento.SelectedIndex >= 0) f.Espacamento = (Espacamento)CmbEspacamento.SelectedIndex;
        f.LinhaEntreQuestoes = ChkLinhaEntre.IsChecked == true;
        f.QuestoesEmCaixa = ChkCaixas.IsChecked == true;
        f.Modelo = ModeloFormatacao.Personalizado;
        Persistir();
        CarregarFormatacao();
    }

    void Persistir()
    {
        try
        {
            Armazenamento.Salvar(_estado);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status(TxtStatus, "Não foi possível salvar os dados: " + ex.Message, erro: true);
        }
    }

    void PersistirBanco()
    {
        try
        {
            Armazenamento.SalvarBanco(_banco);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status(TxtStatus, "Não foi possível salvar o banco de questões: " + ex.Message, erro: true);
        }
    }

    // ---------- Lista de questões ----------

    void AtualizarLista(int selecionar = -1)
    {
        _ignorarSelecao = true;
        LstQuestoes.Items.Clear();
        for (int i = 0; i < Questoes.Count; i++)
        {
            var q = Questoes[i];
            var enunciado = TextoRico.Simples(q.Enunciado).ReplaceLineEndings(" ").Trim();
            var marca = q.Aberta ? "[aberta]"
                : q.VerdadeiroFalso ? "[" + string.Join(" ", q.Itens.Select(x => x.Verdadeiro switch { true => "V", false => "F", _ => "?" })) + "]"
                : q.Correta < 0 ? "[sem resposta!]"
                : q.Correta >= NumAlternativas ? $"[{Letras.De(q.Correta)}?!]"
                : $"[{Letras.De(q.Correta)}]";
            if (_estado.Prova.UsarValores) marca += $" ({GeradorPdf.Pontos(q.Valor)})";
            var imagem = q.Imagem is null && !q.TemImagemNasAlternativas ? "" : "🖼 ";
            var origem = q.Disciplina.Length == 0 ? "" : "   · " + q.Disciplina + (q.Conteudo.Length > 0 ? " / " + q.Conteudo : "");
            LstQuestoes.Items.Add($"{i + 1}.  {imagem}{enunciado}   {marca}{origem}");
        }
        LstQuestoes.SelectedIndex = selecionar < Questoes.Count ? selecionar : -1;
        _ignorarSelecao = false;

        var objetivas = Questoes.Count(q => q.Objetiva);
        var vf = Questoes.Count(q => q.VerdadeiroFalso);
        var abertas = Questoes.Count - objetivas - vf;
        var tipos = new List<string>();
        if (objetivas > 0) tipos.Add($"{objetivas} objetivas");
        if (vf > 0) tipos.Add($"{vf} de V ou F");
        if (abertas > 0) tipos.Add($"{abertas} abertas");
        LblContagem.Text = $"Questões da prova ({Questoes.Count}" + (vf + abertas > 0 ? ": " + string.Join(", ", tipos) : "") + ")"
            + (_estado.Prova.UsarValores && Questoes.Count > 0 ? $" · total {GeradorPdf.Pontos(_estado.Prova.ValorTotal)}" : "");
        var temSelecao = LstQuestoes.SelectedIndex >= 0;
        BtnExcluir.IsEnabled = BtnDuplicar.IsEnabled = temSelecao;
        BtnSubir.IsEnabled = temSelecao && LstQuestoes.SelectedIndex > 0;
        BtnDescer.IsEnabled = temSelecao && LstQuestoes.SelectedIndex < Questoes.Count - 1;
        BtnLimparProva.IsEnabled = Questoes.Count > 0;
    }

    void LstQuestoes_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_ignorarSelecao) return;
        var indice = LstQuestoes.SelectedIndex;
        if (indice == _indiceEditando) return;

        if (!PodeDescartarEditor())
        {
            _ignorarSelecao = true;
            LstQuestoes.SelectedIndex = _indiceEditando;
            _ignorarSelecao = false;
            return;
        }

        if (indice >= 0) AbrirNoEditor(indice);
        else LimparEditor();
        AtualizarLista(indice);
    }

    void BtnNova_Click(object sender, RoutedEventArgs e)
    {
        if (!PodeDescartarEditor()) return;
        LimparEditor();
        AtualizarLista();
        TxtEnunciado.Focus();
    }

    void BtnDuplicar_Click(object sender, RoutedEventArgs e)
    {
        var i = LstQuestoes.SelectedIndex;
        if (i < 0 || !PodeDescartarEditor()) return;
        Questoes.Insert(i + 1, Questoes[i].ClonarComoNova());
        Persistir();
        AbrirNoEditor(i + 1);
        AtualizarLista(i + 1);
        Status(TxtStatusEditor, $"Questão {i + 1} duplicada como {i + 2}.");
    }

    void BtnExcluir_Click(object sender, RoutedEventArgs e)
    {
        var i = LstQuestoes.SelectedIndex;
        if (i < 0) return;
        var noBanco = _banco.Buscar(Questoes[i].Id) is not null;
        var r = MessageBox.Show(this,
            $"Tirar a questão {i + 1} desta prova?" + (noBanco
                ? "\n\nEla continua guardada no banco de questões."
                : "\n\nEla não está no banco de questões, então será perdida."),
            "Tirar da prova", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (r != MessageBoxResult.Yes) return;

        Questoes.RemoveAt(i);
        Persistir();
        LimparEditor();
        AtualizarLista();
        Status(TxtStatusEditor, $"Questão {i + 1} retirada da prova.");
    }

    void BtnLimparProva_Click(object sender, RoutedEventArgs e)
    {
        if (Questoes.Count == 0) return;
        var fora = Questoes.Count(q => _banco.Buscar(q.Id) is null);
        var r = MessageBox.Show(this,
            $"Tirar todas as {Questoes.Count} questões desta prova, para montar outra?" + (fora > 0
                ? $"\n\n{fora} delas não estão no banco de questões e serão perdidas. Para guardá-las antes, abra o Banco de questões e use “Guardar as questões da prova”."
                : "\n\nTodas continuam guardadas no banco de questões."),
            "Esvaziar prova", MessageBoxButton.YesNo, fora > 0 ? MessageBoxImage.Warning : MessageBoxImage.Question, MessageBoxResult.No);
        if (r != MessageBoxResult.Yes || !PodeDescartarEditor()) return;
        Questoes.Clear();
        Persistir();
        LimparEditor();
        AtualizarLista();
        Status(TxtStatus, "Prova esvaziada.");
    }

    void BtnTodasAoBanco_Click(object sender, RoutedEventArgs e)
    {
        if (Questoes.Count == 0)
        {
            Status(TxtStatus, "A prova ainda não tem questões para guardar no banco.", erro: true);
            return;
        }
        if (!PodeDescartarEditor()) return;
        var janela = new EnviarAoBancoWindow(_banco, Questoes, _estado.Prova.Titulo.Trim()) { Owner = this };
        if (janela.ShowDialog() != true) return;

        int novas = 0, atualizadas = 0;
        foreach (var q in Questoes)
        {
            // A classificação vale também para a cópia da prova, para as duas ficarem iguais.
            if (!janela.SoAsSemDisciplina || q.Disciplina.Trim().Length == 0)
            {
                q.Disciplina = janela.Disciplina;
                if (janela.Conteudo.Length > 0) q.Conteudo = janela.Conteudo;
            }
            if (_banco.Buscar(q.Id) is null) novas++; else atualizadas++;
            _banco.Gravar(q);
        }
        Persistir();
        PersistirBanco();
        LimparEditor();
        AtualizarLista();
        Status(TxtStatus, $"✓ {novas} questão(ões) adicionada(s) ao banco em “{janela.Disciplina}”" +
                          (atualizadas > 0 ? $", {atualizadas} atualizada(s)." : "."));
    }

    void BtnSubir_Click(object sender, RoutedEventArgs e) => Mover(-1);
    void BtnDescer_Click(object sender, RoutedEventArgs e) => Mover(+1);

    void Mover(int delta)
    {
        var i = LstQuestoes.SelectedIndex;
        var j = i + delta;
        if (i < 0 || j < 0 || j >= Questoes.Count) return;
        (Questoes[i], Questoes[j]) = (Questoes[j], Questoes[i]);
        if (_indiceEditando == i) _indiceEditando = j;
        Persistir();
        AtualizarLista(j);
        AtualizarTituloEditor();
    }

    // ---------- Editor ----------

    void Editor_Changed(object sender, RoutedEventArgs e) => EditorMudou();

    void Tipo_Changed(object sender, RoutedEventArgs e)
    {
        if (_carregando) return;
        PrepararVerdadeiroFalso();
        EditorMudou();
        AjustarEditorAoTipo();
    }

    /// <summary>Mostra só as alternativas que a prova usa, ou o campo de linhas de uma questão aberta.</summary>
    void AjustarEditorAoTipo()
    {
        var tipo = TipoNoEditor;
        PainelObjetiva.Visibility = tipo == TipoQuestao.Objetiva ? Visibility.Visible : Visibility.Collapsed;
        PainelVF.Visibility = tipo == TipoQuestao.VerdadeiroFalso ? Visibility.Visible : Visibility.Collapsed;
        PainelAberta.Visibility = tipo == TipoQuestao.Aberta ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < Questao.MaxAlternativas; i++)
        {
            var visivel = i < NumAlternativas ? Visibility.Visible : Visibility.Collapsed;
            _alternativas[i].Visibility = _corretas[i].Visibility = _botoesImagem[i].Visibility = visivel;
        }
        AtualizarPrevia();
    }

    void CmbDisciplina_DropDownOpened(object? sender, EventArgs e)
    {
        var atual = CmbDisciplina.Text;
        CmbDisciplina.ItemsSource = _banco.Disciplinas()
            .Concat(Questoes.Select(q => q.Disciplina).Where(d => d.Length > 0))
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        CmbDisciplina.Text = atual;
    }

    void CmbConteudo_DropDownOpened(object? sender, EventArgs e)
    {
        var atual = CmbConteudo.Text;
        var disciplina = CmbDisciplina.Text.Trim();
        CmbConteudo.ItemsSource = _banco.Conteudos(disciplina.Length > 0 ? disciplina : null)
            .Concat(Questoes.Where(q => disciplina.Length == 0 || string.Equals(q.Disciplina, disciplina, StringComparison.CurrentCultureIgnoreCase))
                .Select(q => q.Conteudo).Where(c => c.Length > 0))
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        CmbConteudo.Text = atual;
    }

    void BtnImagemQuestao_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog { Title = "Imagem da questão", Filter = FiltroImagens };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            DefinirImagemEditor(Imagens.PrepararImagemQuestao(Imagens.Abrir(dialogo.FileName)));
        }
        catch (Exception ex) when (ErroDeImagem(ex))
        {
            Status(TxtStatusEditor, "Não foi possível usar essa imagem: " + ex.Message, erro: true);
        }
    }

    void BtnColarImagem_Click(object sender, RoutedEventArgs e) => ColarImagemNaQuestao();

    void ColarImagemNaQuestao()
    {
        try
        {
            var bmp = Imagens.DaAreaDeTransferencia();
            if (bmp is null)
            {
                Status(TxtStatusEditor, "Não há imagem copiada. Copie uma figura ou tire um print (Win+Shift+S) e tente de novo.", erro: true);
                return;
            }
            DefinirImagemEditor(Imagens.PrepararImagemQuestao(bmp));
        }
        catch (Exception ex) when (ErroDeImagem(ex))
        {
            Status(TxtStatusEditor, "Não foi possível colar a imagem: " + ex.Message, erro: true);
        }
    }

    void BtnRemoverImagem_Click(object sender, RoutedEventArgs e) => DefinirImagemEditor(null);

    void DefinirImagemEditor(byte[]? bytes, bool marcarAlterado = true)
    {
        if (bytes?.Length > Questao.MaxBytesImagem)
        {
            Status(TxtStatusEditor, "A imagem é grande demais mesmo depois de reduzida.", erro: true);
            return;
        }
        _imagemEditor = bytes;
        ImgQuestao.Source = bytes is null ? null : Imagens.DeBytes(bytes);
        TxtSemImagem.Visibility = bytes is null ? Visibility.Visible : Visibility.Collapsed;
        BtnRemoverImagem.IsEnabled = SldLarguraImagem.IsEnabled = bytes is not null;
        if (marcarAlterado && !_carregando) _editorAlterado = true;
    }

    void SldLarguraImagem_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (TxtLarguraImagem is null) return; // durante a criação da janela
        TxtLarguraImagem.Text = $"{SldLarguraImagem.Value:0}%";
        if (!_carregando) _editorAlterado = true;
    }

    void AbrirNoEditor(int indice)
    {
        var q = Questoes[indice];
        _carregando = true;
        TxtEnunciado.Text = q.Enunciado;
        RbObjetiva.IsChecked = q.Objetiva;
        RbAberta.IsChecked = q.Aberta;
        RbVF.IsChecked = q.VerdadeiroFalso;
        _itensVF.Clear();
        foreach (var item in q.Itens) _itensVF.Add(new ItemVFEditor(item));
        _imagensAlternativas = (byte[]?[])q.ImagensAlternativas.Clone();
        CmbTamanhoImagens.SelectedIndex = (int)q.TamanhoImagensAlternativas;
        MostrarImagensAlternativas();
        TxtValor.Text = Valor(q.Valor);
        for (int i = 0; i < Questao.MaxAlternativas; i++)
        {
            _alternativas[i].Text = q.Alternativas[i];
            _corretas[i].IsChecked = i == q.Correta;
        }
        TxtLinhas.Text = q.LinhasResposta.ToString();
        CmbDisciplina.Text = q.Disciplina;
        CmbConteudo.Text = q.Conteudo;
        ChkNoBanco.IsChecked = _banco.Buscar(q.Id) is not null;
        SldLarguraImagem.Value = q.LarguraImagem;
        DefinirImagemEditor(q.Imagem, marcarAlterado: false);
        _carregando = false;
        _indiceEditando = indice;
        _editorAlterado = false;
        AjustarEditorAoTipo();
        AtualizarTituloEditor();
        TxtStatusEditor.Text = q.Objetiva && q.Correta >= NumAlternativas
            ? $"A resposta certa ({Letras.De(q.Correta)}) não existe com {NumAlternativas} alternativas. Escolha outra."
            : "";
    }

    /// <summary>Limpa o editor. Disciplina e conteúdo ficam, para cadastrar várias questões do mesmo assunto.</summary>
    void LimparEditor()
    {
        _carregando = true;
        TxtEnunciado.Clear();
        foreach (var t in _alternativas) t.Clear();
        foreach (var r in _corretas) r.IsChecked = false;
        RbObjetiva.IsChecked = true;
        TxtLinhas.Text = "6";
        _itensVF.Clear();
        _imagensAlternativas = new byte[]?[Questao.MaxAlternativas];
        CmbTamanhoImagens.SelectedIndex = (int)TamanhoImagens.Media;
        MostrarImagensAlternativas();
        if (!LerValor(TxtValor.Text, out _)) TxtValor.Text = "1"; // o valor fica, para cadastrar várias que valem o mesmo
        ChkNoBanco.IsChecked = true;
        SldLarguraImagem.Value = 60;
        DefinirImagemEditor(null, marcarAlterado: false);
        _carregando = false;
        _indiceEditando = -1;
        _editorAlterado = false;
        AjustarEditorAoTipo();
        AtualizarTituloEditor();
    }

    void AtualizarTituloEditor()
    {
        var editando = _indiceEditando >= 0;
        LblEditor.Text = editando ? $"Editando a questão {_indiceEditando + 1}" : "Nova questão";
        BtnSalvarQuestao.Content = editando ? "Salvar alterações" : "Adicionar questão";
    }

    bool EditorVazio =>
        (string.IsNullOrWhiteSpace(TxtEnunciado.Text) || TxtEnunciado.Text == EnunciadoVF) && _alternativas.All(t => string.IsNullOrWhiteSpace(t.Text))
        && _itensVF.All(i => string.IsNullOrWhiteSpace(i.Texto)) && _imagemEditor is null && _imagensAlternativas.All(b => b is null);

    bool PodeDescartarEditor()
    {
        if (!_editorAlterado || EditorVazio) return true;
        var r = MessageBox.Show(this, "A questão no editor tem alterações não salvas. Descartar?",
            "Alterações não salvas", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        return r == MessageBoxResult.Yes;
    }

    void BtnSalvarQuestao_Click(object sender, RoutedEventArgs e) => SalvarQuestaoDoEditor();

    void SalvarQuestaoDoEditor()
    {
        var aberta = RbAberta.IsChecked == true;
        if (aberta && !(int.TryParse(TxtLinhas.Text.Trim(), out var linhas) && linhas is >= 1 and <= Questao.MaxLinhas))
        {
            Status(TxtStatusEditor, $"Não salvo: o número de linhas deve ficar entre 1 e {Questao.MaxLinhas}.", erro: true);
            return;
        }
        var valor = _indiceEditando >= 0 ? Questoes[_indiceEditando].Valor : 1;
        if (_estado.Prova.UsarValores && !LerValor(TxtValor.Text, out valor))
        {
            Status(TxtStatusEditor, "Não salvo: o valor da questão deve ficar entre 0,01 e 100 pontos.", erro: true);
            return;
        }
        var itens = _itensVF.Select(i => new ItemVF { Texto = i.Texto.Trim(), Verdadeiro = i.Verdadeiro }).ToList();
        while (itens.Count > 0 && itens[^1].Texto.Length == 0) itens.RemoveAt(itens.Count - 1); // os do fim, não usados
        var q = new Questao
        {
            Id = _indiceEditando >= 0 ? Questoes[_indiceEditando].Id : Questao.NovoId(),
            Tipo = TipoNoEditor,
            Itens = itens,
            ImagensAlternativas = (byte[]?[])_imagensAlternativas.Clone(),
            TamanhoImagensAlternativas = (TamanhoImagens)Math.Max(0, CmbTamanhoImagens.SelectedIndex),
            Valor = valor,
            Enunciado = TxtEnunciado.Text.Trim(),
            Alternativas = _alternativas.Select(t => t.Text.Trim()).ToArray(),
            Correta = Array.FindIndex(_corretas, r => r.IsChecked == true),
            LinhasResposta = aberta ? int.Parse(TxtLinhas.Text.Trim()) : 6,
            Disciplina = CmbDisciplina.Text.Trim(),
            Conteudo = CmbConteudo.Text.Trim(),
            Imagem = _imagemEditor,
            LarguraImagem = (int)SldLarguraImagem.Value,
        };

        var problemas = q.Validar(NumAlternativas);
        problemas.AddRange(EquacoesComErro(q, NumAlternativas));
        if (problemas.Count > 0)
        {
            Status(TxtStatusEditor, "Não salvo: " + string.Join("; ", problemas) + ".", erro: true);
            return;
        }

        var noBanco = ChkNoBanco.IsChecked == true;
        if (noBanco)
        {
            _banco.Gravar(q);
            PersistirBanco();
        }
        var sufixo = noBanco ? " (e no banco)" : "";

        if (_indiceEditando < 0)
        {
            Questoes.Add(q);
            Persistir();
            LimparEditor();
            AtualizarLista();
            Status(TxtStatusEditor, $"✓ Questão {Questoes.Count} adicionada{sufixo}.");
            TxtEnunciado.Focus();
        }
        else
        {
            Questoes[_indiceEditando] = q;
            Persistir();
            _editorAlterado = false;
            AtualizarLista(_indiceEditando);
            Status(TxtStatusEditor, $"✓ Questão {_indiceEditando + 1} atualizada{sufixo}.");
        }
    }

    // ---------- Geração ----------

    /// <summary>Confere os dados para gerar. <paramref name="exigirSenha"/> é falso na pré-visualização.</summary>
    DadosProva? DadosParaGerar(bool exigirSenha)
    {
        var erros = new List<string>();
        if (!int.TryParse(TxtVersoes.Text.Trim(), out var versoes) || versoes is < 1 or > DadosProva.MaxVersoes)
            erros.Add($"O número de versões deve ser um inteiro entre 1 e {DadosProva.MaxVersoes}.");
        if (!int.TryParse(TxtMatricula.Text.Trim(), out var digitos) || digitos is < 0 or > DadosProva.MaxDigitosMatricula)
            erros.Add($"Os dígitos da matrícula devem ficar entre 0 e {DadosProva.MaxDigitosMatricula}.");
        if (RbAltOutro.IsChecked == true &&
            !(int.TryParse(TxtAltOutro.Text.Trim(), out var alt) && alt is >= DadosProva.MinAlternativas and <= Questao.MaxAlternativas))
            erros.Add($"O número de alternativas deve ficar entre {DadosProva.MinAlternativas} e {Questao.MaxAlternativas}.");
        if (exigirSenha)
        {
            if (PwdSenha.Password.Length < 4)
                erros.Add("A senha precisa ter ao menos 4 caracteres.");
            else if (PwdSenha.Password != PwdConfirma.Password)
                erros.Add("A senha e a confirmação não conferem.");
        }

        var dados = _estado.Prova.Clonar();
        dados.Versoes = Math.Clamp(versoes, 1, DadosProva.MaxVersoes);
        erros.AddRange(dados.Validar().Where(m => !m.StartsWith("O número de versões")));

        if (erros.Count > 0)
        {
            MessageBox.Show(this, string.Join("\n", erros), "Confira os dados", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }

        if (_editorAlterado && !EditorVazio)
        {
            var r = MessageBox.Show(this,
                "A questão aberta no editor tem alterações não salvas e não entrará na prova assim. Continuar mesmo assim?",
                "Alterações não salvas", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) return null;
        }
        return dados;
    }

    async void BtnPrevia_Click(object sender, RoutedEventArgs e)
    {
        var dados = DadosParaGerar(exigirSenha: false);
        if (dados is null) return;
        dados.Versoes = 1;
        var caminho = Path.Combine(Path.GetTempPath(), "NotaCerta", $"previa-{DateTime.Now:HHmmss}.pdf");
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            await Task.Run(() =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
                // Senha aleatória descartada: a prévia não serve para corrigir.
                var versoes = GeradorVersoes.Gerar(dados, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)));
                GeradorPdf.Salvar(dados, versoes, caminho, previa: true);
            });
            Process.Start(new ProcessStartInfo(caminho) { UseShellExecute = true });
            Status(TxtStatus, "Pré-visualização aberta (uma versão, com marca d'água).");
        }
        catch (Exception ex)
        {
            Status(TxtStatus, "Falha ao gerar a pré-visualização: " + ex.Message, erro: true);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    async void BtnGerar_Click(object sender, RoutedEventArgs e)
    {
        var dados = DadosParaGerar(exigirSenha: true);
        if (dados is null) return;

        var dialogo = new SaveFileDialog
        {
            Title = "Salvar provas em PDF",
            Filter = "PDF (*.pdf)|*.pdf",
            FileName = NomeDeArquivo(dados.Titulo) + ".pdf",
        };
        if (dialogo.ShowDialog(this) != true) return;

        var caminho = dialogo.FileName;
        var senha = PwdSenha.Password;
        IsEnabled = false;
        Mouse.OverrideCursor = Cursors.Wait;
        Status(TxtStatus, $"Gerando {dados.Versoes} versão(ões)…");
        try
        {
            await Task.Run(() =>
            {
                var geradas = GeradorVersoes.Gerar(dados, senha);
                GeradorPdf.Salvar(dados, geradas, caminho);
                Armazenamento.RegistrarGerada(dados.Titulo, geradas);
            });
        }
        catch (IOException ex)
        {
            Status(TxtStatus, "Falha ao gravar o PDF.", erro: true);
            MessageBox.Show(this, $"Não foi possível gravar o arquivo. Ele pode estar aberto em outro programa.\n\n{ex.Message}",
                "Erro", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        catch (Exception ex)
        {
            Status(TxtStatus, "Falha ao gerar o PDF.", erro: true);
            MessageBox.Show(this, ex.Message, "Erro ao gerar o PDF", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        finally
        {
            Mouse.OverrideCursor = null;
            IsEnabled = true;
        }

        Status(TxtStatus, $"✓ PDF gerado: {Path.GetFileName(caminho)}");
        var abrir = MessageBox.Show(this,
            $"PDF gerado com {dados.Versoes} versão(ões) de {dados.Questoes.Count} questões.\n\n" +
            "Guarde a senha: sem ela não é possível corrigir pelo QR Code.\n\nAbrir o arquivo agora?",
            "Provas geradas", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (abrir == MessageBoxResult.Yes)
            Process.Start(new ProcessStartInfo(caminho) { UseShellExecute = true });
    }

    internal static string NomeDeArquivo(string titulo)
    {
        var invalidos = Path.GetInvalidFileNameChars();
        var limpo = new string(titulo.Trim().Select(c => invalidos.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(limpo) ? "provas" : limpo;
    }

    void BtnCorrigir_Click(object sender, RoutedEventArgs e) =>
        new CorrecaoLoteWindow(_estado.Prova.Titulo, _estado.Alunos, lista => { _estado.Alunos = lista; Persistir(); }) { Owner = this }.Show();

    void BtnImportarQuestoes_Click(object sender, RoutedEventArgs e)
    {
        var janela = new ImportarQuestoesWindow(NumAlternativas, _estado.Prova.Titulo) { Owner = this };
        if (janela.ShowDialog() != true) return;
        if (janela.Escolhidas.Count > 0)
        {
            if (!PodeDescartarEditor()) return;
            AdicionarNaProva(janela.Escolhidas, "importada(s)");
        }
        if (janela.Cabecalho is { } cab)
        {
            var antes = janela.Escolhidas.Count > 0 ? TxtStatus.Text + " " : "";
            UsarCabecalho(cab);
            TxtStatus.Text = antes + TxtStatus.Text;
        }
    }

    // ---------- Reiniciar ----------

    void BtnReiniciar_Click(object sender, RoutedEventArgs e)
    {
        var janela = new ReiniciarWindow(Questoes.Count, _banco.Questoes.Count) { Owner = this };
        if (janela.ShowDialog() != true) return;

        string? copia;
        try
        {
            copia = Armazenamento.GuardarCopiaDeSeguranca();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Não foi possível guardar a cópia de segurança, então nada foi apagado.\n\n" + ex.Message,
                "Reiniciar", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var tema = _estado.TemaEscuro;
        _estado.Prova = new DadosProva();
        _estado.TemaEscuro = tema;
        if (janela.ApagarBanco)
        {
            _banco.Questoes.Clear();
            PersistirBanco();
        }
        Persistir();

        // Recarrega a tela a partir do estado limpo.
        _carregando = true;
        TxtInstituicao.Text = "";
        TxtTitulo.Text = "";
        TxtVersoes.Text = _estado.Prova.Versoes.ToString();
        TxtMatricula.Text = _estado.Prova.DigitosMatricula.ToString();
        RbAlt5.IsChecked = NumAlternativas == 5;
        RbAlt4.IsChecked = NumAlternativas == 4;
        TxtAltOutro.Text = "";
        RbCabPadrao.IsChecked = true;
        RbCabAnexo.IsChecked = false;
        _carregando = false;
        MostrarOpcoes();
        CarregarFormatacao();
        MostrarLogo();
        MostrarCabecalho();
        LimparEditor();
        AtualizarLista();

        Status(TxtStatus, copia is null
            ? "✓ Tudo reiniciado."
            : $"✓ Tudo reiniciado. Uma cópia do que havia foi guardada em {copia}");
    }

    void BtnBanco_Click(object sender, RoutedEventArgs e)
    {
        if (!PodeDescartarEditor()) return;
        var janela = new BancoQuestoesWindow(_banco, Questoes, NumAlternativas) { Owner = this };
        janela.ShowDialog();
        PersistirBanco();
        LimparEditor();
        if (janela.SubstituirProva && janela.ParaAdicionar.Count > 0)
        {
            Questoes.Clear();
            AdicionarNaProva(janela.ParaAdicionar, "sorteada(s) do banco");
        }
        else if (janela.ParaAdicionar.Count > 0)
            AdicionarNaProva(janela.ParaAdicionar, "adicionada(s) do banco");
        else
            AtualizarLista();
    }

    void AdicionarNaProva(IReadOnlyList<Questao> novas, string verbo)
    {
        var ids = Questoes.Select(q => q.Id).ToHashSet();
        var aceitas = novas.Where(q => ids.Add(q.Id)).Select(q => q.Clonar()).ToList();
        var repetidas = novas.Count - aceitas.Count;

        var inicio = Questoes.Count;
        Questoes.AddRange(aceitas);
        Persistir();
        LimparEditor();
        AtualizarLista();
        var pendentes = aceitas.Count(q => q.Validar(NumAlternativas).Count > 0);
        var texto = aceitas.Count == 0
            ? "Nenhuma questão nova: as escolhidas já estavam na prova."
            : $"✓ {aceitas.Count} questão(ões) {verbo} (nº {inicio + 1} a {Questoes.Count}).";
        if (repetidas > 0 && aceitas.Count > 0) texto += $" {repetidas} já estavam na prova.";
        if (pendentes > 0) texto += $" {pendentes} precisam de revisão no editor.";
        Status(TxtStatus, texto, erro: pendentes > 0);
    }

    // ---------- Arquivo da prova (JSON) ----------

    void BtnExportar_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new SaveFileDialog
        {
            Title = "Salvar prova",
            Filter = "Prova NotaCerta (*.json)|*.json",
            FileName = NomeDeArquivo(_estado.Prova.Titulo) + ".json",
        };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            Armazenamento.ExportarProva(_estado.Prova, dialogo.FileName);
            Status(TxtStatus, $"✓ Prova salva com {Questoes.Count} questões.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status(TxtStatus, "Falha ao salvar: " + ex.Message, erro: true);
        }
    }

    void BtnImportar_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog
        {
            Title = "Abrir prova",
            Filter = "Prova NotaCerta (*.json)|*.json|Todos os arquivos|*.*",
        };
        if (dialogo.ShowDialog(this) != true) return;

        DadosProva importada;
        try
        {
            importada = Armazenamento.ImportarProva(dialogo.FileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(this, ex.Message, "Não foi possível abrir", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var substituir = false;
        if (Questoes.Count > 0)
        {
            var r = MessageBox.Show(this,
                $"O arquivo tem {importada.Questoes.Count} questões.\n\n" +
                "Sim: substituir as questões atuais.\nNão: adicionar ao final da lista.",
                "Abrir prova", MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.No);
            if (r == MessageBoxResult.Cancel) return;
            substituir = r == MessageBoxResult.Yes;
        }
        if (!PodeDescartarEditor()) return;

        if (substituir) Questoes.Clear();
        var ids = Questoes.Select(q => q.Id).ToHashSet();
        foreach (var q in importada.Questoes)
        {
            if (!ids.Add(q.Id)) q.Id = Questao.NovoId();
            Questoes.Add(q);
        }

        if (string.IsNullOrWhiteSpace(_estado.Prova.Titulo) && string.IsNullOrWhiteSpace(_estado.Prova.Instituicao))
        {
            _carregando = true;
            TxtInstituicao.Text = _estado.Prova.Instituicao = importada.Instituicao;
            TxtTitulo.Text = _estado.Prova.Titulo = importada.Titulo;
            _estado.Prova.Logo ??= importada.Logo;
            _estado.Prova.CabecalhoAnexo ??= importada.CabecalhoAnexo;
            _estado.Prova.Formatacao = importada.Formatacao.Clonar();
            _estado.Prova.EmbaralharQuestoes = importada.EmbaralharQuestoes;
            _estado.Prova.EmbaralharAlternativas = importada.EmbaralharAlternativas;
            _estado.Prova.UsarValores = importada.UsarValores;
            MostrarOpcoes();
            _carregando = false;
            MostrarLogo();
            MostrarCabecalho();
            CarregarFormatacao();
        }

        Persistir();
        LimparEditor();
        AtualizarLista();
        Status(TxtStatus, $"✓ {importada.Questoes.Count} questões carregadas.");
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!PodeDescartarEditor()) e.Cancel = true;
    }

    static void Status(TextBlock alvo, string mensagem, bool erro = false)
    {
        alvo.Text = mensagem;
        alvo.SetResourceReference(TextBlock.ForegroundProperty, erro ? "CorErro" : "CorSucesso");
    }
}
