using System.Buffers.Text;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace NotaCerta.Core;

public sealed class GabaritoInvalidoException(string mensagem, bool senhaIncorreta = false) : Exception(mensagem)
{
    /// <summary>O código é válido, mas a senha não o decifra.</summary>
    public bool SenhaIncorreta { get; } = senhaIncorreta;
}

/// <summary>
/// Formato da folha de respostas, gravado às claras no QR para que a leitura saiba onde
/// estão as bolinhas antes de pedir a senha. Não revela nenhuma resposta.
/// </summary>
public sealed partial record InfoLayout(int Questoes, int Alternativas, int Digitos, ModeloQuadro Modelo = ModeloQuadro.Compacto)
{
    /// <summary>Formato usado pelo código NC3 (também entra nos dados autenticados dele).</summary>
    public override string ToString() => $"Q{Questoes}A{Alternativas}M{Digitos}";

    public static InfoLayout? TentarLer(string texto)
    {
        var m = Padrao().Match(texto);
        if (!m.Success) return null;
        var info = new InfoLayout(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), ModeloQuadro.Classico);
        return info.Valido ? info : null;
    }

    public bool Valido => this is { Questoes: >= 1 and <= 200, Alternativas: >= DadosProva.MinAlternativas and <= Questao.MaxAlternativas, Digitos: >= 0 and <= DadosProva.MaxDigitosMatricula };

    [GeneratedRegex(@"^Q(\d{1,3})A(\d)M(\d{1,2})$")]
    private static partial Regex Padrao();
}

/// <summary>Desenho do quadro de respostas. O clássico é o das provas impressas com o código NC3.</summary>
public enum ModeloQuadro { Classico, Compacto }

public sealed record GabaritoDecodificado(string IdProva, InfoLayout Layout, IReadOnlyList<int> Respostas)
{
    public string Letras => new(Respostas.Select(Core.Letras.De).ToArray());
}

/// <summary>
/// Cifra o gabarito de uma versão para o QR Code.
///
/// Formato atual (NC4): só algarismos, porque o QR guarda números no modo mais denso que existe e
/// assim o código cabe num QR de poucos módulos (quadradinhos grandes, que resistem a falhas de impressão).
/// Os algarismos são um número grande que, em bytes, é:
/// <c>4 | ID (4) | questões (1) | alternativas·16 + dígitos (1) | etiqueta (8) | respostas cifradas</c>.
/// As respostas vão empacotadas em base "alternativas" (20 questões de A–E ocupam 6 bytes).
///
/// A cifra é uma construção SIV: chaves de PBKDF2-SHA256 sobre a senha (com o ID como sal),
/// etiqueta = HMAC-SHA256(cabeçalho + respostas) truncado em 8 bytes, e as respostas são cifradas
/// com um fluxo HMAC derivado da etiqueta. Sem a senha não se vê nenhuma resposta; senha errada ou
/// código adulterado são recusados.
///
/// Formato antigo (NC3, provas impressas antes): <c>NC3:&lt;ID&gt;:&lt;layout&gt;:&lt;base64url(sal | nonce | tag | cifra)&gt;</c>,
/// com AES-256-GCM. Continua sendo lido.
/// </summary>
public static class GabaritoCrypto
{
    public const string Prefixo = "NC3";
    public const int Iteracoes = 150_000;
    const int TamSal = 16, TamNonce = 12, TamTag = 16, TamChave = 32;
    const int TamCabecalho = TamSal + TamNonce + TamTag;

    const byte Versao4 = 4;
    const int TamCabecalho4 = 7, TamEtiqueta4 = 8;

    /// <summary>O código é do formato antigo (NC3)?</summary>
    public static bool Antigo(string conteudoQr) => (conteudoQr ?? "").TrimStart().StartsWith(Prefixo + ":", StringComparison.Ordinal);

