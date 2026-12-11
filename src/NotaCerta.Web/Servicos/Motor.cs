using Microsoft.JSInterop;
using NotaCerta.Core;

namespace NotaCerta.Web.Servicos;

public enum EstadoLeitura { Procurando, Enquadrar, PoucaLuz, CodigoInvalido, Confirmando, Pronto, MesmaFolha, SenhaIncorreta }

/// <summary>O que saiu de um quadro da câmera ou de uma foto.</summary>
public sealed record Analise(
    EstadoLeitura Estado,
    string Mensagem,
    LeituraFolha? Leitura = null,
    GabaritoDecodificado? Gabarito = null,
    ResultadoCorrecao? Correcao = null,
    Ponto[]? Cantos = null);

/// <summary>
/// Leitura e correção no navegador. Igual à correção ao vivo do app de computador (<see cref="CorrecaoAoVivo"/>):
/// na câmera, só aceita a prova quando dois quadros seguidos dão a mesma leitura. A diferença é a cifra:
/// o PBKDF2 (lento de propósito) e o AES-GCM das provas antigas rodam no WebCrypto do navegador.
/// </summary>
public sealed class Motor(IJSRuntime js)
{
    readonly Dictionary<(string Qr, string Senha), GabaritoDecodificado?> _gabaritos = [];
    string? _pendente;
    string? _ultimaLida;

    public const int LeiturasIguais = 2;

    /// <summary>Esquece a última folha lida (para poder ler a mesma de novo).</summary>
    public void Esquecer()
    {
        _ultimaLida = null;
        _pendente = null;
    }

    /// <summary>Lê uma imagem. <paramref name="aoVivo"/>: exige leituras iguais seguidas e recusa a folha que acabou de ser lida.</summary>
    public async Task<Analise> AnalisarAsync(ImagemCinza imagem, string senha, bool aoVivo, bool aceitarMesmaFolha = false)
    {
        if (string.IsNullOrEmpty(senha))
            return new(EstadoLeitura.SenhaIncorreta, "Digite a senha usada ao gerar as provas.");

        LeituraFolha leitura;
        try
        {
            leitura = LeitorFolha.Ler(imagem);
        }
        catch (LeituraFolhaException ex)
        {
            _pendente = null;
            return ex.Etapa switch
            {
                EtapaLeitura.Qr => new(EstadoLeitura.Procurando, aoVivo ? "Aponte para o quadro GABARITO da prova." : ex.Message),
                EtapaLeitura.Marcadores => new(EstadoLeitura.Enquadrar, aoVivo ? "QR Code encontrado. Afaste um pouco: os 4 quadrados pretos precisam aparecer." : ex.Message),
                EtapaLeitura.Contraste => new(EstadoLeitura.PoucaLuz, "Pouca luz ou sombra sobre a folha. Ilumine melhor."),
                _ => new(EstadoLeitura.CodigoInvalido, ex.Message),
            };
        }

        var cantos = leitura.Layout.Marcadores.Select(leitura.LayoutParaImagem.Aplicar).ToArray();
        var (gabarito, erro) = await GabaritoAsync(leitura.CodigoQr, senha);
        if (gabarito is null)
        {
            _pendente = null;
            return new(erro!.SenhaIncorreta ? EstadoLeitura.SenhaIncorreta : EstadoLeitura.CodigoInvalido,
                erro.SenhaIncorreta ? $"A senha não abre o gabarito da prova {leitura.IdProva}. Confira a senha." : erro.Message,
                leitura, Cantos: cantos);
        }

        if (aoVivo)
        {
            var assinatura = CorrecaoAoVivo.Assinatura(leitura);
            if (!aceitarMesmaFolha && _ultimaLida == assinatura)
                return new(EstadoLeitura.MesmaFolha, "Esta folha acabou de ser corrigida. Coloque a próxima.", leitura, gabarito, Cantos: cantos);
            if (_pendente != assinatura)
            {
                _pendente = assinatura;
                return new(EstadoLeitura.Confirmando, "Lendo… segure firme.", leitura, gabarito, Cantos: cantos);
            }
            _pendente = null;
            _ultimaLida = assinatura;
        }

        var correcao = Corretor.Corrigir(gabarito.Respostas, leitura.Alternativas, leitura.Anuladas);
        return new(EstadoLeitura.Pronto, "Prova corrigida.", leitura, gabarito, correcao, cantos);
    }

    async Task<(GabaritoDecodificado? Gabarito, GabaritoInvalidoException? Erro)> GabaritoAsync(string qr, string senha)
    {
        if (_gabaritos.TryGetValue((qr, senha), out var conhecido))
            return (conhecido, conhecido is null ? new GabaritoInvalidoException("Senha incorreta.", senhaIncorreta: true) : null);
        try
        {
            var d = GabaritoCrypto.Derivacao(qr);
            var chave = await js.InvokeAsync<byte[]>("nc.pbkdf2", senha, d.Sal, d.Iteracoes, d.Tamanho);
            GabaritoDecodificado g;
            if (GabaritoCrypto.Antigo(qr))
            {
                var p = GabaritoCrypto.PartesFormatoAntigo(qr);
                var texto = await js.InvokeAsync<byte[]?>("nc.aesGcm", chave, p.Nonce, p.Cifra, p.Etiqueta, p.DadosAutenticados);
                g = GabaritoCrypto.AbrirFormatoAntigo(p, texto);
            }
            else
            {
                g = GabaritoCrypto.DecodificarComChave(qr, chave);
            }
            Array.Clear(chave);
            _gabaritos[(qr, senha)] = g;
            return (g, null);
        }
        catch (GabaritoInvalidoException ex)
        {
            if (ex.SenhaIncorreta) _gabaritos[(qr, senha)] = null;
            return (null, ex);
        }
    }

    /// <summary>Esquece os gabaritos decifrados (ao trocar a senha).</summary>
    public void LimparGabaritos() => _gabaritos.Clear();
}
