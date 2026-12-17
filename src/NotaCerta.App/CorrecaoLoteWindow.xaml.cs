using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NotaCerta.Celular;
using NotaCerta.Core;
using NotaCerta.Core.Importacao;

namespace NotaCerta;

/// <summary>Uma prova corrigida (uma linha da tabela).</summary>
public sealed class ResultadoProva : INotifyPropertyChanged
{
    string _nome = "";
    string _situacao = "";

    public int Ordem { get; init; }
    public string Id => "r" + Ordem;
    /// <summary>Celular que leu esta prova pela câmera ao vivo (para ele poder descartá-la).</summary>
    public string? Dispositivo { get; init; }
    public string Arquivo { get; init; } = "";
    public string IdProva { get; init; } = "";
    public string Matricula { get; init; } = "";
    public BitmapSource? ImagemNome { get; init; }
    public LeituraFolha? Leitura { get; init; }
    public ImagemCinza? Quadro { get; init; }
    public IReadOnlyList<int>? Gabarito { get; init; }
    public ResultadoCorrecao? Resultado { get; init; }
    public IReadOnlyList<string> Avisos { get; init; } = [];

    /// <summary>Nome editado na tabela: a leitura automática não mexe mais nele.</summary>
    public string Nome
    {
        get => _nome;
        set
        {
            if (value == _nome) return;
            _nome = value;
            NomeEditado = true;
            NomeEstado = EstadoNome.Digitado;
            Avisar();
        }
    }
    public string Situacao { get => _situacao; set { _situacao = value; Avisar(); } }

    // ---------- Nome lido pelo OCR ----------
    string _nomeInfo = "";
    EstadoNome _nomeEstado = EstadoNome.Nenhum;

    /// <summary>Linha do nome endireitada, em boa resolução, para o OCR.</summary>
    public ImagemCinza? RecorteNomeOcr { get; init; }
    public IReadOnlyList<LeituraOcrNome>? LeiturasNome { get; set; }
    public bool NomeEmBranco { get; set; }
    public bool NomeEditado { get; private set; }
    public bool NomeSeguro => NomeEstado == EstadoNome.Seguro;

    public EstadoNome NomeEstado
    {
        get => _nomeEstado;
        set { _nomeEstado = value; Avisar(); Avisar(nameof(NomeIcone)); Avisar(nameof(NomeCor)); }
    }

    public string NomeInfo
    {
        get => NomeEstado == EstadoNome.Digitado ? "Nome digitado por você" : _nomeInfo;
        set { _nomeInfo = value; Avisar(); }
    }

    public string NomeIcone => NomeEstado switch
    {
        EstadoNome.Lendo => "…",
        EstadoNome.Seguro => "✓",
        EstadoNome.Conferir => "?",
        EstadoNome.Digitado => "✎",
        EstadoNome.Vazio => "–",
        _ => "",
    };

    public System.Windows.Media.Brush NomeCor => NomeEstado switch
    {
        EstadoNome.Seguro => System.Windows.Media.Brushes.SeaGreen,
        EstadoNome.Conferir => System.Windows.Media.Brushes.DarkOrange,
        _ => System.Windows.Media.Brushes.Gray,
    };

    /// <summary>Nome vindo da leitura automática (não conta como edição).</summary>
    public void DefinirNomeAutomatico(string nome)
    {
        if (NomeEditado) return;
        _nome = nome;
        Avisar(nameof(Nome));
    }

    public string AcertosTexto => Resultado is null ? "" : $"{Resultado.Acertos}/{Resultado.Total}";
    public string NotaTexto => Resultado is null ? "" : Resultado.UsaValores
        ? $"{Resultado.Nota:0.##}/{Resultado.NotaMaxima:0.##}" : Resultado.Nota.ToString("0.0");

    public string Respostas => Leitura?.RespostasLidas ?? "";

