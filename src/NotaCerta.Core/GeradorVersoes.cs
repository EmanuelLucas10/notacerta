namespace NotaCerta.Core;

public static class GeradorVersoes
{
    /// <summary>
    /// Monta as versões da prova. As objetivas vêm primeiro (numeradas 1..k, na mesma ordem da
    /// grade de bolinhas) e as abertas depois; cada grupo é embaralhado, assim como as
    /// alternativas de cada objetiva. O gabarito das objetivas é cifrado com a senha.
    /// </summary>
    public static List<VersaoProva> Gerar(DadosProva dados, string senha, Random? aleatorio = null)
    {
        var erros = dados.Validar();
        if (erros.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, erros));
        if (string.IsNullOrEmpty(senha)) throw new ArgumentException("Informe a senha.", nameof(senha));

        aleatorio ??= Random.Shared;
        var nAlt = dados.NumAlternativas;
        var objetivas = dados.Objetivas.ToArray();
        var abertas = dados.Abertas.ToArray();
        var layout = objetivas.Length > 0 ? new InfoLayout(objetivas.Length, nAlt, dados.DigitosMatricula) : null;

        var ids = new HashSet<string>();
        var versoes = new List<VersaoProva>(dados.Versoes);

        for (int v = 0; v < dados.Versoes; v++)
        {
            string id;
            do id = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            while (!ids.Add(id));

            var questoes = new List<QuestaoEmbaralhada>(dados.Questoes.Count);

            foreach (var original in Embaralhado(objetivas, aleatorio))
            {
                var perm = Enumerable.Range(0, nAlt).ToArray();
                aleatorio.Shuffle(perm);
                questoes.Add(new QuestaoEmbaralhada(
                    Numero: questoes.Count + 1,
                    Tipo: TipoQuestao.Objetiva,
                    Enunciado: original.Enunciado.Trim(),
                    Alternativas: perm.Select(p => original.Alternativas[p].Trim()).ToArray(),
                    Correta: Array.IndexOf(perm, original.Correta),
                    Imagem: original.Imagem,
                    LarguraImagem: original.LarguraImagem));
            }

            foreach (var original in Embaralhado(abertas, aleatorio))
                questoes.Add(new QuestaoEmbaralhada(
                    Numero: questoes.Count + 1,
                    Tipo: TipoQuestao.Aberta,
                    Enunciado: original.Enunciado.Trim(),
                    Alternativas: [],
                    Correta: -1,
                    LinhasResposta: original.LinhasResposta,
                    Imagem: original.Imagem,
                    LarguraImagem: original.LarguraImagem));

            string? codigo = null;
            if (layout is not null)
            {
                var gabarito = questoes.Where(q => q.Tipo == TipoQuestao.Objetiva).Select(q => q.Correta).ToArray();
                codigo = GabaritoCrypto.Codificar(id, layout, gabarito, senha);
            }
            versoes.Add(new VersaoProva(id, questoes, codigo, layout));
        }

        return versoes;
    }

    static Questao[] Embaralhado(Questao[] origem, Random aleatorio)
    {
        var copia = (Questao[])origem.Clone();
        aleatorio.Shuffle(copia);
        return copia;
    }
}
