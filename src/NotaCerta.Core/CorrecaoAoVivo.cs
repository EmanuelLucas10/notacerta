namespace NotaCerta.Core;

public enum EstadoAoVivo { Procurando, Enquadrar, PoucaLuz, CodigoInvalido, Confirmando, Pronto, MesmaFolha, SenhaIncorreta }

/// <summary>O que o PC concluiu de um quadro da câmera do celular.</summary>
public sealed record AnaliseAoVivo(
    EstadoAoVivo Estado,
    string Mensagem,
    LeituraFolha? Leitura = null,
    GabaritoDecodificado? Gabarito = null,
    ResultadoCorrecao? Correcao = null,
    Ponto[]? Cantos = null);

/// <summary>
/// Correção pela câmera ao vivo: o celular manda quadros seguidos e o PC lê cada um.
/// Só dá a prova por lida quando <see cref="LeiturasIguais"/> quadros seguidos dão exatamente
/// a mesma leitura (ID, matrícula e marcações), o que descarta quadros tremidos ou meio enquadrados.
/// Thread-safe: vários celulares podem mandar quadros ao mesmo tempo.
/// </summary>
public sealed class CorrecaoAoVivo
{
    readonly object _trava = new();
    readonly Dictionary<(string Qr, string Senha), GabaritoDecodificado?> _gabaritos = [];
    readonly Dictionary<string, (string Assinatura, int Vezes)> _pendente = [];
    readonly Dictionary<string, string> _ultimaLida = [];

    public int LeiturasIguais { get; init; } = 2;

    public AnaliseAoVivo Analisar(ImagemCinza imagem, string senha, string dispositivo, bool aceitarMesmaFolha = false)
    {
        if (string.IsNullOrEmpty(senha))
            return new(EstadoAoVivo.SenhaIncorreta, "Digite a senha usada ao gerar as provas.");

        LeituraFolha leitura;
        try
        {
            leitura = LeitorFolha.Ler(imagem);
        }
        catch (LeituraFolhaException ex)
        {
            lock (_trava) _pendente.Remove(dispositivo);
            return ex.Etapa switch
            {
                EtapaLeitura.Qr => new(EstadoAoVivo.Procurando, "Aponte para o quadro GABARITO da prova."),
                EtapaLeitura.Marcadores => new(EstadoAoVivo.Enquadrar, "QR Code encontrado. Afaste um pouco: os 4 quadrados pretos precisam aparecer."),
                EtapaLeitura.Contraste => new(EstadoAoVivo.PoucaLuz, "Pouca luz ou sombra sobre a folha. Ilumine melhor."),
                _ => new(EstadoAoVivo.CodigoInvalido, ex.Message),
            };
        }

        var cantos = leitura.Layout.Marcadores.Select(leitura.LayoutParaImagem.Aplicar).ToArray();
        var gabarito = Gabarito(leitura.CodigoQr, senha, out var erro);
        if (gabarito is null)
        {
            lock (_trava) _pendente.Remove(dispositivo);
            return new(erro!.SenhaIncorreta ? EstadoAoVivo.SenhaIncorreta : EstadoAoVivo.CodigoInvalido,
                erro.SenhaIncorreta ? $"A senha não abre o gabarito da prova {leitura.IdProva}. Confira a senha." : erro.Message,
                leitura, Cantos: cantos);
        }

        var assinatura = Assinatura(leitura);
        lock (_trava)
        {
            if (!aceitarMesmaFolha && _ultimaLida.TryGetValue(dispositivo, out var ultima) && ultima == assinatura)
                return new(EstadoAoVivo.MesmaFolha, "Esta folha acabou de ser corrigida. Coloque a próxima.", leitura, gabarito, Cantos: cantos);

            var vezes = _pendente.TryGetValue(dispositivo, out var p) && p.Assinatura == assinatura ? p.Vezes + 1 : 1;
            if (vezes < LeiturasIguais)
            {
                _pendente[dispositivo] = (assinatura, vezes);
                return new(EstadoAoVivo.Confirmando, "Lendo… segure firme.", leitura, gabarito, Cantos: cantos);
            }
            _pendente.Remove(dispositivo);
            _ultimaLida[dispositivo] = assinatura;
        }

        var correcao = Corretor.Corrigir(gabarito.Respostas, leitura.Alternativas, leitura.Anuladas);
        return new(EstadoAoVivo.Pronto, "Prova corrigida.", leitura, gabarito, correcao, cantos);
    }

    /// <summary>Esquece a última folha lida neste celular (ex.: o resultado foi descartado para ler de novo).</summary>
    public void Esquecer(string dispositivo)
    {
        lock (_trava)
        {
            _ultimaLida.Remove(dispositivo);
            _pendente.Remove(dispositivo);
        }
    }

    GabaritoDecodificado? Gabarito(string qr, string senha, out GabaritoInvalidoException? erro)
    {
        erro = null;
        lock (_trava)
            if (_gabaritos.TryGetValue((qr, senha), out var conhecido))
            {
                if (conhecido is null) erro = new GabaritoInvalidoException("Senha incorreta.", senhaIncorreta: true);
                return conhecido;
            }

        // A derivação da chave é lenta de propósito; o cache evita repeti-la a cada quadro.
        GabaritoDecodificado? g = null;
        try
        {
            g = GabaritoCrypto.Decodificar(qr, senha);
        }
        catch (GabaritoInvalidoException ex)
        {
            erro = ex;
            if (!ex.SenhaIncorreta) return null;
        }
        lock (_trava) _gabaritos[(qr, senha)] = g;
        return g;
    }

    public static string Assinatura(LeituraFolha l) =>
        l.IdProva + "|" + l.Matricula + "|" + new string(l.Marcacoes.Select(m => m.Situacao switch
        {
            SituacaoMarcacao.Marcada => Letras.De(m.Alternativa!.Value),
            SituacaoMarcacao.Multipla => '*',
            _ => '-',
        }).ToArray());
}
