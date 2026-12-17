namespace NotaCerta.Core;

public static class GeradorVersoes
{
    /// <summary>
    /// Monta as versões da prova. As objetivas vêm primeiro (numeradas 1..k, na mesma ordem da
    /// grade de bolinhas), depois as de verdadeiro ou falso e por fim as abertas. Conforme as opções da
    /// prova, cada grupo é embaralhado, e também as alternativas e os itens de cada questão.
    /// O gabarito é cifrado com a senha.
    /// </summary>
    public static List<VersaoProva> Gerar(DadosProva dados, string senha, Random? aleatorio = null)
    {
        var erros = dados.Validar();
        if (erros.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, erros));
        if (string.IsNullOrEmpty(senha)) throw new ArgumentException("Informe a senha.", nameof(senha));

        aleatorio ??= Random.Shared;
        var nAlt = dados.NumAlternativas;
        var objetivas = dados.Objetivas.ToArray();
        var vf = dados.VerdadeiroFalso.ToArray();
        var abertas = dados.Abertas.ToArray();

        var ids = new HashSet<string>();
        var versoes = new List<VersaoProva>(dados.Versoes);

        for (int v = 0; v < dados.Versoes; v++)
        {
            string id;
            do id = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            while (!ids.Add(id));

            var questoes = new List<QuestaoEmbaralhada>(dados.Questoes.Count);

            foreach (var original in Ordem(objetivas))
            {
                var perm = Enumerable.Range(0, nAlt).ToArray();
                if (dados.EmbaralharAlternativas) aleatorio.Shuffle(perm);
                questoes.Add(new QuestaoEmbaralhada(
                    Numero: questoes.Count + 1,
                    Tipo: TipoQuestao.Objetiva,
                    Enunciado: original.Enunciado.Trim(),
                    Alternativas: perm.Select(p => original.Alternativas[p].Trim()).ToArray(),
                    Correta: Array.IndexOf(perm, original.Correta),
                    Imagem: original.Imagem,
                    LarguraImagem: original.LarguraImagem)
                {
                    ImagensAlternativas = original.TemImagemNasAlternativas ? perm.Select(p => original.ImagensAlternativas[p]).ToArray() : [],
                    TamanhoImagensAlternativas = original.TamanhoImagensAlternativas,
                    Valor = original.Valor,
                });
            }

            foreach (var original in Ordem(vf))
            {
                var itens = original.Itens.Select(i => i.Clonar()).ToArray();
                if (dados.EmbaralharAlternativas) aleatorio.Shuffle(itens);
                questoes.Add(new QuestaoEmbaralhada(
                    Numero: questoes.Count + 1,
                    Tipo: TipoQuestao.VerdadeiroFalso,
                    Enunciado: original.Enunciado.Trim(),
                    Alternativas: [],
                    Correta: -1,
                    Imagem: original.Imagem,
                    LarguraImagem: original.LarguraImagem) { Itens = itens, Valor = original.Valor });
            }

            foreach (var original in Ordem(abertas))
                questoes.Add(new QuestaoEmbaralhada(
                    Numero: questoes.Count + 1,
                    Tipo: TipoQuestao.Aberta,
                    Enunciado: original.Enunciado.Trim(),
                    Alternativas: [],
                    Correta: -1,
                    LinhasResposta: original.LinhasResposta,
                    Imagem: original.Imagem,
                    LarguraImagem: original.LarguraImagem) { Valor = original.Valor });

            var versao = new VersaoProva(id, questoes, null, null);
            if (objetivas.Length + vf.Length > 0)
            {
                // A ordem das questões de V ou F muda de uma versão para outra, e com ela o número de itens de cada uma.
                var layout = new InfoLayout(objetivas.Length, dados.AlternativasNoGabarito, dados.DigitosMatricula,
                    ItensVF: InfoLayout.MontarItensVF(questoes.Where(q => q.Tipo == TipoQuestao.VerdadeiroFalso).Select(q => q.Itens.Count)));
                var valores = dados.UsarValores
                    ? new ValoresProva(questoes.Where(q => q.Tipo != TipoQuestao.Aberta).Select(q => q.Valor).ToArray(), abertas.Sum(q => q.Valor))
                    : null;
                versao = versao with { Layout = layout, CodigoQr = GabaritoCrypto.Codificar(id, layout, versao.Gabarito, senha, valores) };
            }
            versoes.Add(versao);
        }

        return versoes;

        Questao[] Ordem(Questao[] origem) => dados.EmbaralharQuestoes ? Embaralhado(origem, aleatorio) : origem;
    }

    static Questao[] Embaralhado(Questao[] origem, Random aleatorio)
    {
        var copia = (Questao[])origem.Clone();
        aleatorio.Shuffle(copia);
        return copia;
    }
}
