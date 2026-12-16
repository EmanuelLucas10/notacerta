using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace NotaCerta;

/// <summary>Uma versão publicada nas Releases do GitHub.</summary>
public sealed record VersaoPublicada(Version Versao, Uri Download, long Tamanho, string Sha256);

/// <summary>Procura, baixa e instala a versão nova do NotaCerta.exe publicada no GitHub.</summary>
public static class Atualizador
{
    public const string Pagina = "https://github.com/EmanuelLucas10/notacerta/releases/latest";
    const string Api = "https://api.github.com/repos/EmanuelLucas10/notacerta/releases/latest";
    const string NomeDoArquivo = "NotaCerta.exe";
    const string SufixoNovo = ".novo", SufixoAntigo = ".antigo";

    public static Version VersaoAtual { get; } = Normalizar(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));

    /// <summary>
    /// O .exe único extrai o conteúdo para outra pasta; rodando pelo código (dotnet run), o conteúdo fica ao
    /// lado do .exe e trocar só ele quebraria o app.
    /// </summary>
    public static bool ExecutavelUnico =>
        Environment.ProcessPath is { } exe && !MesmaPasta(Path.GetDirectoryName(exe)!, AppContext.BaseDirectory);

    /// <summary>A versão mais recente publicada, ou null se ainda não há nenhuma.</summary>
    public static async Task<VersaoPublicada?> ConsultarAsync(CancellationToken ct)
    {
        using var http = CriarHttp(TimeSpan.FromSeconds(20));
        using var resposta = await http.GetAsync(Api, ct);
        if (resposta.StatusCode == HttpStatusCode.NotFound) return null;
        if (resposta.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("O GitHub limitou as consultas desta rede. Tente de novo daqui a alguns minutos.");
        resposta.EnsureSuccessStatusCode();
        return Interpretar(await resposta.Content.ReadAsStringAsync(ct));
    }

    public static VersaoPublicada Interpretar(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var versao))
            throw new InvalidDataException($"A versão publicada tem um nome inesperado: {tag}");

        foreach (var arquivo in doc.RootElement.GetProperty("assets").EnumerateArray())
        {
            if (!string.Equals(arquivo.GetProperty("name").GetString(), NomeDoArquivo, StringComparison.OrdinalIgnoreCase)) continue;
            var url = new Uri(arquivo.GetProperty("browser_download_url").GetString()!);
            if (url.Scheme != Uri.UriSchemeHttps || url.Host != "github.com")
                throw new InvalidDataException("O endereço do arquivo publicado não é do GitHub.");
            // Sem o resumo do GitHub não há como saber se o arquivo chegou inteiro.
            var resumo = arquivo.TryGetProperty("digest", out var d) ? d.GetString() : null;
            if (resumo is null || !resumo.StartsWith("sha256:", StringComparison.Ordinal))
                throw new InvalidDataException("O GitHub não informou como conferir o arquivo publicado.");
            return new VersaoPublicada(Normalizar(versao), url, arquivo.GetProperty("size").GetInt64(), resumo["sha256:".Length..]);
        }
        throw new InvalidDataException($"A versão {tag} foi publicada sem o {NomeDoArquivo}.");
    }

    /// <summary>Baixa para o lado do .exe atual e confere tamanho e SHA-256. Devolve o caminho do arquivo baixado.</summary>
    public static async Task<string> BaixarAsync(VersaoPublicada versao, string executavel, IProgress<double>? progresso, CancellationToken ct)
    {
        var novo = executavel + SufixoNovo;
        try
        {
            // Criar o arquivo primeiro: numa pasta sem permissão de escrita, falha antes de baixar.
            await using (var destino = File.Create(novo))
            using (var http = CriarHttp(TimeSpan.FromMinutes(30)))
            using (var resposta = await http.GetAsync(versao.Download, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resposta.EnsureSuccessStatusCode();
                await using var origem = await resposta.Content.ReadAsStreamAsync(ct);
                var buffer = new byte[81920];
                long lidos = 0;
                int n;
                while ((n = await origem.ReadAsync(buffer, ct)) > 0)
                {
                    await destino.WriteAsync(buffer.AsMemory(0, n), ct);
                    lidos += n;
                    if (versao.Tamanho > 0) progresso?.Report(Math.Min(1, lidos / (double)versao.Tamanho));
                }
            }
            await ConferirAsync(novo, versao, ct);
            return novo;
        }
        catch
        {
            TentarApagar(novo);
            throw;
        }
    }

    public static async Task ConferirAsync(string arquivo, VersaoPublicada versao, CancellationToken ct = default)
    {
        await using var fluxo = File.OpenRead(arquivo);
        if (fluxo.Length != versao.Tamanho
            || !Convert.ToHexString(await SHA256.HashDataAsync(fluxo, ct)).Equals(versao.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("O arquivo baixado chegou incompleto ou alterado e foi descartado.");
    }

    /// <summary>
    /// Põe o arquivo novo no lugar do atual. O Windows não deixa apagar um .exe aberto, mas deixa renomear;
    /// o antigo é apagado na abertura seguinte. Se a troca falhar, o antigo volta.
    /// </summary>
    public static void Substituir(string executavel, string novo)
    {
        var antigo = executavel + SufixoAntigo;
        File.Delete(antigo);
        File.Move(executavel, antigo);
        try
        {
            File.Move(novo, executavel);
        }
        catch
        {
            File.Move(antigo, executavel);
            throw;
        }
    }

    /// <summary>Desfaz <see cref="Substituir"/> quando a versão nova não abre.</summary>
    public static void Desfazer(string executavel)
    {
        File.Delete(executavel);
        File.Move(executavel + SufixoAntigo, executavel);
    }

    public static void Abrir(string executavel) =>
        Process.Start(new ProcessStartInfo(executavel) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(executavel)! });

    /// <summary>Apaga o que sobrou de uma atualização. Devolve true se o app acabou de ser atualizado.</summary>
    public static async Task<bool> LimparSobrasAsync()
    {
        if (!ExecutavelUnico) return false;
        var antigo = Environment.ProcessPath! + SufixoAntigo;
        if (!File.Exists(antigo)) return false;
        // A versão anterior pode levar alguns segundos para terminar de fechar.
        for (var i = 0; i < 20 && !TentarApagar(antigo); i++) await Task.Delay(500);
        ApagarExtracoesAntigas();
        return true;
    }

    /// <summary>Cada versão do .exe único deixa centenas de MB extraídos na pasta temporária.</summary>
    static void ApagarExtracoesAntigas()
    {
        try
        {
            var atual = new DirectoryInfo(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory));
            // Só no formato do .NET: ...\.net\NotaCerta\<identificador>\
            if (atual.Parent is not { } pai || pai.Parent?.Name != ".net") return;
            foreach (var pasta in pai.GetDirectories())
            {
                if (MesmaPasta(pasta.FullName, atual.FullName)) continue;
                try
                {
                    // Renomear falha se outra cópia do app estiver usando a pasta; assim nada é apagado pela metade.
                    var destino = pasta.FullName.EndsWith(".apagar", StringComparison.Ordinal) ? pasta.FullName : pasta.FullName + ".apagar";
                    if (destino != pasta.FullName) pasta.MoveTo(destino);
                    Directory.Delete(destino, recursive: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    static bool TentarApagar(string caminho)
    {
        try { File.Delete(caminho); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static HttpClient CriarHttp(TimeSpan limite)
    {
        var http = new HttpClient { Timeout = limite };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("NotaCerta");   // a API do GitHub recusa pedidos sem nome
        return http;
    }

    static Version Normalizar(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    static bool MesmaPasta(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),
            StringComparison.OrdinalIgnoreCase);
}
