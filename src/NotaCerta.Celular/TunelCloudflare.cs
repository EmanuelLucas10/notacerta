using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace NotaCerta.Celular;

/// <summary>
/// Túnel temporário da Cloudflare ("quick tunnel"): publica o servidor local num endereço
/// https://…trycloudflare.com, acessível de qualquer rede, sem conta nem configuração.
/// O link muda a cada sessão e deixa de existir quando o túnel fecha.
/// </summary>
public sealed partial class TunelCloudflare : IDisposable
{
    public const string UrlDownload =
        "https://github.com/cloudflare/cloudflared/releases/latest/download/cloudflared-windows-amd64.exe";

    readonly Process _processo;

    public string UrlPublica { get; }

    /// <summary>Motivo da última tentativa sem sucesso em <see cref="AguardarDisponivelAsync"/> (diagnóstico).</summary>
    public string? UltimoErro { get; private set; }

    TunelCloudflare(Process processo, string url)
    {
        _processo = processo;
        UrlPublica = url;
    }

    public static string CaminhoExecutavel { get; } =
        Environment.GetEnvironmentVariable("NOTACERTA_CLOUDFLARED") is { Length: > 0 } personalizado
            ? personalizado
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NotaCerta", "cloudflared.exe");

    public static bool Instalado => File.Exists(CaminhoExecutavel);

