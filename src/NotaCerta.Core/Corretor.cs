namespace NotaCerta.Core;

public sealed record ItemCorrecao(int Numero, int Correta, int? Marcada, bool Anulada = false)
{
    public bool Acertou => !Anulada && Marcada == Correta;
    public bool EmBranco => !Anulada && Marcada is null;
}

public sealed record ResultadoCorrecao(IReadOnlyList<ItemCorrecao> Itens)
{
    public int Total => Itens.Count;
    public int Acertos => Itens.Count(i => i.Acertou);
    public int EmBranco => Itens.Count(i => i.EmBranco);
    public int Anuladas => Itens.Count(i => i.Anulada);
    public double Nota10 => Total == 0 ? 0 : Acertos * 10.0 / Total;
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
