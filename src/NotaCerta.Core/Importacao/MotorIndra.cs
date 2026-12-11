using System.Diagnostics;
using System.Text;

namespace NotaCerta.Core.Importacao;

/// <summary>
/// Integração com o Indra OCR (Datalab), que roda em Python. O app mantém um ambiente Python só dele
/// em %LOCALAPPDATA%\NotaCerta\indra, para não depender nem mexer nos pacotes do sistema.
/// </summary>
public static class MotorIndra
{
    public static string PastaAmbiente { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotaCerta", "indra");

    static string Executavel => Path.Combine(PastaAmbiente, "Scripts", "indra-ocr.exe");

    /// <summary>Caminho de um indra-ocr alternativo (para testes ou instalações manuais).</summary>
    public static string? ExecutavelPersonalizado { get; set; } = Environment.GetEnvironmentVariable("NOTACERTA_INDRA");

    /// <summary>Um indra-ocr.exe e o python.exe que ele usa (o leitor de nomes roda nesse Python).</summary>
    public sealed record Instalacao(string Executavel, string Python);

    static Instalacao? _achada;

    /// <summary>
    /// Procura o Indra: o indicado em NOTACERTA_INDRA, o ambiente do app e, depois, instalações feitas
    /// à mão (pip comum, "pip install --user", pipx ou qualquer pasta do PATH).
    /// </summary>
    public static Instalacao? Localizar()
    {
        if (_achada is { } a && File.Exists(a.Executavel) && File.Exists(a.Python)) return a;
        foreach (var exe in Candidatos())
        {
            if (!File.Exists(exe)) continue;
            var python = PythonDo(exe);
            if (python is not null) return _achada = new Instalacao(exe, python);
        }
        return _achada = null;
    }

    static IEnumerable<string> Candidatos()
    {
        if (ExecutavelPersonalizado is { Length: > 0 } p) yield return p;
        yield return Executavel;

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var perfil = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var raizes = new[]
        {
            Path.Combine(appData, "Python"),                     // pip install --user
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Path.Combine(local, "Programs", "Python"),
        };
        foreach (var raiz in raizes)
        {
            if (!Directory.Exists(raiz)) continue;
            string[] pastas;
            try { pastas = Directory.GetDirectories(raiz, "Python3*"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var pasta in pastas.OrderByDescending(x => x, StringComparer.OrdinalIgnoreCase))
                yield return Path.Combine(pasta, "Scripts", "indra-ocr.exe");
        }
        yield return Path.Combine(perfil, ".local", "bin", "indra-ocr.exe");   // pipx
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string caminho;
            try { caminho = Path.Combine(dir.Trim().Trim('"'), "indra-ocr.exe"); }
            catch (ArgumentException) { continue; }
            yield return caminho;
        }
    }

    /// <summary>
    /// O python.exe de um indra-ocr.exe: o que está ao lado (ambiente virtual) ou o gravado no próprio
    /// lançador do pip (linha "#!" antes do zip), que é o caso de "pip install --user" e do Python do sistema.
    /// </summary>
    internal static string? PythonDo(string exe)
    {
        var vizinho = Path.Combine(Path.GetDirectoryName(exe)!, "python.exe");
        if (File.Exists(vizinho)) return vizinho;
        try
        {
            var bytes = File.ReadAllBytes(exe);
            var texto = Encoding.UTF8.GetString(bytes);
            var i = texto.LastIndexOf("#!", StringComparison.Ordinal);
            if (i < 0) return null;
            var fim = texto.IndexOfAny(['\r', '\n'], i);
            if (fim < 0) return null;
            var linha = texto[(i + 2)..fim].Trim();
            string caminho;
            if (linha.StartsWith('"')) { var f = linha.IndexOf('"', 1); if (f < 0) return null; caminho = linha[1..f]; }
            else caminho = linha.Split(' ')[0];
            return caminho.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(caminho) ? caminho : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static string ExecutavelEmUso => Localizar()?.Executavel ?? Executavel;

    internal static string? PythonEmUso => Localizar()?.Python;

    public static bool Instalado => Localizar() is not null;

    /// <summary>
    /// Procura um Python 3.10+ comum (não o "free-threaded", que não tem o onnxruntime).
    /// Devolve o caminho do python.exe, ou null.
    /// </summary>
    public static async Task<string?> AcharPythonAsync()
    {
        var candidatos = new List<string>();
        foreach (var raiz in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"),
                 })
        {
            if (!Directory.Exists(raiz)) continue;
            foreach (var pasta in Directory.GetDirectories(raiz, "Python3*").OrderByDescending(p => p))
                candidatos.Add(Path.Combine(pasta, "python.exe"));
        }
        candidatos.Add("python.exe");

        foreach (var python in candidatos.Distinct())
        {
            if (python.Contains('\\') && !File.Exists(python)) continue;
            var (codigo, saida, _) = await ExecutarAsync(python,
                ["-c", "import sys,sysconfig;print(sys.version_info[:2]>=(3,10) and not sysconfig.get_config_var('Py_GIL_DISABLED'))"],
                TimeSpan.FromSeconds(20), CancellationToken.None);
            if (codigo == 0 && saida.Trim() == "True") return python;
        }
        return null;
    }

    /// <summary>Cria o ambiente e instala o indra-ocr (pip). O primeiro uso ainda baixa ~76 MB de modelos.</summary>
    public static async Task InstalarAsync(string python, IProgress<string>? progresso, CancellationToken ct)
    {
        progresso?.Report("Criando ambiente Python…");
        var (c1, _, e1) = await ExecutarAsync(python, ["-m", "venv", PastaAmbiente], TimeSpan.FromMinutes(3), ct);
        if (c1 != 0) throw new InvalidOperationException("Não foi possível criar o ambiente Python:\n" + e1);

        progresso?.Report("Baixando e instalando o Indra OCR (pode levar alguns minutos)…");
        var pip = Path.Combine(PastaAmbiente, "Scripts", "python.exe");
        var (c2, _, e2) = await ExecutarAsync(pip, ["-m", "pip", "install", "--disable-pip-version-check", "indra-ocr"],
            TimeSpan.FromMinutes(20), ct);
        if (c2 != 0) throw new InvalidOperationException("A instalação do Indra OCR falhou:\n" + Ultimas(e2, 12));
    }

    /// <summary>Lê um PDF ou imagem (sem transparência) e devolve o texto em ordem de leitura.</summary>
    public static async Task<string> ReconhecerAsync(string caminho, CancellationToken ct)
    {
        if (!Instalado) throw new InvalidOperationException("O Indra OCR não está instalado.");
        var (codigo, saida, erro) = await ExecutarAsync(ExecutavelEmUso,
            [caminho, "--format", "text", "--no-math"], TimeSpan.FromMinutes(15), ct);
        if (codigo != 0) throw new InvalidOperationException("O Indra OCR falhou:\n" + Ultimas(erro, 12));
        return saida;
    }

    /// <summary>Lê vários arquivos numa só execução (os modelos carregam uma vez) e devolve o texto de cada um, na ordem.</summary>
    public static async Task<List<string>> ReconhecerVariosAsync(IReadOnlyList<string> caminhos, CancellationToken ct)
    {
        if (!Instalado) throw new InvalidOperationException("O Indra OCR não está instalado.");
        if (caminhos.Count == 0) return [];
        var saida = Path.Combine(Path.GetTempPath(), "NotaCerta", "indra-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(saida);
        try
        {
            string[] args = [.. caminhos, "--format", "text", "--no-math", "--out", saida];
            var (codigo, _, erro) = await ExecutarAsync(ExecutavelEmUso, args, TimeSpan.FromMinutes(30), ct);
            if (codigo != 0) throw new InvalidOperationException("O Indra OCR falhou:\n" + Ultimas(erro, 12));
            return caminhos.Select(c =>
            {
                var arquivo = Path.Combine(saida, Path.GetFileNameWithoutExtension(c) + ".txt");
                return File.Exists(arquivo) ? File.ReadAllText(arquivo) : "";
            }).ToList();
        }
        finally
        {
            try { Directory.Delete(saida, recursive: true); } catch (IOException) { }
        }
    }

    static string Ultimas(string texto, int linhas) =>
        string.Join('\n', texto.Split('\n').Where(l => l.Trim().Length > 0).TakeLast(linhas));

    static async Task<(int Codigo, string Saida, string Erro)> ExecutarAsync(string exe, string[] args, TimeSpan limite, CancellationToken ct)
    {
        var info = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        info.Environment["PYTHONIOENCODING"] = "utf-8";
        info.Environment["PYTHONUTF8"] = "1";

        Process? p;
        try
        {
            p = Process.Start(info);
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return (-1, "", ex.Message);
        }
        if (p is null) return (-1, "", "processo não iniciou");

        using (p)
        using (var tempo = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            tempo.CancelAfter(limite);
            var saida = p.StandardOutput.ReadToEndAsync(tempo.Token);
            var erro = p.StandardError.ReadToEndAsync(tempo.Token);
            try
            {
                await p.WaitForExitAsync(tempo.Token);
                return (p.ExitCode, await saida, await erro);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                if (ct.IsCancellationRequested) throw;
                return (-1, "", "tempo esgotado");
            }
        }
    }
}
