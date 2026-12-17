using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace NotaCerta.Celular;

public enum ModoSessao { Correcao, Importacao }

public enum EstadoFoto { Recebida, Processando, Concluida, Erro }

/// <summary>Uma foto enviada pelo celular e já gravada em disco no PC. <paramref name="Senha"/> é a digitada no celular.</summary>
public sealed record FotoRecebida(string Id, int Ordem, string Caminho, DateTime Quando, string Senha = "");

/// <summary>Um quadro da câmera ao vivo, para o PC tentar ler.</summary>
public sealed record QuadroCamera(byte[] Imagem, string Senha, string Dispositivo, bool AceitarMesmaFolha);

/// <summary><c>Numero</c>: "7" numa objetiva, "12b" num item de verdadeiro ou falso.</summary>
public sealed record ItemResposta(string Numero, string Marcada, string Correta, bool Acertou);

/// <summary>
/// Resposta a um quadro da câmera. <c>Estado</c>: procurando, enquadrar, poucaluz, codigoinvalido,
/// confirmando, pronto, mesmafolha ou senhaincorreta. <c>Cantos</c> são os 4 quadrados pretos
/// na imagem (x, y de 0 a 1), para o celular desenhar o contorno.
/// </summary>
public sealed record RespostaQuadro(
    string Estado,
    string Mensagem,
    double[]? Cantos = null,
    string? Id = null,
    string? IdProva = null,
    string? Matricula = null,
    int? Acertos = null,
    int? Total = null,
    double? Nota = null,
    double? NotaMaxima = null,
    double? ValorAbertas = null,
    int? EmBranco = null,
    int? Anuladas = null,
    IReadOnlyList<ItemResposta>? Itens = null,
    IReadOnlyList<string>? Avisos = null,
    string? Imagem = null,
    string? Nome = null,
    bool NomeSeguro = false);

/// <summary>
/// Servidor web temporário que recebe as fotos do celular. Todo endereço inclui um código secreto
/// aleatório (128 bits); sem ele o servidor responde 404. As fotos vão para uma pasta temporária,
/// e todo o processamento acontece no PC.
/// </summary>
public sealed class SessaoCelular : IAsyncDisposable
{
    public const long MaxBytesFoto = 30 * 1024 * 1024;

    readonly WebApplication _app;
    readonly ConcurrentDictionary<string, (EstadoFoto Estado, string Mensagem)> _status = new();
    int _contador;

    public ModoSessao Modo { get; }
    public string Titulo { get; }
    public string Token { get; }
    public int Porta { get; private set; }
    public string PastaFotos { get; }
    public bool EnvioConcluido { get; private set; }

    /// <summary>Disparado (em outra thread) quando uma foto termina de chegar.</summary>
    public event Action<FotoRecebida>? FotoRecebida;

    /// <summary>Disparado quando o celular toca em "Concluir envio".</summary>
    public event Action? Concluido;

    /// <summary>Lê um quadro da câmera ao vivo (chamado em outra thread). Sem ele, o celular só envia fotos.</summary>
    public Func<QuadroCamera, Task<RespostaQuadro>>? AnalisarQuadro { get; set; }

    /// <summary>Descarta um resultado já lido (o celular pediu para ler de novo). Recebe dispositivo e ID do resultado.</summary>
    public Func<string, string, Task<bool>>? Descartar { get; set; }

    public const int MaxBytesQuadro = 8 * 1024 * 1024;

    public string CaminhoBase => $"/s/{Token}/";
    public string? UrlLocal => EnderecoLan() is { } ip ? $"http://{ip}:{Porta}{CaminhoBase}" : null;

