namespace NotaCerta.Core;

/// <summary>Uma linha do gabarito corrigida: uma questão objetiva ou um item de verdadeiro ou falso.</summary>
public sealed record ItemCorrecao(int Numero, int Correta, int? Marcada, bool Anulada = false)
{
    /// <summary>Como a linha aparece na folha: "7" ou "12b".</summary>
    public string Rotulo { get; init; } = Numero.ToString();
    public bool VerdadeiroFalso { get; init; }

    /// <summary>Pontos que a linha vale (um item de V ou F vale a fração dele na questão).</summary>
    public double Valor { get; init; } = 1;

    public char LetraCorreta => Letra(Correta);
    public char? LetraMarcada => Marcada is int m ? Letra(m) : null;
    char Letra(int i) => VerdadeiroFalso ? (i == 0 ? 'V' : 'F') : Letras.De(i);

    public bool Acertou => !Anulada && Marcada == Correta;
    public bool EmBranco => !Anulada && Marcada is null;
}

/// <param name="UsaValores">A prova tem valor por questão; a nota é a soma dos pontos.</param>
/// <param name="ValorAbertas">Pontos das questões abertas, que o professor corrige e soma à mão.</param>
public sealed record ResultadoCorrecao(IReadOnlyList<ItemCorrecao> Itens, bool UsaValores = false, double ValorAbertas = 0)
{
    public int Total => Itens.Count;
    public int Acertos => Itens.Count(i => i.Acertou);
    public int EmBranco => Itens.Count(i => i.EmBranco);
    public int Anuladas => Itens.Count(i => i.Anulada);
    public double Pontos => Math.Round(Itens.Where(i => i.Acertou).Sum(i => i.Valor), 6);
    public double PontosPossiveis => Math.Round(Itens.Sum(i => i.Valor), 6);

    /// <summary>Nota proporcional de 0 a 10 (só das questões do gabarito).</summary>
    public double Nota10 => PontosPossiveis == 0 ? 0 : Pontos * 10.0 / PontosPossiveis;

    /// <summary>A nota da prova: os pontos somados, se ela tem valor por questão, ou de 0 a 10.</summary>
    public double Nota => UsaValores ? Pontos : Nota10;
    public double NotaMaxima => UsaValores ? PontosPossiveis : 10;
}

public static class Corretor
{
    /// <summary>
    /// Lê as marcações do aluno, uma por questão, em ordem: letras A–E, e "-", "." ou "_"
    /// para questão em branco. Espaços, vírgulas, ponto e vírgula e quebras de linha são ignorados.
    /// </summary>
    public static List<int?> LerRespostas(string texto)
    {
        var respostas = new List<int?>();
        foreach (var c in texto ?? "")
        {
            if (char.IsWhiteSpace(c) || c is ',' or ';') continue;
            if (c is '-' or '.' or '_') { respostas.Add(null); continue; }
            var indice = Letras.Indice(c)
                ?? throw new FormatException($"Caractere inválido nas respostas: \"{c}\". Use A–E, ou \"-\" para em branco.");
            respostas.Add(indice);
        }
        return respostas;
    }

    /// <summary>Corrige uma folha lida, com os itens de verdadeiro ou falso e o valor de cada questão.</summary>
    public static ResultadoCorrecao Corrigir(GabaritoDecodificado gabarito, LeituraFolha leitura) =>
        Corrigir(gabarito, leitura.Alternativas, leitura.Anuladas);

    public static ResultadoCorrecao Corrigir(GabaritoDecodificado gabarito, IReadOnlyList<int?> marcadas, IReadOnlyList<bool>? anuladas)
    {
        var info = gabarito.Layout;
        var itens = Corrigir(gabarito.Respostas, marcadas, anuladas).Itens.Select((item, linha) =>
        {
            var l = info.Linha(linha);
            return item with
            {
                Numero = l.Numero,
                Rotulo = l.Rotulo,
                VerdadeiroFalso = l.VerdadeiroFalso,
                Valor = (gabarito.Valores is { } v ? v.Questoes[l.Numero - 1] : 1) / l.ItensDaQuestao,
            };
        }).ToList();
        return new ResultadoCorrecao(itens, gabarito.Valores is not null, gabarito.Valores?.Abertas ?? 0);
    }

    /// <summary>Corrige respostas digitadas: A–E nas objetivas, V ou F nos itens de verdadeiro ou falso, "-" em branco.</summary>
    public static ResultadoCorrecao Corrigir(GabaritoDecodificado gabarito, string respostasAluno)
    {
        var info = gabarito.Layout;
        var marcadas = new List<int?>();
        foreach (var c in respostasAluno ?? "")
        {
            if (char.IsWhiteSpace(c) || c is ',' or ';') continue;
            if (marcadas.Count == info.Linhas)
                throw new FormatException($"Há mais respostas do que o gabarito, que tem {info.Linhas} linhas.");
            var linha = info.Linha(marcadas.Count);
            if (c is '-' or '.' or '_') { marcadas.Add(null); continue; }
            marcadas.Add(linha.VerdadeiroFalso
                ? char.ToUpperInvariant(c) switch
                {
                    'V' => 0,
                    'F' => 1,
                    _ => throw new FormatException($"No item {linha.Rotulo} use V ou F, ou \"-\" para em branco (está \"{c}\")."),
                }
                : Letras.Indice(c) ?? throw new FormatException($"Caractere inválido na questão {linha.Rotulo}: \"{c}\". Use A–E, ou \"-\" para em branco."));
        }
        return Corrigir(gabarito, marcadas, null);
    }

    public static ResultadoCorrecao Corrigir(IReadOnlyList<int> gabarito, string respostasAluno)
    {
        var marcadas = LerRespostas(respostasAluno);
        if (marcadas.Count > gabarito.Count)
            throw new FormatException($"Foram informadas {marcadas.Count} respostas, mas a prova tem {gabarito.Count} questões objetivas.");
        return Corrigir(gabarito, marcadas, null);
    }

    /// <summary>Compara o gabarito com as marcações; questões com mais de uma marca contam como anuladas.</summary>
    public static ResultadoCorrecao Corrigir(IReadOnlyList<int> gabarito, IReadOnlyList<int?> marcadas, IReadOnlyList<bool>? anuladas)
    {
        var itens = gabarito
            .Select((correta, i) => new ItemCorrecao(
                i + 1,
                correta,
                i < marcadas.Count ? marcadas[i] : null,
                anuladas is not null && i < anuladas.Count && anuladas[i]))
            .ToList();
        return new ResultadoCorrecao(itens);
    }
}
