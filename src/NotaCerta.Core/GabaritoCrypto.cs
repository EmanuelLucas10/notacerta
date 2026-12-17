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
/// <param name="Questoes">Questões objetivas, as primeiras da folha.</param>
/// <param name="ItensVF">Uma letra por questão de verdadeiro ou falso, com o número de itens dela em hexadecimal ("4A" = 4 e 10 itens).</param>
public sealed partial record InfoLayout(int Questoes, int Alternativas, int Digitos, ModeloQuadro Modelo = ModeloQuadro.Compacto, string ItensVF = "")
{
    /// <summary>Linhas de bolinhas: uma por objetiva e uma por item de verdadeiro ou falso.</summary>
    public int Linhas => Questoes + ItensVF.Sum(Itens);

    /// <summary>Questões que a câmera corrige (objetivas e de verdadeiro ou falso).</summary>
    public int QuestoesNoGabarito => Questoes + ItensVF.Length;

    static int Itens(char c) => char.IsAsciiHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : 0;

    public static string MontarItensVF(IEnumerable<int> itens) => string.Concat(itens.Select(n => n.ToString("X")));

    /// <summary>O que há numa linha do gabarito.</summary>
    public LinhaGabarito Linha(int indice)
    {
        if (indice < Questoes) return new LinhaGabarito(indice + 1, null, 1, Alternativas);
        var resto = indice - Questoes;
        for (int q = 0; q < ItensVF.Length; q++)
        {
            var n = Itens(ItensVF[q]);
            if (resto < n) return new LinhaGabarito(Questoes + q + 1, resto, n, 2);
            resto -= n;
        }
        throw new ArgumentOutOfRangeException(nameof(indice));
    }

    /// <summary>Formato usado pelo código NC3 (também entra nos dados autenticados dele).</summary>
    public override string ToString() => $"Q{Questoes}A{Alternativas}M{Digitos}";

    public static InfoLayout? TentarLer(string texto)
    {
        var m = Padrao().Match(texto);
        if (!m.Success) return null;
        var info = new InfoLayout(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), ModeloQuadro.Classico);
        return info.Valido ? info : null;
    }

    public bool Valido => Linhas is >= 1 and <= 200 && ItensVF.All(c => Itens(c) is >= 1 and <= Questao.MaxItens) && this is { Questoes: >= 0 and <= 200, Alternativas: >= DadosProva.MinAlternativas and <= Questao.MaxAlternativas, Digitos: >= 0 and <= DadosProva.MaxDigitosMatricula };

    [GeneratedRegex(@"^Q(\d{1,3})A(\d)M(\d{1,2})$")]
    private static partial Regex Padrao();
}

/// <summary>Uma linha de bolinhas. <see cref="Item"/> é nulo nas objetivas.</summary>
public readonly record struct LinhaGabarito(int Numero, int? Item, int ItensDaQuestao, int Bolhas)
{
    public bool VerdadeiroFalso => Item is not null;

    /// <summary>"7" numa objetiva; "12b" no segundo item da questão 12.</summary>
    public string Rotulo => Item is int i ? $"{Numero}{Letras.DeItem(i)}" : Numero.ToString();
    public char Letra(int bolha) => VerdadeiroFalso ? (bolha == 0 ? 'V' : 'F') : Letras.De(bolha);
}

/// <summary>Pontos de cada questão do gabarito (na ordem da folha) e a soma das abertas.</summary>
public sealed record ValoresProva(IReadOnlyList<double> Questoes, double Abertas);

/// <summary>Desenho do quadro de respostas. O clássico é o das provas impressas com o código NC3.</summary>
public enum ModeloQuadro { Classico, Compacto }

public sealed record GabaritoDecodificado(string IdProva, InfoLayout Layout, IReadOnlyList<int> Respostas, ValoresProva? Valores = null)
{
    /// <summary>Uma letra por linha: A–E nas objetivas, V ou F nos itens.</summary>
    public string Letras => new(Respostas.Select((r, i) => Layout.Linha(i).Letra(r)).ToArray());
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
/// Formato NC5, usado só quando a prova tem verdadeiro ou falso ou valor por questão (as outras continuam
/// em NC4, que as versões anteriores leem). Mesma cifra, com o cabeçalho
/// <c>5 | ID (4) | objetivas (1) | alternativas·16 + dígitos (1) | questões V/F (1) | itens de cada uma (meio byte)</c>
/// e, cifrados: as objetivas, os itens V/F (base 2) e a tabela de valores (nº de valores diferentes; os valores
/// e o total das abertas em centésimos, 2 bytes cada; qual deles é o de cada questão, em base desse número).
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

