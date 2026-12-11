using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace NotaCerta.Core.Importacao;

/// <summary>
/// Lê nomes manuscritos com o Indra OCR. Mantém um processo Python aberto com os modelos carregados,
/// então cada nome leva só algumas dezenas de milissegundos (a primeira leitura espera a carga, ~3 s).
/// Seguro para chamadas de várias threads: os pedidos são atendidos um de cada vez.
/// </summary>
public sealed class LeitorNomes : IAsyncDisposable
{
    readonly SemaphoreSlim _trava = new(1, 1);
    readonly object _partidaTrava = new();
    Task<string?>? _partida;
    Process? _processo;
    int _id;
    int _falhas;
    string? _pastaScript;

    /// <summary>Último erro ao iniciar ou ler (para mostrar ao usuário).</summary>
    public string? Erro { get; private set; }

    public static bool Disponivel => MotorIndra.Instalado;

    /// <summary>Começa a carregar os modelos em segundo plano (chame ao abrir a correção).</summary>
    public void Aquecer()
    {
        if (Disponivel) _ = IniciarAsync();
    }

    Task<string?> IniciarAsync()
    {
        lock (_partidaTrava) return _partida ??= Task.Run(PartirAsync);
    }

    async Task<string?> PartirAsync()
    {
        var python = MotorIndra.PythonEmUso;
        if (python is null) return Erro = "Python do Indra OCR não encontrado (" + MotorIndra.ExecutavelEmUso + ")";

        // Pasta só com o script: o Python põe a pasta do script no sys.path, então nada mais pode estar ali.
        // Sem "-I", porque ele desliga os pacotes de "pip install --user", onde o Indra pode estar.
        var pasta = Path.Combine(Path.GetTempPath(), "NotaCerta", "leitor-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(pasta);
        _pastaScript = pasta;
        var script = Path.Combine(pasta, "indra_nomes.py");
        using (var recurso = typeof(LeitorNomes).Assembly.GetManifestResourceStream("NotaCerta.indra_nomes.py")!)
        using (var destino = File.Create(script))
            await recurso.CopyToAsync(destino);

        var info = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            StandardInputEncoding = new UTF8Encoding(false),
            WorkingDirectory = pasta,
        };
        info.ArgumentList.Add(script);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";
        info.Environment.Remove("PYTHONPATH");     // nada de fora deve entrar no lugar dos pacotes do Indra
        info.Environment.Remove("PYTHONHOME");
        info.Environment.Remove("PYTHONSTARTUP");

        Process p;
        try
        {
            p = Process.Start(info) ?? throw new InvalidOperationException("processo não iniciou");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return Erro = "Não foi possível iniciar o Indra OCR: " + ex.Message;
        }
        // stderr precisa ser drenado para o processo não travar com o buffer cheio.
        var erros = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (erros) { if (erros.Length < 8000) erros.AppendLine(e.Data); } };
        p.BeginErrorReadLine();

