using System.Text;
using System.Text.RegularExpressions;

namespace NotaCerta.Core.Importacao;

/// <summary>Questão encontrada no texto importado, com o número que tinha no original e avisos para revisão.</summary>
public sealed record QuestaoDetectada(int NumeroOriginal, Questao Questao, IReadOnlyList<string> Avisos);

/// <summary>
/// Separa um texto de prova (digitado, extraído de arquivo ou vindo do OCR) em questões.
///
/// Reconhece "1.", "1)", "1 -", "Questão 1", alternativas "a)", "(a)", "A.", "A -" (também na mesma
/// linha), linhas que continuam o enunciado ou a alternativa anterior, palavras hifenizadas na quebra,
/// marcações de resposta como "(X)", "*", "✓", "(correta)", linhas "Resposta: C" e um bloco final
/// "Gabarito: 1-A 2-C …". Questões sem alternativas viram questões abertas.
/// </summary>
public static partial class AnalisadorQuestoes
{
    sealed class Rascunho
    {
        public int Numero;
        public readonly StringBuilder Enunciado = new();
        public readonly List<StringBuilder> Alternativas = [];
        public int Correta = -1;
        public bool CorretaRepetida;
    }

    public static List<QuestaoDetectada> Analisar(string texto, int numAlternativasProva = 5)
    {
        var rascunhos = new List<Rascunho>();
        Rascunho? atual = null;
        var modoGabarito = false;
        var gabaritoFinal = new Dictionary<int, int>();

        foreach (var linhaBruta in Linhas(texto))
        {
            var linha = linhaBruta;

            // Bloco de gabarito no fim do documento: "Gabarito: 1-A 2-C 3) B …".
            // Só depois da primeira questão: antes dela, "GABARITO" é o título da folha de respostas.
            if (!modoGabarito && atual is not null && CabecalhoGabarito().IsMatch(linha))
            {
                if (RespostaAvulsa().Match(linha) is { Success: true } r1)
                {
                    MarcarCorreta(atual, Letras.Indice(r1.Groups[1].Value[0])!.Value);
                    continue;
                }
                modoGabarito = true;
            }
            if (modoGabarito)
            {
                // Uma questão de verdade (com texto) depois do bloco encerra o modo gabarito.
                var pareceQuestao = InicioQuestao(linha, null, out _, out var restoQ) && restoQ.Length >= 12
                                    && ParesGabarito().Replace(linha, "").Trim().Length >= 8;
                if (!pareceQuestao)
                {
                    foreach (Match m in ParesGabarito().Matches(linha))
                        gabaritoFinal[int.Parse(m.Groups[1].Value)] = Letras.Indice(m.Groups[2].Value[0])!.Value;
                    continue;
                }
                modoGabarito = false;
            }

            // "Resposta: C" logo depois de uma questão.
            if (atual is not null && RespostaAvulsa().Match(linha) is { Success: true } r)
            {
                MarcarCorreta(atual, Letras.Indice(r.Groups[1].Value[0])!.Value);
                continue;
            }

            if (InicioQuestao(linha, atual, out var numero, out var resto))
            {
                atual = new Rascunho { Numero = numero };
                rascunhos.Add(atual);
                foreach (var parte in QuebrarAlternativasNaLinha(resto, 0))
                    Acrescentar(atual, parte, inicioDeQuestao: parte == resto);
                continue;
            }

            if (atual is null) continue; // cabeçalho antes da primeira questão

            foreach (var parte in QuebrarAlternativasNaLinha(linha, atual.Alternativas.Count))
                Acrescentar(atual, parte, inicioDeQuestao: false);
        }

        foreach (var (numero, correta) in gabaritoFinal)
            foreach (var q in rascunhos.Where(q => q.Numero == numero))
                q.Correta = correta;

        return rascunhos.Select(r => Finalizar(r, numAlternativasProva)).ToList();
    }

    /// <summary>Linhas limpas: sem marcação markdown, tabelas, rodapés de página e linhas vazias.</summary>
    static IEnumerable<string> Linhas(string texto)
    {
        foreach (var bruta in (texto ?? "").Replace("\r", "").Split('\n'))
        {
            var l = bruta.Replace(' ', ' ').Replace('|', ' ').Replace("**", "").Replace("__", "").Replace("`", "");
            l = MarcadorMarkdown().Replace(l, "");
            l = Espacos().Replace(l, " ").Trim();
            if (l.Length == 0 || Rodape().IsMatch(l)) continue;
            yield return l;
        }
    }