    /// <summary>Baixa o cloudflared oficial e confere se a assinatura digital é da Cloudflare.</summary>
    public static async Task BaixarAsync(IProgress<double>? progresso, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(CaminhoExecutavel)!);
        var temporario = CaminhoExecutavel + ".download";

        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) })
        using (var resposta = await http.GetAsync(UrlDownload, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resposta.EnsureSuccessStatusCode();
            var total = resposta.Content.Headers.ContentLength ?? 0;
            await using var origem = await resposta.Content.ReadAsStreamAsync(ct);
            await using var destino = File.Create(temporario);
            var buffer = new byte[81920];
            long lidos = 0;
            int n;
            while ((n = await origem.ReadAsync(buffer, ct)) > 0)
            {
                await destino.WriteAsync(buffer.AsMemory(0, n), ct);
                lidos += n;
                if (total > 0) progresso?.Report(lidos / (double)total);
            }
        }

        if (!AssinadoPelaCloudflare(temporario))
        {
            File.Delete(temporario);
            throw new InvalidOperationException("O arquivo baixado não tem a assinatura digital da Cloudflare e foi descartado.");
        }
        File.Move(temporario, CaminhoExecutavel, overwrite: true);
    }

    static bool AssinadoPelaCloudflare(string caminho)
    {
        try
        {
#pragma warning disable SYSLIB0057
            var cert = X509Certificate.CreateFromSignedFile(caminho);
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains("Cloudflare", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    /// <summary>Abre o túnel para a porta local e espera o endereço público (até ~40 s).</summary>
    public static async Task<TunelCloudflare> AbrirAsync(int porta, CancellationToken ct)
    {
        if (!Instalado) throw new InvalidOperationException("O cloudflared não está instalado.");

        var info = new ProcessStartInfo(CaminhoExecutavel)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in new[] { "tunnel", "--no-autoupdate", "--url", $"http://localhost:{porta}" })
            info.ArgumentList.Add(arg);

        var processo = Process.Start(info) ?? throw new InvalidOperationException("Não foi possível iniciar o cloudflared.");
        var achou = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var log = new System.Text.StringBuilder();

        void Ler(object _, DataReceivedEventArgs e)
        {
            if (e.Data is null) return;
            lock (log) log.AppendLine(e.Data);
            var m = PadraoUrl().Match(e.Data);
            if (m.Success) achou.TrySetResult(m.Value);
        }
        processo.ErrorDataReceived += Ler;
        processo.OutputDataReceived += Ler;
        processo.BeginErrorReadLine();
        processo.BeginOutputReadLine();
        processo.EnableRaisingEvents = true;
        processo.Exited += (_, _) =>
        {
            // Dá tempo de a saída terminar de chegar antes de montar a mensagem.
            Thread.Sleep(300);
            string ultima;
            lock (log) ultima = log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).LastOrDefault(l => l.Contains("ERR") || l.Contains("error") || l.Contains("failed")) ?? "";
            achou.TrySetException(new InvalidOperationException(ultima.Contains("429") || ultima.Contains("Too Many Requests")
                ? "a Cloudflare limitou a criação de links temporários; tente de novo em alguns minutos"
                : "o cloudflared fechou antes de abrir o túnel" + (ultima.Length > 0 ? ": " + ultima[..Math.Min(ultima.Length, 200)] : "")));
        };

        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(TimeSpan.FromSeconds(40));
        try
        {
            var url = await achou.Task.WaitAsync(limite.Token);
            return new TunelCloudflare(processo, url);
        }
        catch
        {
            try { processo.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            processo.Dispose();
            throw;
        }
    }

    /// <summary>IP do túnel segundo o DNS autoritativo; também usado para conectar sem passar pelo DNS do sistema.</summary>
    public System.Net.IPAddress? Endereco { get; private set; }

    /// <summary>
    /// Espera o endereço público funcionar. O nome novo leva alguns segundos para existir no DNS, e um
    /// resolvedor que pergunta cedo demais guarda "não existe" por minutos (no celular, isso quebraria o
    /// link). Por isso perguntamos só aos servidores autoritativos da Cloudflare, que não guardam cache,
    /// até o nome existir; depois testamos a página conectando direto naquele IP. Só então o QR aparece.
    /// </summary>
    public async Task<bool> AguardarDisponivelAsync(string caminho, CancellationToken ct)
    {
        var host = new Uri(UrlPublica).Host;
        var dominio = string.Join('.', host.Split('.')[^2..]);
        var servidores = new List<System.Net.IPAddress>();
        foreach (var ns in await DnsDireto.ServidoresDeNomeAsync(dominio, ct))
        {
            try { servidores.AddRange((await System.Net.Dns.GetHostAddressesAsync(ns, System.Net.Sockets.AddressFamily.InterNetwork, ct)).Take(1)); }
            catch (System.Net.Sockets.SocketException) { }
        }
        if (servidores.Count == 0) { UltimoErro = "servidores de nome não encontrados"; return false; }

        var relogio = Stopwatch.StartNew();
        while (relogio.Elapsed < TimeSpan.FromSeconds(60))
        {
            foreach (var s in servidores)
            {
                Endereco = await DnsDireto.EnderecoAsync(s, host, ct);
                if (Endereco is not null) break;
            }
            if (Endereco is not null)
            {
                try
                {
                    using var http = CriarHttpClient(TimeSpan.FromSeconds(8));
                    using var r = await http.GetAsync(UrlPublica + caminho, ct);
                    if (r.IsSuccessStatusCode) return true;
                    UltimoErro = $"HTTP {(int)r.StatusCode}";
                }
                catch (HttpRequestException ex) { UltimoErro = ex.Message; }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { UltimoErro = "tempo esgotado"; }
            }
            else
            {
                UltimoErro = "o nome ainda não existe no DNS";
            }
            await Task.Delay(1500, ct);
        }
        return false;
    }

    /// <summary>HttpClient que conecta direto no IP do túnel (sem depender do cache de DNS do Windows).</summary>
    public HttpClient CriarHttpClient(TimeSpan limite)
    {
        var host = new Uri(UrlPublica).Host;
        var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (contexto, ct) =>
            {
                var socket = new System.Net.Sockets.Socket(System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    if (Endereco is not null && contexto.DnsEndPoint.Host.Equals(host, StringComparison.OrdinalIgnoreCase))
                        await socket.ConnectAsync(Endereco, contexto.DnsEndPoint.Port, ct);
                    else
                        await socket.ConnectAsync(contexto.DnsEndPoint, ct);
                    return new System.Net.Sockets.NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        return new HttpClient(handler) { Timeout = limite };
    }
    public void Dispose()
    {
        try
        {
            if (!_processo.HasExited) _processo.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { }
        _processo.Dispose();
    }

    [GeneratedRegex(@"https://[a-z0-9-]+\.trycloudflare\.com")]
    private static partial Regex PadraoUrl();
}