        // Primeira vez: o Indra baixa os modelos (~76 MB), por isso o limite é folgado.
        var linha = await LerLinhaAsync(p, TimeSpan.FromMinutes(10), CancellationToken.None);
        if (linha is not null)
        {
            try
            {
                using var doc = JsonDocument.Parse(linha);
                if (doc.RootElement.TryGetProperty("pronto", out _))
                {
                    _processo = p;
                    Erro = null;
                    return null;
                }
                if (doc.RootElement.TryGetProperty("erro", out var e)) Erro = "Indra OCR: " + e.GetString();
            }
            catch (JsonException) { Erro = "Indra OCR respondeu algo inesperado: " + linha; }
        }
        else
        {
            lock (erros) Erro = "O Indra OCR não respondeu. " + Ultimas(erros.ToString(), 6);
        }
        Matar(p);
        return Erro;
    }

    /// <summary>
    /// Lê o recorte da linha do nome. Devolve as leituras de cada versão da imagem (pode vir vazia),
    /// ou null se o OCR não estiver disponível ou falhar.
    /// </summary>
    public async Task<IReadOnlyList<LeituraOcrNome>?> LerAsync(ImagemCinza recorte, TimeSpan limite, CancellationToken ct)
    {
        if (!Disponivel) return null;
        var partida = IniciarAsync();
        var inicio = Stopwatch.StartNew();
        if (await Task.WhenAny(partida, Task.Delay(limite, ct)) != partida) return null;   // ainda carregando
        if (await partida is not null) { Reiniciar(); return null; }

        var arquivo = Path.Combine(Path.GetTempPath(), "NotaCerta", $"nome-{Guid.NewGuid():N}.pgm");
        SalvarPgm(recorte, arquivo);
        try
        {
            var resto = limite - inicio.Elapsed;
            if (resto <= TimeSpan.Zero || !await _trava.WaitAsync(resto, ct)) return null;
            try
            {
                var p = _processo;
                if (p is null || p.HasExited) { Reiniciar(); return null; }
                var id = ++_id;
                await p.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, img = arquivo }).AsMemory(), ct);
                await p.StandardInput.FlushAsync(ct);
                // Mesmo que quem pediu desista (limite), a resposta é lida até o fim para não sobrar na fila.
                var linha = await LerLinhaAsync(p, TimeSpan.FromSeconds(30), CancellationToken.None);
                if (linha is null) { Erro = "O Indra OCR parou de responder."; Matar(p); Reiniciar(); return null; }
                _falhas = 0;
                using var doc = JsonDocument.Parse(linha);
                if (doc.RootElement.TryGetProperty("erro", out var erro)) Erro = "Indra OCR: " + erro.GetString();
                var lista = new List<LeituraOcrNome>();
                if (doc.RootElement.TryGetProperty("leituras", out var leituras))
                    foreach (var l in leituras.EnumerateArray())
                        lista.Add(new LeituraOcrNome(l.GetProperty("texto").GetString() ?? "", l.GetProperty("conf").GetDouble(),
                            l.GetProperty("variante").GetString() ?? ""));
                return lista;
            }
            finally
            {
                _trava.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            Erro = "Falha ao ler o nome: " + ex.Message;
            Reiniciar();
            return null;
        }
        finally
        {
            try { File.Delete(arquivo); } catch (IOException) { }
        }
    }

    /// <summary>Descarta o processo atual; a próxima leitura sobe outro (até 3 falhas seguidas).</summary>
    void Reiniciar()
    {
        lock (_partidaTrava)
        {
            if (_processo is { } p) Matar(p);
            _processo = null;
            if (++_falhas <= 3) _partida = null;
        }
    }

    static async Task<string?> LerLinhaAsync(Process p, TimeSpan limite, CancellationToken ct)
    {
        using var tempo = CancellationTokenSource.CreateLinkedTokenSource(ct);
        tempo.CancelAfter(limite);
        try
        {
            return await p.StandardOutput.ReadLineAsync(tempo.Token);
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>PGM binário (P5): o OpenCV lê direto, sem precisar de codificador de PNG aqui.</summary>
    public static void SalvarPgm(ImagemCinza img, string caminho)
    {
        using var fs = File.Create(caminho);
        var cabecalho = Encoding.ASCII.GetBytes($"P5\n{img.Largura} {img.Altura}\n255\n");
        fs.Write(cabecalho);
        fs.Write(img.Pixels);
    }

    static void Matar(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
        p.Dispose();
    }

    static string Ultimas(string texto, int linhas) =>
        string.Join('\n', texto.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(linhas));

    public async ValueTask DisposeAsync()
    {
        var p = _processo;
        _processo = null;
        if (p is null) { ApagarPastaScript(); return; }
        try
        {
            await p.StandardInput.WriteLineAsync("{\"sair\": true}");
            await p.StandardInput.FlushAsync();
            using var tempo = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await p.WaitForExitAsync(tempo.Token);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidOperationException) { }
        Matar(p);
        ApagarPastaScript();
    }

    void ApagarPastaScript()
    {
        if (_pastaScript is null) return;
        try { Directory.Delete(_pastaScript, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