    const byte Versao4 = 4, Versao5 = 5;
    const int TamCabecalho4 = 7, TamEtiqueta4 = 8;

    /// <summary>O código é do formato antigo (NC3)?</summary>
    public static bool Antigo(string conteudoQr) => (conteudoQr ?? "").TrimStart().StartsWith(Prefixo + ":", StringComparison.Ordinal);

    public static string Codificar(string idProva, InfoLayout layout, IReadOnlyList<int> respostas, string senha, ValoresProva? valores = null)
    {
        ValidarId(idProva);
        if (string.IsNullOrEmpty(senha)) throw new ArgumentException("A senha não pode ser vazia.", nameof(senha));
        if (respostas.Count == 0) throw new ArgumentException("O gabarito está vazio.", nameof(respostas));
        if (respostas.Count != layout.Linhas)
            throw new ArgumentException("O número de respostas não bate com o layout.", nameof(respostas));
        if (!layout.Valido) throw new ArgumentException("Formato de folha inválido.", nameof(layout));
        for (int i = 0; i < respostas.Count; i++)
            if (respostas[i] < 0 || respostas[i] >= layout.Linha(i).Bolhas)
                throw new ArgumentOutOfRangeException(nameof(respostas), $"Resposta inválida na posição {i + 1}.");

        var novo = layout.ItensVF.Length > 0 || valores is not null;
        var cabecalho = novo ? Cabecalho5(idProva, layout) : Cabecalho4(idProva, layout);
        var texto = novo ? Texto5(layout, respostas, valores) : Empacotar(respostas, layout.Alternativas);

        var (chaveMac, chaveFluxo) = Chaves(senha, Sal(cabecalho[0], idProva));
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
        var (id, layout, _, _) = Abrir(conteudoQr);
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
        var (id, _, pacote, _) = Abrir(conteudoQr);
        return new(Sal(pacote[0], id), Iteracoes, 64);
    }

