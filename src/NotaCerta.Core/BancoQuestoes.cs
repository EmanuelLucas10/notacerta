using System.Globalization;
using System.Text;

namespace NotaCerta.Core;

/// <summary>Todas as questões guardadas pelo professor, organizadas por disciplina e conteúdo.</summary>
public sealed class BancoQuestoes
{
    public const string SemClassificacao = "(sem classificação)";

    public List<Questao> Questoes { get; set; } = [];

    public void Normalizar()
    {
        Questoes ??= [];
        Questoes.RemoveAll(q => q is null);
        foreach (var q in Questoes) q.Normalizar();
        // Ids repetidos (ex.: arquivo editado à mão) quebrariam a atualização: o segundo vira questão nova.
        var vistos = new HashSet<string>();
        foreach (var q in Questoes)
            if (!vistos.Add(q.Id)) { q.Id = Questao.NovoId(); vistos.Add(q.Id); }
    }

    public Questao? Buscar(string id) => Questoes.Find(q => q.Id == id);

    /// <summary>Guarda uma cópia da questão: atualiza a que tem o mesmo Id ou acrescenta.</summary>
    public void Gravar(Questao questao)
    {
        var copia = questao.Clonar();
        copia.AlteradaEm = DateTime.Now;
        var i = Questoes.FindIndex(q => q.Id == copia.Id);
        if (i >= 0) Questoes[i] = copia;
        else Questoes.Add(copia);
    }

    public bool Remover(string id) => Questoes.RemoveAll(q => q.Id == id) > 0;

    /// <summary>Disciplinas usadas, em ordem alfabética (sem a vazia).</summary>
    public List<string> Disciplinas() =>
        Questoes.Select(q => q.Disciplina).Where(d => d.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>Conteúdos de uma disciplina (ou de todas, se <paramref name="disciplina"/> for null).</summary>
    public List<string> Conteudos(string? disciplina) =>
        Questoes.Where(q => disciplina is null || Igual(q.Disciplina, disciplina))
            .Select(q => q.Conteudo).Where(c => c.Length > 0)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>
    /// Pesquisa em enunciado, alternativas, disciplina e conteúdo, sem diferenciar maiúsculas nem acentos.
    /// Todas as palavras precisam aparecer; trechos "entre aspas" valem como frase exata.
    /// Filtros null não restringem; string vazia significa “sem disciplina/conteúdo”.
    /// </summary>
    public List<Questao> Pesquisar(string? texto, string? disciplina = null, string? conteudo = null, TipoQuestao? tipo = null)
    {
        var termos = Termos(texto);
        return Questoes
            .Where(q => disciplina is null || Igual(q.Disciplina, disciplina))
            .Where(q => conteudo is null || Igual(q.Conteudo, conteudo))
            .Where(q => tipo is null || q.Tipo == tipo)
            .Where(q =>
            {
                if (termos.Count == 0) return true;
                var alvo = ChaveBusca(TextoRico.Simples(string.Join(" \u0001 ",
                    [q.Enunciado, q.Disciplina, q.Conteudo, .. q.Objetiva ? q.Alternativas : [], .. q.VerdadeiroFalso ? q.Itens.Select(i => i.Texto) : []])));
                return termos.All(alvo.Contains);
            })
            .OrderByDescending(q => q.AlteradaEm ?? DateTime.MinValue)
            .ToList();
    }

    static List<string> Termos(string? texto)
    {
        var termos = new List<string>();
        if (string.IsNullOrWhiteSpace(texto)) return termos;
        var partes = texto.Split('"');
        for (int i = 0; i < partes.Length; i++)
        {
            var chave = ChaveBusca(partes[i]).Trim();
            if (chave.Length == 0) continue;
            if (i % 2 == 1) termos.Add(chave); // entre aspas: frase inteira
            else termos.AddRange(chave.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }
        return termos;
    }

    static bool Igual(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Texto em minúsculas, sem acentos e com espaços simples, para comparar.</summary>
    public static string ChaveBusca(string texto)
    {
        var sb = new StringBuilder(texto.Length);
        var espaco = false;
        foreach (var ch in texto.Normalize(NormalizationForm.FormD))
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsWhiteSpace(ch))
            {
                if (!espaco) sb.Append(' ');
                espaco = true;
                continue;
            }
            espaco = false;
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }
}
