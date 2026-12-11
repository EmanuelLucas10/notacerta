using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NotaCerta.Celular;
using NotaCerta.Core;
using NotaCerta.Core.Importacao;

namespace NotaCerta;

public sealed class ItemImportado
{
    public required QuestaoDetectada Detectada { get; init; }
    public bool Incluir { get; set; } = true;

    public string Titulo
    {
        get
        {
            var q = Detectada.Questao;
            var tipo = q.Objetiva ? $"{q.Alternativas.Count(a => a.Length > 0)} alternativas" : "aberta";
            var enunciado = q.Enunciado.Length > 160 ? q.Enunciado[..160] + "…" : q.Enunciado;
            return $"{Detectada.NumeroOriginal}. {enunciado}  ({tipo})";
        }
    }

    public string Detalhe
    {
        get
        {
            var q = Detectada.Questao;
            if (!q.Objetiva) return "";
            return string.Join("   ", q.Alternativas.Select((a, i) => (a, i)).Where(x => x.a.Length > 0)
                .Select(x => $"{Letras.De(x.i)}) {(x.a.Length > 40 ? x.a[..40] + "…" : x.a)}{(x.i == q.Correta ? " ✓" : "")}"));
        }
    }

    public string Avisos => string.Join("; ", Detectada.Avisos);
    public Visibility VisibilidadeAvisos => Detectada.Avisos.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
}

public partial class ImportarQuestoesWindow : Window
{
    readonly int _numAlternativas;
    readonly bool _permitirCabecalho;
    readonly List<FotoRecebida> _fotos = [];
    /// <summary>Arquivos e fotos já lidos, na ordem: de onde o cabeçalho pode ser recortado.</summary>
    readonly List<string> _fontes = [];
    int _fotosLidas;
    bool _ocupado;

    /// <summary>Questões escolhidas, quando a janela fecha com "Adicionar à prova".</summary>
    public List<Questao> Escolhidas { get; } = [];

    /// <summary>Cabeçalho recortado de um arquivo ou foto, se o professor quis importar.</summary>
    public BitmapSource? Cabecalho { get; private set; }

    public ImportarQuestoesWindow(int numAlternativas, string titulo, bool permitirCabecalho = true)
    {
        InitializeComponent();
        _numAlternativas = numAlternativas;
        _permitirCabecalho = permitirCabecalho;
        if (!permitirCabecalho) PainelCabecalho.Visibility = Visibility.Collapsed;
        Celular.Modo = ModoSessao.Importacao;
        Celular.Titulo = titulo;
        Celular.SessaoIniciada += s =>
        {
            s.FotoRecebida += f => Dispatcher.InvokeAsync(() =>
            {
                _fotos.Add(f);
                s.Informar(f.Id, EstadoFoto.Recebida, $"Página {_fotos.Count} recebida");
                AtualizarBotaoFotos();
            });
            s.Concluido += () => Dispatcher.InvokeAsync(() => BtnProcessarFotos_Click(this, new RoutedEventArgs()));
        };
        AtualizarMotor();
    }

    void AtualizarMotor()
    {
        if (MotorIndra.Instalado)
        {
            TxtMotor.Text = "Usando o Indra OCR (Datalab).";
            BtnInstalarIndra.Visibility = Visibility.Collapsed;
        }
        else
        {
            TxtMotor.Text = OcrWindows.Disponivel
                ? "Indra OCR não instalado: usando o OCR do Windows por enquanto. O Indra costuma ler melhor."
                : "Nenhum OCR disponível. Instale o Indra OCR para ler fotos e PDFs escaneados.";
            BtnInstalarIndra.Visibility = Visibility.Visible;
        }
    }

    void AtualizarBotaoFotos()
    {
        var novas = _fotos.Count - _fotosLidas;
        BtnProcessarFotos.Content = $"Ler fotos recebidas ({novas})";
        BtnProcessarFotos.IsEnabled = novas > 0 && !_ocupado;
    }