    /// <summary>Decifra um código atual (NC4 ou NC5) com a chave já derivada (ver <see cref="Derivacao"/>).</summary>
    public static GabaritoDecodificado DecodificarComChave(string conteudoQr, byte[] chave)
    {
        if (Antigo(conteudoQr)) throw new ArgumentException("Use AbrirFormatoAntigo para códigos NC3.", nameof(conteudoQr));
        if (chave.Length != 64) throw new ArgumentException("A chave deve ter 64 bytes.", nameof(chave));
        var (id, layout, pacote, tamCabecalho) = Abrir(conteudoQr);
        var cabecalho = pacote.AsSpan(0, tamCabecalho).ToArray();
        var etiqueta = pacote.AsSpan(tamCabecalho, TamEtiqueta4).ToArray();
        var cifra = pacote.AsSpan(tamCabecalho + TamEtiqueta4).ToArray();

        var chaveMac = chave[..32];
        var chaveFluxo = chave[32..];
        try
        {
            var texto = Fluxo4(chaveFluxo, etiqueta, cifra);
            if (!CryptographicOperations.FixedTimeEquals(etiqueta, Etiqueta4(chaveMac, cabecalho, texto)))
                throw new GabaritoInvalidoException("Senha incorreta, ou o código foi alterado.", senhaIncorreta: true);
            if (pacote[0] == Versao5) return Ler5(id, layout, texto);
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

    static (string Id, InfoLayout Layout, byte[] Pacote, int TamCabecalho) Abrir(string conteudoQr)
    {
        var texto = (conteudoQr ?? "").Trim();
        if (texto.Length is < 20 or > 900 || !texto.All(char.IsAsciiDigit))
            throw new GabaritoInvalidoException("O QR Code lido não é de uma prova do NotaCerta.");
        var pacote = BigInteger.Parse(texto).ToByteArray(isUnsigned: true, isBigEndian: true);
        if (pacote.Length < TamCabecalho4 + TamEtiqueta4 + 1 || pacote[0] is not (Versao4 or Versao5))
            throw new GabaritoInvalidoException("O QR Code lido não é de uma prova do NotaCerta.");

        var id = Convert.ToHexString(pacote, 1, 4);
        var tamCabecalho = TamCabecalho4;
        var itensVF = "";
        if (pacote[0] == Versao5)
        {
            int n = pacote[7], bytes = (n + 1) / 2;
            tamCabecalho = TamCabecalho4 + 1 + bytes;
            if (pacote.Length < tamCabecalho + TamEtiqueta4 + 1)
                throw new GabaritoInvalidoException("O código está corrompido ou incompleto.");
            itensVF = Convert.ToHexString(pacote, 8, bytes)[..n];
        }
        var layout = new InfoLayout(pacote[5], pacote[6] >> 4, pacote[6] & 0xF, ModeloQuadro.Compacto, itensVF);
        if (!layout.Valido)
            throw new GabaritoInvalidoException("O formato da folha no código é inválido.");
        if (pacote[0] == Versao4 && pacote.Length != TamCabecalho4 + TamEtiqueta4 + TamRespostas(layout.Questoes, layout.Alternativas))
            throw new GabaritoInvalidoException("O código está corrompido ou incompleto.");
        return (id, layout, pacote, tamCabecalho);
    }

    // ---------- NC5 ----------

    static byte[] Cabecalho5(string id, InfoLayout layout)
    {
        var itens = layout.ItensVF;
        return [Versao5, .. Convert.FromHexString(id), (byte)layout.Questoes, (byte)(layout.Alternativas << 4 | layout.Digitos),
                (byte)itens.Length, .. Convert.FromHexString(itens.Length % 2 == 0 ? itens : itens + "0")];
    }

    static byte[] Texto5(InfoLayout layout, IReadOnlyList<int> respostas, ValoresProva? valores)
    {
        var bytes = new List<byte>();
        if (layout.Questoes > 0) bytes.AddRange(Empacotar(respostas.Take(layout.Questoes).ToArray(), layout.Alternativas));
        if (layout.ItensVF.Length > 0) bytes.AddRange(Empacotar(respostas.Skip(layout.Questoes).ToArray(), 2));
        if (valores is null)
        {
            bytes.Add(0);
            return [.. bytes];
        }
        if (valores.Questoes.Count != layout.QuestoesNoGabarito)
            throw new ArgumentException("O número de valores não bate com o layout.", nameof(valores));
        var centesimos = valores.Questoes.Select(v => Questao.ValorValido(v)
            ? (int)Math.Round(v * 100) : throw new ArgumentOutOfRangeException(nameof(valores), "Valor de questão inválido.")).ToArray();
        var diferentes = centesimos.Distinct().Order().ToArray();
        bytes.Add((byte)diferentes.Length);
        foreach (var v in diferentes) Curto(v);
        // As abertas somadas podem passar do que cabe em 2 bytes (655,35); aí o total fica no limite.
        Curto(Math.Min(ushort.MaxValue, (int)Math.Round(valores.Abertas * 100)));
        if (diferentes.Length > 1)
            bytes.AddRange(Empacotar(centesimos.Select(v => Array.IndexOf(diferentes, v)).ToArray(), diferentes.Length));
        return [.. bytes];

        void Curto(int v) { bytes.Add((byte)(v >> 8)); bytes.Add((byte)v); }
    }

    static GabaritoDecodificado Ler5(string id, InfoLayout layout, byte[] texto)
    {
        var posicao = 0;
        var respostas = new List<int>();
        if (layout.Questoes > 0) respostas.AddRange(Bloco(layout.Questoes, layout.Alternativas));
        if (layout.ItensVF.Length > 0) respostas.AddRange(Bloco(layout.Linhas - layout.Questoes, 2));
        int n = Bytes(1)[0];
        ValoresProva? valores = null;
        if (n > 0)
        {
            var tabela = Enumerable.Range(0, n).Select(_ => Curto()).ToArray();
            var abertas = Curto();
            var indices = n == 1 ? new int[layout.QuestoesNoGabarito] : Bloco(layout.QuestoesNoGabarito, n);
            valores = new ValoresProva(indices.Select(i => tabela[i]).ToArray(), abertas);
        }
        if (posicao != texto.Length) throw Corrompido();
        return new GabaritoDecodificado(id, layout, respostas, valores);

        static GabaritoInvalidoException Corrompido() => new("O gabarito decifrado contém valores inválidos.");

        byte[] Bytes(int quantos)
        {
            if (posicao + quantos > texto.Length) throw Corrompido();
            posicao += quantos;
            return texto[(posicao - quantos)..posicao];
        }

        double Curto()
        {
            var b = Bytes(2);
            return (b[0] * 256 + b[1]) / 100.0;
        }

        int[] Bloco(int quantos, int baseNumerica) =>
            Desempacotar(Bytes(TamRespostas(quantos, baseNumerica)), quantos, baseNumerica) ?? throw Corrompido();
    }

    static byte[] Sal(byte versao, string id) =>
        [.. versao == Versao5 ? "NotaCerta/NC5/"u8 : "NotaCerta/NC4/"u8, .. Convert.FromHexString(id)];

    static (byte[] Mac, byte[] Fluxo) Chaves(string senha, byte[] sal)
    {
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