    public event PropertyChangedEventHandler? PropertyChanged;
    void Avisar([CallerMemberName] string? p = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

public enum EstadoNome { Nenhum, Lendo, Seguro, Conferir, Vazio, Digitado }

public partial class CorrecaoLoteWindow : Window
{
    readonly LeitorNomes _leitorNomes = new();
    List<Aluno> _alunos;
    readonly Action<List<Aluno>> _salvarAlunos;
    readonly ObservableCollection<ResultadoProva> _resultados = [];
    readonly Channel<(string Caminho, string? IdFoto, string Senha)> _fila = Channel.CreateUnbounded<(string, string?, string)>();
    readonly Dictionary<(string Qr, string Senha), GabaritoDecodificado> _gabaritos = [];
    readonly CorrecaoAoVivo _aoVivo = new();
    readonly CancellationTokenSource _cancelar = new();
    string? _senhaPc;
    int _contador;
    bool _fechando;

    public CorrecaoLoteWindow(string titulo, List<Aluno> alunos, Action<List<Aluno>> salvarAlunos)
    {
        InitializeComponent();
        _alunos = alunos;
        _salvarAlunos = salvarAlunos;
        _leitorNomes.Aquecer();          // os modelos carregam enquanto o professor prepara o celular
        AtualizarNomes();
        GradeResultados.ItemsSource = _resultados;
        Celular.Modo = ModoSessao.Correcao;
        Celular.Titulo = titulo;
        Celular.SessaoIniciada += s =>
        {
            s.FotoRecebida += f => _fila.Writer.TryWrite((f.Caminho, f.Id, f.Senha));
            s.AnalisarQuadro = AnalisarQuadroAsync;
            s.Descartar = DescartarAsync;
        };
        _ = Task.Run(ProcessarFilaAsync);
        AtualizarResumo();
        TxtLinkSite.Text = EnderecoSite;
        ImgQrSite.Source = Imagens.Qr(EnderecoSite);
    }

    /// <summary>Site de correção que roda só no celular (src/NotaCerta.Web, publicado no Netlify).</summary>
    const string EnderecoSite = "https://notacerta10.netlify.app/";

    void LinkSite_Click(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(EnderecoSite) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show(this, "Não foi possível abrir o navegador: " + ex.Message, "NotaCerta"); }
    }

    void BtnArquivos_Click(object sender, RoutedEventArgs e)
    {
        if (_senhaPc is null)
        {
            var janela = new SenhaWindow { Owner = this };
            if (janela.ShowDialog() != true) return;
            _senhaPc = janela.Senha;
        }
        var dialogo = new OpenFileDialog
        {
            Title = "Fotos ou digitalizações das provas",
            Filter = "Imagens|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff|Todos os arquivos|*.*",
            Multiselect = true,
        };
        if (dialogo.ShowDialog(this) != true) return;
        foreach (var arquivo in dialogo.FileNames) _fila.Writer.TryWrite((arquivo, null, _senhaPc));
    }

    void BtnManual_Click(object sender, RoutedEventArgs e) => new CorrecaoWindow { Owner = this }.Show();

    // ---------- Câmera ao vivo: cada quadro chega aqui, numa thread do servidor ----------

    async Task<RespostaQuadro> AnalisarQuadroAsync(QuadroCamera q)
    {
        if (_fechando) return new RespostaQuadro("encerrada", "A correção foi fechada no computador.");
        ImagemCinza foto;
        try
        {
            foto = Imagens.ParaCinza(Imagens.DeBytes(q.Imagem)).Reduzir(3000);
        }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException or FileFormatException or InvalidOperationException or IOException)
        {
            return new RespostaQuadro("procurando", "Imagem da câmera ilegível.");
        }

        var a = _aoVivo.Analisar(foto, q.Senha, q.Dispositivo, q.AceitarMesmaFolha);
        var cantos = a.Cantos?.SelectMany(p => new[] { p.X / foto.Largura, p.Y / foto.Altura }).ToArray();
        var estado = a.Estado.ToString().ToLowerInvariant();
        if (a.Estado != EstadoAoVivo.Pronto)
            return new RespostaQuadro(estado, a.Mensagem, cantos);

        // Confirmada: guarda o quadro, monta o resultado e o põe na tabela.
        var ordem = Interlocked.Increment(ref _contador);
        var caminho = Path.Combine(Celular.Dispatcher.Invoke(() => Celular.Sessao?.PastaFotos) ?? Path.GetTempPath(), $"camera-{ordem:0000}.jpg");
        try { await File.WriteAllBytesAsync(caminho, q.Imagem); }
        catch (IOException) { }

        var r = Montar(ordem, caminho, foto, a.Leitura!, a.Gabarito!, a.Correcao!, q.Dispositivo);
        string? imagem = null;
        await Dispatcher.InvokeAsync(() =>
        {
            Adicionar(r);
            if (r.Quadro is not null) imagem = JpegDataUrl(Imagens.QuadroAnotado(r.Quadro, r.Leitura!, r.Gabarito));
        });
        // O nome costuma sair em décimos de segundo; espera um pouco para ele aparecer no celular.
        // Se demorar (modelos ainda carregando), o celular recebe o resultado sem nome e o PC completa depois.
        var nome = PreencherNomeAsync(r);
        await Task.WhenAny(nome, Task.Delay(TimeSpan.FromSeconds(2.5)));

        var c = r.Resultado!;
        var avisos = r.Avisos.ToList();
        if (r.Situacao.StartsWith("Repetida", StringComparison.Ordinal))
            avisos.Insert(0, $"Uma prova com o mesmo ID ({r.IdProva}) e a mesma matrícula já tinha sido lida.");
        return new RespostaQuadro(estado, a.Mensagem, cantos,
            Id: r.Id, IdProva: r.IdProva, Matricula: r.Matricula,
            Acertos: c.Acertos, Total: c.Total, Nota: Math.Round(c.Nota, 2), NotaMaxima: c.UsaValores ? c.NotaMaxima : null, ValorAbertas: c.ValorAbertas, EmBranco: c.EmBranco, Anuladas: c.Anuladas,
            Itens: c.Itens.Select(i => new ItemResposta(i.Rotulo,
                i.Anulada ? "várias" : i.LetraMarcada?.ToString() ?? "–", i.LetraCorreta.ToString(), i.Acertou)).ToList(),
            Avisos: avisos, Imagem: imagem,
            Nome: nome.IsCompleted && r.Nome.Length > 0 ? r.Nome : null, NomeSeguro: r.NomeSeguro);
    }