    SessaoCelular(ModoSessao modo, string titulo)
    {
        Modo = modo;
        Titulo = titulo;
        Token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        PastaFotos = Path.Combine(Path.GetTempPath(), "NotaCerta", "fotos-" + Token[..8]);
        Directory.CreateDirectory(PastaFotos);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Any, 0);
            k.Limits.MaxRequestBodySize = MaxBytesFoto;
        });
        _app = builder.Build();
        MapearRotas();
    }

    public static async Task<SessaoCelular> IniciarAsync(ModoSessao modo, string titulo)
    {
        var sessao = new SessaoCelular(modo, titulo);
        await sessao._app.StartAsync();
        var endereco = sessao._app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        sessao.Porta = new Uri(endereco.Replace("0.0.0.0", "localhost").Replace("[::]", "localhost")).Port;
        return sessao;
    }

    /// <summary>Atualiza o que o celular mostra para uma foto (ex.: "Prova 1A2B3C4D: 8/10").</summary>
    public void Informar(string idFoto, EstadoFoto estado, string mensagem) => _status[idFoto] = (estado, mensagem);

    void MapearRotas()
    {
        var html = LerPagina();

        _app.Use(async (ctx, proximo) =>
        {
            // Nada de cache nem indexação; o código secreto é a única porta de entrada.
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers["X-Robots-Tag"] = "noindex";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            var caminho = ctx.Request.Path.Value ?? "";
            if (!caminho.StartsWith("/s/", StringComparison.Ordinal) || !TokenConfere(caminho))
            {
                ctx.Response.StatusCode = 404;
                return;
            }
            // Sem a barra final, os endereços relativos da página ("info", "foto") apontariam para o lugar errado.
            if (caminho.Length == CaminhoBase.Length - 1)
            {
                ctx.Response.Redirect(CaminhoBase);
                return;
            }
            await proximo();
        });

        _app.MapGet("/s/{token}/", (string token) => Results.Content(html, "text/html; charset=utf-8"));

        _app.MapGet("/s/{token}/info", (string token) => Results.Json(new
        {
            modo = Modo == ModoSessao.Correcao ? "correcao" : "importacao",
            titulo = Titulo,
            cameraAoVivo = AnalisarQuadro is not null,
        }));

        _app.MapPost("/s/{token}/quadro", async (string token, HttpRequest req) =>
        {
            var analisar = AnalisarQuadro;
            if (analisar is null) return Results.NotFound();
            if (!(req.ContentType ?? "").StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest("Envie uma imagem.");
            var dispositivo = req.Headers["X-Dispositivo"].ToString();
            if (!DispositivoValido(dispositivo)) return Results.BadRequest("Dispositivo inválido.");

            using var ms = new MemoryStream();
            var buffer = new byte[81920];
            int n;
            while ((n = await req.Body.ReadAsync(buffer)) > 0)
            {
                if (ms.Length + n > MaxBytesQuadro) return Results.StatusCode(413);
                ms.Write(buffer, 0, n);
            }
            if (ms.Length == 0) return Results.BadRequest("Imagem vazia.");

            var quadro = new QuadroCamera(ms.ToArray(), SenhaDoCabecalho(req), dispositivo, req.Headers["X-Aceitar"] == "1");
            return Results.Json(await analisar(quadro));
        });

        _app.MapPost("/s/{token}/descartar/{id}", async (string token, string id, HttpRequest req) =>
        {
            var descartar = Descartar;
            var dispositivo = req.Headers["X-Dispositivo"].ToString();
            if (descartar is null || !DispositivoValido(dispositivo)) return Results.NotFound();
            return await descartar(dispositivo, id) ? Results.Ok() : Results.NotFound();
        });

        _app.MapPost("/s/{token}/foto", async (string token, HttpRequest req) =>
        {
            var tipo = req.ContentType ?? "";
            if (!tipo.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest("Envie uma imagem.");

            var ordem = Interlocked.Increment(ref _contador);
            var id = $"f{ordem:0000}";
            var ext = tipo.Contains("png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".jpg";
            var caminho = Path.Combine(PastaFotos, id + ext);
            await using (var arquivo = File.Create(caminho))
                await req.Body.CopyToAsync(arquivo);

            if (new FileInfo(caminho).Length == 0)
            {
                File.Delete(caminho);
                return Results.BadRequest("Imagem vazia.");
            }

            _status[id] = (EstadoFoto.Recebida, "Recebida no computador");
            FotoRecebida?.Invoke(new FotoRecebida(id, ordem, caminho, DateTime.Now, SenhaDoCabecalho(req)));
            return Results.Json(new { id });
        });

        _app.MapGet("/s/{token}/status", (string token) => Results.Json(
            _status.OrderBy(s => s.Key).Select(s => new
            {
                id = s.Key,
                estado = s.Value.Estado.ToString().ToLowerInvariant(),
                mensagem = s.Value.Mensagem,
            })));

        _app.MapPost("/s/{token}/concluir", (string token) =>
        {
            EnvioConcluido = true;
            Concluido?.Invoke();
            return Results.Ok();
        });
    }

    /// <summary>A senha vem codificada (encodeURIComponent), pois cabeçalhos HTTP não aceitam acentos.</summary>
    static string SenhaDoCabecalho(HttpRequest req)
    {
        var bruto = req.Headers["X-Senha"].ToString();
        if (bruto.Length is 0 or > 1000) return "";
        try { return Uri.UnescapeDataString(bruto); }
        catch (UriFormatException) { return ""; }
    }

    static bool DispositivoValido(string d) => d.Length is >= 8 and <= 40 && d.All(char.IsAsciiLetterOrDigit);

    bool TokenConfere(string caminho)
    {
        var resto = caminho.AsSpan(3);
        var fim = resto.IndexOf('/');
        var token = fim < 0 ? resto : resto[..fim];
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(token.ToString()), Encoding.ASCII.GetBytes(Token));
    }

    static string LerPagina()
    {
        using var s = typeof(SessaoCelular).Assembly.GetManifestResourceStream("celular.html")!;
        using var r = new StreamReader(s, Encoding.UTF8);
        return r.ReadToEnd();
    }

    /// <summary>IPv4 da placa de rede em uso (a que tem gateway), para acesso pela mesma rede.</summary>
    public static string? EnderecoLan()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up) continue;
            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = nic.GetIPProperties();
            if (!props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
                continue;
            var ip = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork);
            if (ip is not null) return ip.Address.ToString();
        }
        return null;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    /// <summary>Apaga as fotos recebidas nesta sessão.</summary>
    public void ApagarFotos()
    {
        try { Directory.Delete(PastaFotos, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