    static bool InicioQuestao(string linha, Rascunho? atual, out int numero, out string resto)
    {
        numero = 0;
        resto = "";
        var m = QuestaoPorPalavra().Match(linha);
        if (m.Success)
        {
            numero = int.Parse(m.Groups[1].Value);
            resto = m.Groups[2].Value.Trim();
            return true;
        }
        m = QuestaoPorNumero().Match(linha);
        if (!m.Success) return false;
        numero = int.Parse(m.Groups[1].Value);
        resto = m.Groups[2].Value.Trim();
        // Um número solto no meio do texto ("2. Em seguida…") só abre questão se seguir a sequência.
        return atual is null || numero == atual.Numero + 1;
    }

    /// <summary>
    /// Separa alternativas escritas na mesma linha: "A) x B) y", "a) x  b) y  c) z", "(A) x (B) y",
    /// "A. x B. y", "A - x B - y", "A)x B)y". Só separa se as letras seguirem em ordem a partir da
    /// próxima alternativa esperada, o que evita cortar frases como "vitamina A. Depois…".
    /// </summary>
    static IEnumerable<string> QuebrarAlternativasNaLinha(string linha, int proxima)
    {
        var marcas = AlternativaEmLinha().Matches(linha);
        if (marcas.Count == 0) return [linha];
        var letras = marcas.Select(m => char.ToLowerInvariant(m.Groups[1].Value[0])).ToArray();
        if (letras[0] - 'a' != proxima) return [linha];
        for (int i = 1; i < letras.Length; i++)
            if (letras[i] != letras[i - 1] + 1) return [linha];
        // Uma marca só, no meio da linha, é mais provável que seja parte do texto.
        if (marcas.Count == 1 && marcas[0].Index > 0) return [linha];
        // "A." / "A -" são ambíguos ("vitamina A. Depois…"): no meio da linha, só valem depois do fim de
        // uma frase ("Qual é o símbolo? A. Ag B. Au"). "A)" e "(A)" não têm essa ambiguidade.
        var fraca = marcas.Any(m => !m.Value.Contains(')') && !m.Value.Contains(']'));
        if (fraca && marcas[0].Index > 0 && linha[..marcas[0].Index].TrimEnd() is var antesDaPrimeira
            && antesDaPrimeira.Length > 0 && !".?:!".Contains(antesDaPrimeira[^1]))
            return [linha];

        var partes = new List<string>();
        var antes = linha[..marcas[0].Index].Trim();
        if (antes.Length > 0) partes.Add(antes);
        for (int i = 0; i < marcas.Count; i++)
        {
            var ini = marcas[i].Index;
            var fim = i + 1 < marcas.Count ? marcas[i + 1].Index : linha.Length;
            partes.Add(linha[ini..fim].Trim());
        }
        return partes;
    }

    static void Acrescentar(Rascunho q, string linha, bool inicioDeQuestao)
    {
        if (linha.Length == 0) return;

        // "(X) b) texto" ou "* b) texto": marca antes da letra.
        var marcadaAntes = false;
        var mm = MarcaNoInicio().Match(linha);
        if (mm.Success && Alternativa().IsMatch(linha[mm.Length..]))
        {
            marcadaAntes = true;
            linha = linha[mm.Length..];
        }

        var m = Alternativa().Match(linha);
        if (!inicioDeQuestao && m.Success && Letras.Indice(m.Groups[1].Value[0]) == q.Alternativas.Count)
        {
            var textoAlt = m.Groups[2].Value.Trim();
            var marcada = marcadaAntes;
            var marca = MarcaCorreta().Match(textoAlt);
            if (marca.Success)
            {
                marcada = true;
                textoAlt = MarcaCorreta().Replace(textoAlt, " ").Trim();
            }
            q.Alternativas.Add(new StringBuilder(textoAlt));
            if (marcada) MarcarCorreta(q, q.Alternativas.Count - 1);
            return;
        }

        var destino = q.Alternativas.Count > 0 ? q.Alternativas[^1] : q.Enunciado;
        Juntar(destino, linha);
    }

    /// <summary>Junta linhas quebradas pelo layout; desfaz hifenização ("explica-" + "ção").</summary>
    static void Juntar(StringBuilder destino, string linha)
    {
        if (destino.Length == 0) { destino.Append(linha); return; }
        if (destino[^1] == '-' && destino.Length > 1 && char.IsLetter(destino[^2]) && char.IsLower(linha[0]))
        {
            destino.Length--;
            destino.Append(linha);
            return;
        }
        destino.Append(' ').Append(linha);
    }

    static void MarcarCorreta(Rascunho q, int indice)
    {
        if (q.Correta >= 0 && q.Correta != indice) q.CorretaRepetida = true;
        q.Correta = indice;
    }

