namespace NotaCerta.Core;

/// <summary>Um grupo do banco: as questões de uma disciplina e um conteúdo ("" = sem).</summary>
public sealed record GrupoBanco(string Disciplina, string Conteudo, int Disponiveis);

/// <summary>Quantas questões sortear de um grupo.</summary>
public sealed record PedidoMontagem(string Disciplina, string Conteudo, int Quantidade);

/// <summary>
/// Monta uma prova personalizada sorteando questões do banco: o professor diz quantas quer de cada
/// disciplina/conteúdo, e o montador escolhe ao acaso, sem repetir questões.
/// </summary>
public static class MontadorProva
{
    /// <summary>Grupos (disciplina, conteúdo) com quantas questões do tipo pedido cada um tem.</summary>
    public static List<GrupoBanco> Grupos(BancoQuestoes banco, TipoQuestao? tipo = null) =>
        banco.Questoes
            .Where(q => tipo is null || q.Tipo == tipo)
            .GroupBy(q => (D: q.Disciplina.Trim(), C: q.Conteudo.Trim()), Comparador.Instancia)
            .Select(g => new GrupoBanco(g.Key.D, g.Key.C, g.Count()))
            .OrderBy(g => g.Disciplina.Length == 0) // sem classificação por último
            .ThenBy(g => g.Disciplina, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Conteudo.Length == 0)
            .ThenBy(g => g.Conteudo, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

    /// <summary>
    /// Sorteia as questões pedidas. Ficam agrupadas na ordem dos pedidos (as versões da prova já
    /// embaralham a ordem depois); <paramref name="excluir"/> são Ids que não podem sair (ex.: já na prova).
    /// Se um grupo tiver menos questões que o pedido, vêm todas as que houver.
    /// </summary>
    public static List<Questao> Sortear(BancoQuestoes banco, IEnumerable<PedidoMontagem> pedidos,
        TipoQuestao? tipo = null, IReadOnlySet<string>? excluir = null, Random? aleatorio = null)
    {
        aleatorio ??= Random.Shared;
        var usadas = new HashSet<string>(excluir ?? new HashSet<string>());
        var resultado = new List<Questao>();
        foreach (var p in pedidos)
        {
            if (p.Quantidade <= 0) continue;
            var candidatas = banco.Questoes
                .Where(q => tipo is null || q.Tipo == tipo)
                .Where(q => Igual(q.Disciplina, p.Disciplina) && Igual(q.Conteudo, p.Conteudo))
                .Where(q => !usadas.Contains(q.Id))
                .ToArray();
            aleatorio.Shuffle(candidatas);
            foreach (var q in candidatas.Take(p.Quantidade))
            {
                usadas.Add(q.Id);
                resultado.Add(q);
            }
        }
        return resultado;
    }

    static bool Igual(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.CurrentCultureIgnoreCase);

    sealed class Comparador : IEqualityComparer<(string D, string C)>
    {
        public static readonly Comparador Instancia = new();
        public bool Equals((string D, string C) x, (string D, string C) y) => Igual(x.D, y.D) && Igual(x.C, y.C);
        public int GetHashCode((string D, string C) o) =>
            HashCode.Combine(o.D.ToUpperInvariant(), o.C.ToUpperInvariant());
    }
}