    async void BtnArquivo_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog
        {
            Title = "Arquivo(s) com as questões",
            Filter = "Provas|*.pdf;*.docx;*.odt;*.txt;*.md;*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|Todos os arquivos|*.*",
            Multiselect = true,
        };
        if (dialogo.ShowDialog(this) != true) return;
        await LerAsync(dialogo.FileNames);
    }

    async void BtnProcessarFotos_Click(object sender, RoutedEventArgs e)
    {
        if (_ocupado) return;
        var novas = _fotos.Skip(_fotosLidas).OrderBy(f => f.Ordem).ToList();
        if (novas.Count == 0) return;
        _fotosLidas = _fotos.Count;
        AtualizarBotaoFotos();
        var sessao = Celular.Sessao;
        foreach (var f in novas) sessao?.Informar(f.Id, EstadoFoto.Processando, "Lendo o texto no computador…");
        var ok = await LerAsync(novas.Select(f => f.Caminho).ToList());
        foreach (var f in novas)
            sessao?.Informar(f.Id, ok ? EstadoFoto.Concluida : EstadoFoto.Erro, ok ? "✓ Texto lido no computador" : "Falha ao ler; veja o computador");
    }

    /// <summary>Extrai o texto (direto ou por OCR), junta ao campo de texto e analisa as questões.</summary>
    async Task<bool> LerAsync(IReadOnlyList<string> caminhos)
    {
        Ocupado(true, $"Lendo {caminhos.Count} arquivo(s)…");
        try
        {
            var textos = await Task.Run(() => ExtrairTextosAsync(caminhos));
            var novo = string.Join("\n\n", textos.Where(t => t.Trim().Length > 0));
            if (novo.Trim().Length == 0)
            {
                Status("Nenhum texto encontrado nesses arquivos.", erro: true);
                return false;
            }
            TxtTexto.Text = TxtTexto.Text.Trim().Length == 0 ? novo : TxtTexto.Text.TrimEnd() + "\n\n" + novo;
            Analisar();
            var primeiraLeitura = _fontes.Count == 0;
            _fontes.AddRange(caminhos);
            BtnRecortar.IsEnabled = _permitirCabecalho;
            // Abre o recorte sozinho só na primeira leitura: a primeira página é onde está o cabeçalho.
            if (_permitirCabecalho && primeiraLeitura && Cabecalho is null && ChkCabecalho.IsChecked == true)
                _ = Dispatcher.InvokeAsync(() => RecortarAsync(caminhos), System.Windows.Threading.DispatcherPriority.Background);
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException
                                       or InvalidDataException or UnauthorizedAccessException or ArgumentException
                                       or System.Runtime.InteropServices.COMException)
        {
            Status(ex.Message, erro: true);
            return false;
        }
        finally
        {
            Ocupado(false, null);
        }
    }

    async Task<List<string>> ExtrairTextosAsync(IReadOnlyList<string> caminhos)
    {
        var textos = new string?[caminhos.Count];
        var paraOcr = new List<int>();
        for (int i = 0; i < caminhos.Count; i++)
        {
            textos[i] = ExtratorTexto.Extrair(caminhos[i]);
            if (textos[i] is null) paraOcr.Add(i);
        }
        if (paraOcr.Count == 0) return textos.Select(t => t ?? "").ToList();

        if (MotorIndra.Instalado)
        {
            Dispatcher.Invoke(() => Status($"Indra OCR lendo {paraOcr.Count} página(s)/arquivo(s)… (a primeira vez demora mais)"));
            var temp = Path.Combine(Path.GetTempPath(), "NotaCerta", "ocr-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(temp);
            try
            {
                // Imagens viram JPEG sem transparência e com nome único; PDFs vão direto.
                var entradas = paraOcr.Select((i, n) =>
                {
                    var origem = caminhos[i];
                    if (!ExtratorTexto.EhImagem(origem)) return origem;
                    var destino = Path.Combine(temp, $"p{n:0000}.jpg");
                    Imagens.SalvarJpegFundoBranco(Imagens.Abrir(origem), destino);
                    return destino;
                }).ToList();
                var lidos = await MotorIndra.ReconhecerVariosAsync(entradas, CancellationToken.None);
                for (int k = 0; k < paraOcr.Count; k++) textos[paraOcr[k]] = lidos[k];
            }
            finally
            {
                try { Directory.Delete(temp, recursive: true); } catch (IOException) { }
            }
        }
        else if (OcrWindows.Disponivel)
        {
            foreach (var i in paraOcr)
            {
                Dispatcher.Invoke(() => Status($"OCR do Windows lendo {Path.GetFileName(caminhos[i])}…"));
                textos[i] = ExtratorTexto.EhImagem(caminhos[i])
                    ? await OcrWindows.ReconhecerImagemAsync(caminhos[i])
                    : await OcrWindows.ReconhecerPdfAsync(caminhos[i]);
            }
        }
        else
        {
            throw new InvalidOperationException("Há imagens ou PDFs escaneados, mas nenhum OCR está disponível. Instale o Indra OCR.");
        }
        return textos.Select(t => t ?? "").ToList();
    }

    void BtnAnalisar_Click(object sender, RoutedEventArgs e) => Analisar();

    void Analisar()
    {
        var encontradas = AnalisadorQuestoes.Analisar(TxtTexto.Text, _numAlternativas);
        LstEncontradas.ItemsSource = encontradas.Select(d => new ItemImportado { Detectada = d }).ToList();
        LblEncontradas.Text = $"Questões encontradas ({encontradas.Count})";
        BtnAdicionar.IsEnabled = encontradas.Count > 0 || Cabecalho is not null;
        var comAviso = encontradas.Count(d => d.Avisos.Count > 0);
        Status(encontradas.Count == 0
            ? "Nenhuma questão reconhecida. Confira se estão numeradas (1., 2., …) e com alternativas a), b), …"
            : $"{encontradas.Count} questão(ões) encontrada(s)" + (comAviso > 0 ? $", {comAviso} com avisos." : "."),
            erro: encontradas.Count == 0);
    }

    void BtnAdicionar_Click(object sender, RoutedEventArgs e)
    {
        Escolhidas.Clear();
        if (LstEncontradas.ItemsSource is IEnumerable<ItemImportado> itens)
            Escolhidas.AddRange(itens.Where(i => i.Incluir).Select(i => i.Detectada.Questao));
        if (Escolhidas.Count == 0 && Cabecalho is null) { Status("Marque ao menos uma questão.", erro: true); return; }
        DialogResult = true;
    }

    // ---------- Cabeçalho ----------

    async void BtnRecortar_Click(object sender, RoutedEventArgs e) => await RecortarAsync(_fontes);

    /// <summary>Mostra as páginas dos arquivos/fotos e deixa o professor recortar o cabeçalho.</summary>
    async Task RecortarAsync(IReadOnlyList<string> caminhos)
    {
        if (_ocupado || caminhos.Count == 0) return;
        Ocupado(true, "Preparando as páginas para o recorte…");
        var paginas = new List<PaginaRecorte>();
        var falhas = new List<string>();
        try
        {
            // Até 12 páginas no total; de cada arquivo, as 4 primeiras (o cabeçalho fica no começo).
            foreach (var c in caminhos)
            {
                if (paginas.Count >= 12) break;
                var nome = Path.GetFileName(c);
                try
                {
                    var imgs = await Imagens.PaginasDoArquivoAsync(c, Math.Min(4, 12 - paginas.Count));
                    for (int i = 0; i < imgs.Count; i++)
                        paginas.Add(new PaginaRecorte(imgs.Count > 1 ? $"{nome}, página {i + 1}" : nome, imgs[i]));
                }
                catch (Exception ex) when (ex is IOException or NotSupportedException or InvalidDataException or ArgumentException
                                               or UnauthorizedAccessException or InvalidOperationException
                                               or System.Runtime.InteropServices.COMException or FileFormatException)
                {
                    falhas.Add($"{nome}: {ex.Message}");
                }
            }
        }
        finally
        {
            Ocupado(false, null);
        }

        if (paginas.Count == 0)
        {
            Status("Não foi possível mostrar as páginas para recortar o cabeçalho. " + string.Join(" ", falhas), erro: true);
            return;
        }
        if (falhas.Count > 0) Status("Algumas páginas não puderam ser mostradas: " + string.Join(" ", falhas), erro: true);

        var janela = new RecorteCabecalhoWindow(paginas) { Owner = this };
        if (janela.ShowDialog() != true || janela.Recorte is null) return;
        Cabecalho = janela.Recorte;
        ImgCabecalho.Source = Cabecalho;
        ImgCabecalho.Visibility = Visibility.Visible;
        BtnDescartarCabecalho.Visibility = Visibility.Visible;
        TxtCabecalho.Text = "✓ Cabeçalho recortado. Ele vai para a prova ao clicar em “Adicionar à prova”.";
        BtnAdicionar.IsEnabled = true;
        Status("✓ Cabeçalho recortado.");
    }

    void BtnDescartarCabecalho_Click(object sender, RoutedEventArgs e)
    {
        Cabecalho = null;
        ImgCabecalho.Source = null;
        ImgCabecalho.Visibility = Visibility.Collapsed;
        BtnDescartarCabecalho.Visibility = Visibility.Collapsed;
        TxtCabecalho.Text = "O recorte substitui o cabeçalho padrão da prova quando você clicar em “Adicionar à prova”.";
        BtnAdicionar.IsEnabled = LstEncontradas.Items.Count > 0;
    }

    async void BtnInstalarIndra_Click(object sender, RoutedEventArgs e)
    {
        Ocupado(true, "Procurando o Python…");
        try
        {
            await InstalacaoIndra.InstalarAsync(this, (s, erro) => Status(s, erro));
        }
        finally
        {
            Ocupado(false, null);
            AtualizarMotor();
        }
    }

    void Ocupado(bool sim, string? mensagem)
    {
        _ocupado = sim;
        Mouse.OverrideCursor = sim ? Cursors.AppStarting : null;
        if (mensagem is not null) Status(mensagem);
        AtualizarBotaoFotos();
    }

    void Status(string texto, bool erro = false)
    {
        TxtStatus.Text = texto;
        TxtStatus.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, erro ? "CorErro" : "CorTexto");
    }

    async void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        Mouse.OverrideCursor = null;
        await Celular.EncerrarAsync();
    }
}