    static QuestaoDetectada Finalizar(Rascunho r, int numAlternativasProva)
    {
        var avisos = new List<string>();
        var enunciado = r.Enunciado.ToString().Trim();
        var alts = r.Alternativas.Select(a => a.ToString().Trim()).ToList();

        if (alts.Count == 1)
        {
            // Uma "alternativa" sozinha quase sempre é parte do enunciado lida errado.
            enunciado = (enunciado + " a) " + alts[0]).Trim();
            alts.Clear();
            avisos.Add("tinha só uma alternativa; foi tratada como questão aberta");
        }

        var questao = new Questao { Enunciado = enunciado };
        if (alts.Count == 0)
        {
            questao.Tipo = TipoQuestao.Aberta;
        }
        else
        {
            if (alts.Count > Questao.MaxAlternativas)
            {
                avisos.Add($"tinha {alts.Count} alternativas; só as 5 primeiras foram mantidas");
                alts = alts.Take(Questao.MaxAlternativas).ToList();
            }
            for (int i = 0; i < alts.Count; i++) questao.Alternativas[i] = alts[i];
            questao.Correta = r.Correta < alts.Count ? r.Correta : -1;

            if (alts.Count != numAlternativasProva)
                avisos.Add($"tem {alts.Count} alternativas, e a prova está configurada para {numAlternativasProva}");
            if (questao.Correta < 0) avisos.Add("resposta correta não identificada; marque no editor");
            if (r.CorretaRepetida) avisos.Add("mais de uma alternativa marcada como correta; confira");
            if (alts.Any(a => a.Length == 0)) avisos.Add("há alternativa sem texto");
        }
        if (enunciado.Length == 0) avisos.Add("enunciado vazio");
        return new QuestaoDetectada(r.Numero, questao, avisos);
    }

    [GeneratedRegex(@"^(?:quest[aã]o|questao|q)\s*(\d{1,3})\s*[\.\):\-–—º°]?\s*(.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex QuestaoPorPalavra();

    [GeneratedRegex(@"^(\d{1,3})\s*[\.\)\-–—]\s*(.*\S.*)$")]
    private static partial Regex QuestaoPorNumero();

    [GeneratedRegex(@"^[\(\[]?([a-eA-E])\s*[\)\]\.\-–:]\s*(.*)$")]
    private static partial Regex Alternativa();

    // Letra seguida de ")" ou "]" (texto pode vir colado), ou de ".", "-", "–", ":" com espaço depois.
    [GeneratedRegex(@"(?:(?<=\s)|^)[\(\[]?([a-eA-E])\s?(?:[\)\]]\s*|[\.\-–:]\s+)")]
    private static partial Regex AlternativaEmLinha();

    [GeneratedRegex(@"^\s*(?:\(\s*[xX]\s*\)|\[\s*[xX]\s*\]|[✓✔✗☒■*])\s*")]
    private static partial Regex MarcaNoInicio();

    [GeneratedRegex(@"(?:^\s*(?:\(\s*[xX]\s*\)|\[\s*[xX]\s*\]|[✓✔*])\s*)|(?:\s*(?:\(\s*[xX]\s*\)|\[\s*[xX]\s*\]|[✓✔*]|\((?:correta|certa|resposta|gabarito)\))\s*$)", RegexOptions.IgnoreCase)]
    private static partial Regex MarcaCorreta();

    [GeneratedRegex(@"^(?:resposta|resp\.|gabarito|alternativa correta|correta)\s*[:\-–]?\s*\(?([a-eA-E])\)?\s*\.?$", RegexOptions.IgnoreCase)]
    private static partial Regex RespostaAvulsa();

    [GeneratedRegex(@"^(?:gabarito|respostas|chave de respostas|gabarito oficial)\b", RegexOptions.IgnoreCase)]
    private static partial Regex CabecalhoGabarito();

    [GeneratedRegex(@"(\d{1,3})\s*[\)\.\-–:=]?\s*\(?([A-Ea-e])\b\)?")]
    private static partial Regex ParesGabarito();

    [GeneratedRegex(@"^(?:#{1,6}\s+|>\s*|[-•●▪]\s+)")]
    private static partial Regex MarcadorMarkdown();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacos();

    [GeneratedRegex(@"^(?:.*\bp[aáé]gina\s*\d+(?:\s*(?:de|/)\s*\d+)?|\d{1,3}|\d+\s*/\s*\d+)$", RegexOptions.IgnoreCase)]
    private static partial Regex Rodape();
}