    async Task<bool> DescartarAsync(string dispositivo, string id)
    {
        var ok = await Dispatcher.InvokeAsync(() =>
        {
            var r = _resultados.FirstOrDefault(x => x.Id == id && x.Dispositivo == dispositivo);
            if (r is null) return false;
            _resultados.Remove(r);
            AtualizarResumo();
            return true;
        });
        if (ok) _aoVivo.Esquecer(dispositivo);
        return ok;
    }

    static string JpegDataUrl(BitmapSource bmp)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = 82 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return "data:image/jpeg;base64," + Convert.ToBase64String(ms.ToArray());
    }

    // ---------- Fotos (do celular sem câmera ao vivo, ou do computador) ----------

    async Task ProcessarFilaAsync()
    {
        try
        {
            await foreach (var (caminho, idFoto, senha) in _fila.Reader.ReadAllAsync(_cancelar.Token))
            {
                var sessao = Celular.Dispatcher.Invoke(() => Celular.Sessao);
                if (idFoto is not null) sessao?.Informar(idFoto, EstadoFoto.Processando, "Lendo o gabarito…");
                var ordem = Interlocked.Increment(ref _contador);
                var resultado = Processar(caminho, ordem, senha);
                if (idFoto is not null)
                {
                    var ok = resultado.Resultado is not null;
                    sessao?.Informar(idFoto, ok ? EstadoFoto.Concluida : EstadoFoto.Erro,
                        ok ? $"✓ Prova {resultado.IdProva}: {resultado.AcertosTexto} acertos{(resultado.Avisos.Count > 0 ? " · confira no PC" : "")}"
                           : resultado.Situacao + " Tire outra foto.");
                }
                await Dispatcher.InvokeAsync(() => Adicionar(resultado));
                _ = PreencherNomeAsync(resultado);
            }
        }
        catch (OperationCanceledException) { }
    }

    ResultadoProva Processar(string caminho, int ordem, string senha)
    {
        try
        {
            var foto = Imagens.ParaCinza(Imagens.Abrir(caminho)).Reduzir(3000);
            var leitura = LeitorFolha.Ler(foto);

            GabaritoDecodificado? gabarito;
            lock (_gabaritos) _gabaritos.TryGetValue((leitura.CodigoQr, senha), out gabarito);
            if (gabarito is null)
            {
                try
                {
                    gabarito = GabaritoCrypto.Decodificar(leitura.CodigoQr, senha);
                }
                catch (GabaritoInvalidoException ex)
                {
                    return Falha(ordem, caminho, $"Prova {leitura.IdProva}: " + (ex.SenhaIncorreta && senha.Length == 0
                        ? "falta a senha (digite-a no celular)." : ex.Message));
                }
                lock (_gabaritos) _gabaritos[(leitura.CodigoQr, senha)] = gabarito;
            }

            var correcao = Corretor.Corrigir(gabarito, leitura);
            return Montar(ordem, caminho, foto, leitura, gabarito, correcao, null);
        }
        catch (LeituraFolhaException ex)
        {
            return Falha(ordem, caminho, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ArgumentException or FileFormatException
                                       or UnauthorizedAccessException or InvalidOperationException)
        {
            return Falha(ordem, caminho, "Não foi possível abrir a imagem: " + ex.Message);
        }
    }

    static ResultadoProva Montar(int ordem, string caminho, ImagemCinza foto, LeituraFolha leitura,
                                 GabaritoDecodificado gabarito, ResultadoCorrecao correcao, string? dispositivo)
    {
        var nome = LeitorFolha.Retificar(foto, leitura.LayoutParaImagem, leitura.Layout.AreaNome, 2.5);
        var avisos = new List<string>();
        if (correcao.Anuladas > 0) avisos.Add($"{correcao.Anuladas} linha(s) com mais de uma marca");
        if (leitura.Layout.Info.Digitos > 0 && leitura.Matricula is null) avisos.Add("matrícula não preenchida");
        else if (leitura.Matricula?.Contains('?') == true) avisos.Add("matrícula incompleta");

        return new ResultadoProva
        {
            Ordem = ordem,
            Dispositivo = dispositivo,
            Arquivo = caminho,
            IdProva = leitura.IdProva,
            Matricula = leitura.Matricula ?? "",
            ImagemNome = Imagens.ParaBitmap(nome),
            Leitura = leitura,
            RecorteNomeOcr = LeitorFolha.Retificar(foto, leitura.LayoutParaImagem, leitura.Layout.AreaEscritaNome, 5),
            Quadro = Imagens.RecortarQuadro(foto, leitura),
            Gabarito = gabarito.Respostas,
            Resultado = correcao,
            Avisos = avisos,
            Situacao = avisos.Count == 0 ? "Corrigida" : "Atenção: " + string.Join("; ", avisos),
        };
    }

    // ---------- Nome do aluno ----------

    /// <summary>Lê o nome escrito (OCR) e escolhe o nome final: pela matrícula, pela lista ou pelo texto lido.</summary>
    async Task PreencherNomeAsync(ResultadoProva r)
    {
        if (r.Resultado is null || _fechando) return;
        try
        {
            var temEscrita = r.RecorteNomeOcr is not null && NomesAlunos.TemEscrita(r.RecorteNomeOcr);
            r.NomeEmBranco = !temEscrita;
            if (temEscrita)
            {
                await Dispatcher.InvokeAsync(() => { r.NomeEstado = EstadoNome.Lendo; r.NomeInfo = "Lendo o nome…"; });
                r.LeiturasNome = await LerNomeAsync(r.RecorteNomeOcr!);
            }
            await Dispatcher.InvokeAsync(() => AplicarNome(r));
        }
        catch (OperationCanceledException) { }
    }

    async Task<IReadOnlyList<LeituraOcrNome>?> LerNomeAsync(ImagemCinza recorte)
    {
        if (LeitorNomes.Disponivel)
        {
            // Limite folgado: na primeira vez os modelos ainda podem estar carregando (ou sendo baixados).
            var lidas = await _leitorNomes.LerAsync(recorte, TimeSpan.FromMinutes(5), _cancelar.Token);
            if (lidas is not null) return lidas;
        }
        if (!OcrWindows.Disponivel) return null;
        // Sem o Indra: o OCR do Windows lê bem letra de forma, mal letra cursiva.
        var caminho = Path.Combine(Path.GetTempPath(), "NotaCerta", $"nome-{Guid.NewGuid():N}.png");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(caminho)!);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(Imagens.ParaBitmap(recorte)));
            await using (var fs = File.Create(caminho)) enc.Save(fs);
            var texto = await OcrWindows.ReconhecerImagemAsync(caminho);
            return [new LeituraOcrNome(texto.Replace('\n', ' '), 0.6, "windows")];
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        finally
        {
            try { File.Delete(caminho); } catch (IOException) { }
        }
    }

    /// <summary>Decide o nome com o que já foi lido (também usado de novo quando a lista da turma muda).</summary>
    void AplicarNome(ResultadoProva r)
    {
        if (r.Resultado is null) return;
        var escolhido = NomesAlunos.Escolher(r.LeiturasNome, r.Matricula, _alunos);
        if (r.NomeEditado) return;
        if (escolhido is null)
        {
            r.NomeEstado = EstadoNome.Vazio;
            r.NomeInfo = r.NomeEmBranco ? "Linha do nome em branco"
                : LeitorNomes.Disponivel || OcrWindows.Disponivel ? "Não foi possível ler o nome" + (_leitorNomes.Erro is { } e ? $" ({e})" : "")
                : "Sem OCR para ler o nome";
            return;
        }
        r.DefinirNomeAutomatico(escolhido.Nome);
        VerificarRepetida(r);
        r.NomeEstado = escolhido.Seguro ? EstadoNome.Seguro : EstadoNome.Conferir;
        r.NomeInfo = char.ToUpper(escolhido.Descricao[0]) + escolhido.Descricao[1..] +
                     (escolhido.TextoLido.Length > 0 && escolhido.Origem != OrigemNome.Ocr ? $" — lido: “{escolhido.TextoLido}”" : "");
    }

    void AtualizarNomes()
    {
        var motor = LeitorNomes.Disponivel ? "O nome escrito na folha é lido pelo Indra OCR"
            : OcrWindows.Disponivel ? "O nome é lido pelo OCR do Windows, que lê mal letra cursiva. Instale o Indra OCR para ler melhor"
            : "Nenhum OCR instalado: instale o Indra OCR para ler o nome escrito";
        var comMatricula = _alunos.Count(a => a.Matricula.Length > 0);
        var lista = _alunos.Count == 0
            ? " e corrigido (acentos, maiúsculas). Com a lista da turma, ele vira o nome certo da lista."
            : $" e conferido na lista da turma ({_alunos.Count} aluno(s)" + (comMatricula > 0 ? $", {comMatricula} com matrícula" : "") + ").";
        TxtNomes.Text = motor + lista + " ✓ = seguro, ? = confira, ✎ = digitado.";
        BtnInstalarIndra.Visibility = LeitorNomes.Disponivel ? Visibility.Collapsed : Visibility.Visible;
        BtnListaAlunos.Content = _alunos.Count == 0 ? "Lista da turma…" : $"Lista da turma ({_alunos.Count})…";
    }

    void BtnListaAlunos_Click(object sender, RoutedEventArgs e)
    {
        var janela = new ListaAlunosWindow(_alunos) { Owner = this };
        if (janela.ShowDialog() != true) return;
        _alunos = janela.Alunos;
        _salvarAlunos(_alunos);
        AtualizarNomes();
        // Refaz a escolha dos nomes já lidos com a lista nova (sem ler as imagens de novo).
        foreach (var r in _resultados) AplicarNome(r);
    }

    async void BtnInstalarIndra_Click(object sender, RoutedEventArgs e)
    {
        BtnInstalarIndra.IsEnabled = false;
        try
        {
            var ok = await InstalacaoIndra.InstalarAsync(this, (s, erro) => TxtNomes.Text = s);
            if (ok)
            {
                _leitorNomes.Aquecer();
                foreach (var r in _resultados.Where(r => r.Resultado is not null && !r.NomeEditado).ToList())
                    _ = PreencherNomeAsync(r);
            }
        }
        finally
        {
            BtnInstalarIndra.IsEnabled = true;
            AtualizarNomes();
        }
    }

    static ResultadoProva Falha(int ordem, string caminho, string mensagem) =>
        new() { Ordem = ordem, Arquivo = caminho, Situacao = mensagem };

    void Adicionar(ResultadoProva r)
    {
        if (_fechando) return;
        _resultados.Add(r);
        VerificarRepetida(r);
        GradeResultados.ScrollIntoView(r);
        AtualizarResumo();
    }

    const string PrefixoRepetida = "Repetida: ";

    /// <summary>
    /// A mesma folha lida duas vezes? Mesma versão e mesma matrícula. Sem matrícula, vários alunos
    /// recebem a mesma versão, então também precisa ter as mesmas respostas e nomes compatíveis
    /// (refeito quando o nome é lido).
    /// </summary>
    void VerificarRepetida(ResultadoProva r)
    {
        if (r.Resultado is null) return;
        var repetida = _resultados.Any(o => !ReferenceEquals(o, r) && o.Ordem < r.Ordem && o.Resultado is not null
            && o.IdProva == r.IdProva && o.Matricula == r.Matricula
            && (r.Matricula.Length > 0 || o.Respostas == r.Respostas)
            && (o.Nome.Length == 0 || r.Nome.Length == 0 || NomesAlunos.Chave(o.Nome) == NomesAlunos.Chave(r.Nome)));
        var aviso = PrefixoRepetida + "esta prova já foi lida (ID " + r.IdProva + "). ";
        var marcada = r.Situacao.StartsWith(aviso, StringComparison.Ordinal);
        if (repetida && !marcada) r.Situacao = aviso + r.Situacao;
        else if (!repetida && marcada) r.Situacao = r.Situacao[aviso.Length..];
    }

    void AtualizarResumo()
    {
        var ok = _resultados.Where(r => r.Resultado is not null).ToList();
        var erros = _resultados.Count - ok.Count;
        BtnExportar.IsEnabled = ok.Count > 0;
        TxtResumo.Text = _resultados.Count == 0
            ? "Nenhuma prova lida ainda."
            : $"{ok.Count} prova(s) corrigida(s)" + (ok.Count > 0 ? $" · média {ok.Average(r => r.Resultado!.Nota):0.0}" : "") +
              (erros > 0 ? $" · {erros} foto(s) com problema" : "");
    }

    void GradeResultados_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (GradeResultados.SelectedItem is not ResultadoProva r)
        {
            ImgQuadro.Source = null;
            TxtDetalhe.Text = "";
            TxtSemSelecao.Visibility = Visibility.Visible;
            return;
        }
        TxtSemSelecao.Visibility = Visibility.Collapsed;
        ImgQuadro.Source = r.Leitura is not null && r.Quadro is not null ? Imagens.QuadroAnotado(r.Quadro, r.Leitura, r.Gabarito) : null;

        var sb = new StringBuilder();
        sb.AppendLine(Path.GetFileName(r.Arquivo));
        if (r.Resultado is null)
        {
            sb.AppendLine().AppendLine(r.Situacao);
        }
        else
        {
            if (r.Nome.Length > 0) sb.AppendLine(r.Nome);
            if (r.NomeInfo.Length > 0) sb.AppendLine("(" + r.NomeInfo + ")");
            sb.AppendLine($"Prova {r.IdProva}" + (r.Matricula.Length > 0 ? $" · matrícula {r.Matricula}" : ""));
            sb.AppendLine($"Acertos {r.Resultado.Acertos}/{r.Resultado.Total} · nota {r.Resultado.Nota:0.##}" + (r.Resultado.UsaValores ? $" de {GeradorPdf.Pontos(r.Resultado.NotaMaxima)}" : ""));
            if (r.Resultado.ValorAbertas > 0) sb.AppendLine($"Faltam as discursivas, que valem {GeradorPdf.Pontos(r.Resultado.ValorAbertas)}");
            sb.AppendLine($"Em branco {r.Resultado.EmBranco} · anuladas {r.Resultado.Anuladas}");
            sb.AppendLine();
            foreach (var item in r.Resultado.Itens)
            {
                var marcada = item.Anulada ? "**" : item.LetraMarcada?.ToString() ?? "–";
                sb.AppendLine($"{item.Rotulo,3}. {marcada,-2} gab. {item.LetraCorreta}  {(item.Acertou ? "✓" : "✗")}");
            }
            sb.AppendLine().AppendLine("Verde: correta · vermelho: marcada errada · laranja: mais de uma marca.");
        }
        TxtDetalhe.Text = sb.ToString();
    }

    void BtnExportar_Click(object sender, RoutedEventArgs e)
    {
        GradeResultados.CommitEdit();
        var dialogo = new SaveFileDialog
        {
            Title = "Exportar notas",
            Filter = "Planilha CSV (*.csv)|*.csv",
            FileName = $"notas-{DateTime.Now:yyyy-MM-dd}.csv",
        };
        if (dialogo.ShowDialog(this) != true) return;

        static string C(string s) => s.Contains(';') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        var sb = new StringBuilder();
        sb.AppendLine("Ordem;Nome;Matrícula;Prova;Acertos;Total;Nota;Em branco;Anuladas;Respostas lidas;Situação;Arquivo;Nota máxima;Discursivas a somar");
        foreach (var r in _resultados)
        {
            var c = r.Resultado;
            sb.AppendLine(string.Join(';', [
                r.Ordem.ToString(), C(r.Nome), r.Matricula, r.IdProva,
                c?.Acertos.ToString() ?? "", c?.Total.ToString() ?? "", c?.Nota.ToString("0.00") ?? "",
                c?.EmBranco.ToString() ?? "", c?.Anuladas.ToString() ?? "", r.Respostas, C(r.Situacao), C(Path.GetFileName(r.Arquivo)),
                c?.NotaMaxima.ToString("0.00") ?? "", c is { UsaValores: true } ? c.ValorAbertas.ToString("0.00") : "",
            ]));
        }
        try
        {
            File.WriteAllText(dialogo.FileName, sb.ToString(), new UTF8Encoding(true));
            TxtResumo.Text += "\n✓ Notas exportadas.";
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, "Não foi possível salvar (o arquivo pode estar aberto no Excel).\n\n" + ex.Message,
                "Erro", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_fechando) return;
        var corrigidas = _resultados.Count(r => r.Resultado is not null);
        if (corrigidas > 0)
        {
            var r = MessageBox.Show(this, $"Fechar a correção? Os {corrigidas} resultado(s) que não foram exportados serão perdidos.",
                "Fechar", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (r != MessageBoxResult.Yes) { e.Cancel = true; return; }
        }
        _fechando = true;
        _cancelar.Cancel();
        _fila.Writer.TryComplete();
        await Celular.EncerrarAsync();
        await _leitorNomes.DisposeAsync();
    }
}