    public static string Codificar(string idProva, InfoLayout layout, IReadOnlyList<int> respostas, string senha)
    {
        ValidarId(idProva);
        if (string.IsNullOrEmpty(senha)) throw new ArgumentException("A senha não pode ser vazia.", nameof(senha));
        if (respostas.Count == 0) throw new ArgumentException("O gabarito está vazio.", nameof(respostas));
        if (respostas.Count != layout.Questoes)
            throw new ArgumentException("O número de respostas não bate com o layout.", nameof(respostas));
        if (!layout.Valido) throw new ArgumentException("Formato de folha inválido.", nameof(layout));
        for (int i = 0; i < respostas.Count; i++)
            if (respostas[i] < 0 || respostas[i] >= layout.Alternativas)
                throw new ArgumentOutOfRangeException(nameof(respostas), $"Resposta inválida na posição {i + 1}.");

        var cabecalho = Cabecalho4(idProva, layout);
        var texto = Empacotar(respostas, layout.Alternativas);

        var (chaveMac, chaveFluxo) = Chaves4(senha, idProva);
        try
        {
            var etiqueta = Etiqueta4(chaveMac, cabecalho, texto);
            var cifra = Fluxo4(chaveFluxo, etiqueta, texto);
            byte[] pacote = [.. cabecalho, .. etiqueta, .. cifra];
            return new BigInteger(pacote, isUnsigned: true, isBigEndian: true).ToString();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chaveMac);
            CryptographicOperations.ZeroMemory(chaveFluxo);
        }
    }

    /// <summary>Lê ID e layout sem a senha. Lança <see cref="GabaritoInvalidoException"/> se não for um código do NotaCerta.</summary>
    public static (string Id, InfoLayout Layout) LerCabecalho(string conteudoQr)
    {
        if (Antigo(conteudoQr)) return LerCabecalho3(conteudoQr);
        var (id, layout, _) = Abrir4(conteudoQr);
        return (id, layout);
    }

    public static GabaritoDecodificado Decodificar(string conteudoQr, string senha)
    {
        if (Antigo(conteudoQr)) return Decodificar3(conteudoQr, senha);
        var d = Derivacao(conteudoQr);
        var chave = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(senha ?? ""), d.Sal, d.Iteracoes, HashAlgorithmName.SHA256, d.Tamanho);
        try
        {
            return DecodificarComChave(conteudoQr, chave);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chave);
        }
    }

    /// <summary>Parâmetros do PBKDF2-SHA256 que transforma a senha na chave deste código.</summary>
    public sealed record ParametrosChave(byte[] Sal, int Iteracoes, int Tamanho);

    /// <summary>
    /// Como derivar a chave deste código. Serve para quem calcula o PBKDF2 fora daqui (o site de correção
    /// usa o WebCrypto do navegador, muito mais rápido que o C# interpretado).
    /// </summary>
    public static ParametrosChave Derivacao(string conteudoQr)
    {
        if (Antigo(conteudoQr)) return new(PartesFormatoAntigo(conteudoQr).Sal, Iteracoes, TamChave);
        var (id, _, _) = Abrir4(conteudoQr);
        return new([.. "NotaCerta/NC4/"u8, .. Convert.FromHexString(id)], Iteracoes, 64);
    }

    /// <summary>Decifra um código atual (NC4) com a chave já derivada (ver <see cref="Derivacao"/>).</summary>
    public static GabaritoDecodificado DecodificarComChave(string conteudoQr, byte[] chave)
    {
        if (Antigo(conteudoQr)) throw new ArgumentException("Use AbrirFormatoAntigo para códigos NC3.", nameof(conteudoQr));
        if (chave.Length != 64) throw new ArgumentException("A chave deve ter 64 bytes.", nameof(chave));
        var (id, layout, pacote) = Abrir4(conteudoQr);
        var cabecalho = pacote.AsSpan(0, TamCabecalho4).ToArray();
        var etiqueta = pacote.AsSpan(TamCabecalho4, TamEtiqueta4).ToArray();
        var cifra = pacote.AsSpan(TamCabecalho4 + TamEtiqueta4).ToArray();

        var chaveMac = chave[..32];
        var chaveFluxo = chave[32..];
        try
        {
            var texto = Fluxo4(chaveFluxo, etiqueta, cifra);
            if (!CryptographicOperations.FixedTimeEquals(etiqueta, Etiqueta4(chaveMac, cabecalho, texto)))
                throw new GabaritoInvalidoException("Senha incorreta, ou o código foi alterado.", senhaIncorreta: true);
            var respostas = Desempacotar(texto, layout.Questoes, layout.Alternativas)
                ?? throw new GabaritoInvalidoException("O gabarito decifrado contém valores inválidos.");
            return new GabaritoDecodificado(id, layout, respostas);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chaveMac);
            CryptographicOperations.ZeroMemory(chaveFluxo);
        }
    }

    public static bool IdValido(string id) =>
        id.Length == 8 && id.All(c => c is >= '0' and <= '9' or >= 'A' and <= 'F');

    static void ValidarId(string id)
    {
        if (!IdValido(id)) throw new ArgumentException("O ID deve ter 8 caracteres hexadecimais maiúsculos.", nameof(id));
    }

    // ---------- NC4 ----------

    static byte[] Cabecalho4(string id, InfoLayout layout) =>
        [Versao4, .. Convert.FromHexString(id), (byte)layout.Questoes, (byte)(layout.Alternativas << 4 | layout.Digitos)];

    /// <summary>Bytes que as respostas ocupam: o menor tamanho que cabe alternativas^questões.</summary>
    static int TamRespostas(int questoes, int alternativas) =>
        Math.Max(1, (BigInteger.Pow(alternativas, questoes) - 1).GetByteCount(isUnsigned: true));

    static byte[] Empacotar(IReadOnlyList<int> respostas, int alternativas)
    {
        var valor = BigInteger.Zero;
        for (int i = respostas.Count - 1; i >= 0; i--) valor = valor * alternativas + respostas[i];
        var tam = TamRespostas(respostas.Count, alternativas);
        var bytes = new byte[tam];
        var minimos = valor.ToByteArray(isUnsigned: true, isBigEndian: true);
        if (!valor.IsZero) minimos.CopyTo(bytes, tam - minimos.Length);
        return bytes;
    }

    static int[]? Desempacotar(byte[] bytes, int questoes, int alternativas)
    {
        var valor = new BigInteger(bytes, isUnsigned: true, isBigEndian: true);
        if (valor >= BigInteger.Pow(alternativas, questoes)) return null;
        var respostas = new int[questoes];
        for (int i = 0; i < questoes; i++)
        {
            respostas[i] = (int)(valor % alternativas);
            valor /= alternativas;
        }
        return respostas;
    }

    static (string Id, InfoLayout Layout, byte[] Pacote) Abrir4(string conteudoQr)
    {
        var texto = (conteudoQr ?? "").Trim();
        if (texto.Length is < 20 or > 400 || !texto.All(char.IsAsciiDigit))
            throw new GabaritoInvalidoException("O QR Code lido não é de uma prova do NotaCerta.");
        var pacote = BigInteger.Parse(texto).ToByteArray(isUnsigned: true, isBigEndian: true);
        if (pacote.Length < TamCabecalho4 + TamEtiqueta4 + 1 || pacote[0] != Versao4)
            throw new GabaritoInvalidoException("O QR Code lido não é de uma prova do NotaCerta.");

        var id = Convert.ToHexString(pacote, 1, 4);
        var layout = new InfoLayout(pacote[5], pacote[6] >> 4, pacote[6] & 0xF, ModeloQuadro.Compacto);
        if (!layout.Valido)
            throw new GabaritoInvalidoException("O formato da folha no código é inválido.");
        if (pacote.Length != TamCabecalho4 + TamEtiqueta4 + TamRespostas(layout.Questoes, layout.Alternativas))
            throw new GabaritoInvalidoException("O código está corrompido ou incompleto.");
        return (id, layout, pacote);
    }

    static (byte[] Mac, byte[] Fluxo) Chaves4(string senha, string id)
    {
        byte[] sal = [.. "NotaCerta/NC4/"u8, .. Convert.FromHexString(id)];
        var chave = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(senha), sal, Iteracoes, HashAlgorithmName.SHA256, 64);
        try
        {
            return (chave[..32], chave[32..]);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chave);
        }
    }

    static byte[] Etiqueta4(byte[] chaveMac, byte[] cabecalho, byte[] texto) =>
        HMACSHA256.HashData(chaveMac, (byte[])[.. cabecalho, .. texto])[..TamEtiqueta4];

    /// <summary>XOR com o fluxo HMAC(chave, etiqueta | contador); serve para cifrar e decifrar.</summary>
    static byte[] Fluxo4(byte[] chaveFluxo, byte[] etiqueta, byte[] dados)
    {
        var saida = new byte[dados.Length];
        for (int bloco = 0; bloco * 32 < dados.Length; bloco++)
        {
            var fluxo = HMACSHA256.HashData(chaveFluxo, (byte[])[.. etiqueta, (byte)(bloco >> 8), (byte)bloco]);
            for (int i = 0; i < 32 && bloco * 32 + i < dados.Length; i++)
                saida[bloco * 32 + i] = (byte)(dados[bloco * 32 + i] ^ fluxo[i]);
        }
        return saida;
    }

    // ---------- NC3 (só leitura) ----------

    /// <summary>Gera um código no formato antigo (NC3). Só para testes de compatibilidade.</summary>
    public static string CodificarFormatoAntigo(string idProva, InfoLayout layout, IReadOnlyList<int> respostas, string senha)
    {
        if (OperatingSystem.IsBrowser()) throw new PlatformNotSupportedException();
        var texto = respostas.Select(r => (byte)r).ToArray();
        var pacote = new byte[TamCabecalho + texto.Length];
        RandomNumberGenerator.Fill(pacote.AsSpan(0, TamSal + TamNonce));
        var chave = DerivarChave3(senha, pacote.AsSpan(0, TamSal));
        try
        {
            using var aes = new AesGcm(chave, TamTag);
            aes.Encrypt(pacote.AsSpan(TamSal, TamNonce), texto, pacote.AsSpan(TamCabecalho), pacote.AsSpan(TamSal + TamNonce, TamTag),
                Dados3(idProva, layout));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chave);
        }
        return $"{Prefixo}:{idProva}:{layout}:{Base64Url.EncodeToString(pacote)}";
    }

    static (string Id, InfoLayout Layout) LerCabecalho3(string conteudoQr)
    {
        var partes = conteudoQr.Trim().Split(':');
        if (partes.Length != 4 || partes[0] != Prefixo)
            throw new GabaritoInvalidoException("O QR Code lido não é de uma prova do NotaCerta.");
        if (!IdValido(partes[1]))
            throw new GabaritoInvalidoException("O ID da prova no código é inválido.");
        var layout = InfoLayout.TentarLer(partes[2])
            ?? throw new GabaritoInvalidoException("O formato da folha no código é inválido.");
        return (partes[1], layout);
    }

    /// <summary>As partes de um código NC3, para quem decifra o AES-GCM fora daqui (o navegador não tem AES no C#).</summary>
    public sealed record CifraAntiga(string Id, InfoLayout Layout, byte[] Sal, byte[] Nonce, byte[] Cifra, byte[] Etiqueta, byte[] DadosAutenticados);

    public static CifraAntiga PartesFormatoAntigo(string conteudoQr)
    {
        var (id, layout) = LerCabecalho3(conteudoQr);
        var base64 = conteudoQr.Trim().Split(':')[3];
        byte[] pacote;
        try
        {
            pacote = Base64Url.DecodeFromChars(base64);
        }
        catch (FormatException)
        {
            throw new GabaritoInvalidoException("O código está corrompido ou incompleto.");
        }
        if (pacote.Length != TamCabecalho + layout.Questoes)
            throw new GabaritoInvalidoException("O código está corrompido ou incompleto.");
        return new CifraAntiga(id, layout, pacote[..TamSal], pacote[TamSal..(TamSal + TamNonce)], pacote[TamCabecalho..],
            pacote[(TamSal + TamNonce)..TamCabecalho], Dados3(id, layout));
    }

    /// <summary>Confere e monta o gabarito de um NC3 já decifrado; <paramref name="texto"/> null = a etiqueta não bateu (senha errada).</summary>
    public static GabaritoDecodificado AbrirFormatoAntigo(CifraAntiga partes, byte[]? texto)
    {
        if (texto is null)
            throw new GabaritoInvalidoException("Senha incorreta, ou o código foi alterado.", senhaIncorreta: true);
        if (texto.Length != partes.Layout.Questoes || texto.Any(b => b >= partes.Layout.Alternativas))
            throw new GabaritoInvalidoException("O gabarito decifrado contém valores inválidos.");
        return new GabaritoDecodificado(partes.Id, partes.Layout, texto.Select(b => (int)b).ToArray());
    }

    static GabaritoDecodificado Decodificar3(string conteudoQr, string senha)
    {
        var partes = PartesFormatoAntigo(conteudoQr);
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("No navegador, decifre o NC3 com o WebCrypto (PartesFormatoAntigo/AbrirFormatoAntigo).");
        var texto = new byte[partes.Cifra.Length];
        var chave = DerivarChave3(senha ?? "", partes.Sal);
        try
        {
            using var aes = new AesGcm(chave, TamTag);
            aes.Decrypt(partes.Nonce, partes.Cifra, partes.Etiqueta, texto, partes.DadosAutenticados);
        }
        catch (CryptographicException)
        {
            texto = null;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(chave);
        }
        return AbrirFormatoAntigo(partes, texto);
    }

    static byte[] DerivarChave3(string senha, ReadOnlySpan<byte> sal) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(senha), sal, Iteracoes, HashAlgorithmName.SHA256, TamChave);

    static byte[] Dados3(string id, InfoLayout layout) => Encoding.ASCII.GetBytes($"{Prefixo}:{id}:{layout}");
}
