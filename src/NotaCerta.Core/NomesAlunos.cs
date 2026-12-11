using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using NotaCerta.Core.Importacao;

namespace NotaCerta.Core;

/// <summary>Um aluno da lista da turma. A matrícula é opcional.</summary>
public sealed record Aluno(string Nome, string Matricula = "");

public enum OrigemNome
{
    /// <summary>Texto lido pelo OCR, só limpo e corrigido.</summary>
    Ocr,
    /// <summary>Nome da lista da turma mais parecido com o que o OCR leu.</summary>
    Lista,
    /// <summary>Nome da lista encontrado pela matrícula marcada nas bolinhas.</summary>
    Matricula,
}

/// <summary>Nome escolhido para a prova. <c>Seguro</c> = pode ir direto; senão vale conferir.</summary>
public sealed record NomeReconhecido(string Nome, OrigemNome Origem, bool Seguro, string TextoLido, double Confianca)
{
    public string Descricao => Origem switch
    {
        OrigemNome.Matricula => "nome pela matrícula",
        OrigemNome.Lista => Seguro ? "nome lido e conferido na lista" : "nome lido; confira (lista)",
        _ => Seguro ? "nome lido pelo OCR" : "nome lido pelo OCR; confira",
    };
}

/// <summary>
/// Limpeza e correção dos nomes lidos pelo OCR, e escolha do aluno na lista da turma.
/// </summary>
public static partial class NomesAlunos
{
    static readonly HashSet<string> Particulas = ["de", "da", "do", "das", "dos", "e", "di", "du", "del", "van", "von"];

    // ---------- Dicionário de nomes comuns ----------

    static readonly Lazy<(Dictionary<string, string> Exatos, string[] Chaves)> Dicionario = new(() =>
    {
        using var s = typeof(NomesAlunos).Assembly.GetManifestResourceStream("NotaCerta.nomes_comuns.txt")!;
        using var r = new StreamReader(s, Encoding.UTF8);
        var exatos = new Dictionary<string, string>();
        string? linha;
        while ((linha = r.ReadLine()) is not null)
        {
            if (linha.StartsWith('#')) continue;
            foreach (var palavra in linha.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var chave = Chave(palavra);
                // Se a mesma chave aparece com e sem acento (Barbara/Bárbara), fica a acentuada.
                if (!exatos.TryGetValue(chave, out var atual) || Chave(atual) == atual.ToLowerInvariant())
                    exatos[chave] = palavra;
            }
        }
        return (exatos, exatos.Keys.ToArray());
    });

    /// <summary>Minúsculas, sem acento: a forma usada para comparar.</summary>
    public static string Chave(string s)
    {
        var d = s.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var c in d)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public static int Distancia(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var linha = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) linha[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int diag = linha[0];
            linha[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                var tmp = linha[j];
                linha[j] = Math.Min(Math.Min(linha[j] + 1, linha[j - 1] + 1), diag + (a[i - 1] == b[j - 1] ? 0 : 1));
                diag = tmp;
            }
        }
        return linha[b.Length];
    }

    static double Semelhanca(string a, string b) =>
        a.Length + b.Length == 0 ? 1 : 1 - Distancia(a, b) / (double)Math.Max(a.Length, b.Length);

    // ---------- Limpeza do texto lido ----------

    [GeneratedRegex(@"[^\p{L}\s'\-]")]
    private static partial Regex ForaDeNome();

    [GeneratedRegex(@"^\s*nome\s*[:\.\-]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex RotuloNome();

    /// <summary>Tira o que não é letra (pontos, números, rótulo "Nome:") e espaços sobrando.</summary>
    public static string Limpar(string texto)
    {
        texto = RotuloNome().Replace(texto, "");
        var brutas = texto.Split((char[])[' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).ToList();
        // Nas pontas, pedacinhos de 1 ou 2 letras sem ponto (não "S.") são sobras de risco ou da linha.
        bool Sobra(string p)
        {
            var letras = new string(p.Where(char.IsLetter).ToArray());
            return letras.Length <= 2 && !p.EndsWith('.') && !Particulas.Contains(letras.ToLowerInvariant());
        }
        while (brutas.Count > 1 && Sobra(brutas[^1])) brutas.RemoveAt(brutas.Count - 1);
        while (brutas.Count > 1 && Sobra(brutas[0])) brutas.RemoveAt(0);

        var palavras = brutas
            .Select(p => ForaDeNome().Replace(p, " ").Trim().Trim('\'', '-'))
            .SelectMany(p => p.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            // letra solta que não é partícula costuma ser sujeira (um risco lido como "l" ou "i")
            .Where(p => p.Length > 1 || Particulas.Contains(p.ToLowerInvariant()) || char.IsUpper(p[0]))
            .ToList();
        return string.Join(' ', palavras);
    }

    /// <summary>"MARIA DA SILVA" / "maria da silva" → "Maria da Silva".</summary>
    public static string Capitalizar(string nome)
    {
        var palavras = nome.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < palavras.Length; i++)
        {
            var p = palavras[i].ToLowerInvariant();
            palavras[i] = i > 0 && Particulas.Contains(p)
                ? p
                : string.Join('-', p.Split('-').Select(s => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..]));
        }
        return string.Join(' ', palavras);
    }

    /// <summary>
    /// Corrige cada palavra pelo dicionário de nomes comuns: devolve os acentos ("Joao" → "João") e
    /// conserta uma letra trocada pelo OCR ("Henrigue" → "Henrique") quando só um nome da lista serve.
    /// Palavras desconhecidas ficam como foram lidas.
    /// </summary>
    public static (string Texto, int Conhecidas, int Total) Corrigir(string nome)
    {
        var palavras = nome.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(CorrigirPalavra).ToList();
        var nomes = palavras.Where(p => !p.Particula).ToList();
        return (Capitalizar(string.Join(' ', palavras.Select(p => p.Forma))), nomes.Count(p => p.Conhecida), nomes.Count);
    }

    /// <summary>Uma palavra: a forma corrigida, se está no dicionário (exata ou a uma letra) e se é partícula.</summary>
    public static (string Forma, bool Conhecida, bool Particula) CorrigirPalavra(string palavra)
    {
        var (exatos, chaves) = Dicionario.Value;
        var chave = Chave(palavra);
        if (Particulas.Contains(chave)) return (chave, true, true);
        if (exatos.TryGetValue(chave, out var certo)) return (certo, true, false);
        if (chave.Length < 4) return (palavra, false, false);
        // Uma letra de diferença, e só se houver um único candidato.
        string? unico = null;
        foreach (var k in chaves)
        {
            if (Math.Abs(k.Length - chave.Length) > 1 || Distancia(k, chave) != 1) continue;
            if (unico is not null) return (palavra, false, false);
            unico = k;
        }
        return unico is null ? (palavra, false, false) : (exatos[unico], true, false);
    }

    /// <summary>
    /// Junta as leituras das versões da imagem palavra a palavra: em cada posição, fica a palavra
    /// que existe no dicionário de nomes; empatando, a mais votada; depois, a de maior confiança.
    /// Assim um erro numa versão é coberto pelas outras ("MEID" numa, "MELO" na outra).
    /// </summary>
    static (string Texto, bool TodasConhecidas, double Confianca) Combinar(IReadOnlyList<(string Limpo, double Confianca)> leituras)
    {
        var corrigidas = leituras
            .Select(l => (Palavras: l.Limpo.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(CorrigirPalavra).ToList(), l.Confianca))
            .Where(l => l.Palavras.Count > 0)
            .ToList();
        // Só dá para comparar posição a posição leituras com o mesmo número de palavras.
        var grupo = corrigidas.GroupBy(l => l.Palavras.Count)
            .OrderByDescending(g => g.Sum(x => x.Confianca))
            .First().ToList();
        var final = new List<(string Forma, bool Conhecida, bool Particula)>();
        for (int i = 0; i < grupo[0].Palavras.Count; i++)
        {
            var escolha = grupo
                .Select(x => (Palavra: x.Palavras[i], x.Confianca))
                .GroupBy(x => Chave(x.Palavra.Forma))
                .OrderByDescending(g => g.Any(x => x.Palavra.Conhecida))
                .ThenByDescending(g => g.Count())
                .ThenByDescending(g => g.Sum(x => x.Confianca))
                .First();
            final.Add(escolha.OrderByDescending(x => x.Palavra.Conhecida).ThenByDescending(x => x.Confianca).First().Palavra);
        }
        var texto = Capitalizar(string.Join(' ', final.Select(p => p.Forma)));
        var conhecidas = final.Where(p => !p.Particula).All(p => p.Conhecida) && final.Any(p => !p.Particula);
        return (texto, conhecidas, grupo.Average(x => x.Confianca));
    }

    // ---------- Lista da turma ----------

    [GeneratedRegex(@"^\s*(\d+)\s*[\.\)\-–:]\s*(.+)$")]
    private static partial Regex Numerado();

    [GeneratedRegex(@"^\s*(\d{3,})\s+(\D.*)$")]
    private static partial Regex MatriculaAntes();

    [GeneratedRegex(@"^(.*\D)\s+(\d{3,})\s*$")]
    private static partial Regex MatriculaDepois();

    /// <summary>
    /// Lê a lista colada ou importada: um aluno por linha. Aceita "Nome", "Matrícula; Nome",
    /// "Nome; Matrícula" (separado por ; , ou tab), "123456 Nome" e listas numeradas ("1. Nome").
    /// </summary>
    public static List<Aluno> LerLista(string texto)
    {
        var alunos = new List<Aluno>();
        var vistos = new HashSet<string>();
        foreach (var bruta in texto.Split('\n'))
        {
            var linha = bruta.Trim().Trim('﻿');
            if (linha.Length == 0) continue;
            string nome = "", matricula = "";
            var campos = linha.Split((char[])[';', '\t', ','], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (campos.Length > 1)
            {
                foreach (var c in campos)
                {
                    var limpo = c.Trim('"');
                    if (limpo.All(char.IsDigit) && matricula.Length == 0) matricula = limpo;
                    else if (limpo.Any(char.IsLetter) && nome.Length == 0) nome = limpo;
                }
            }
            else if (MatriculaAntes().Match(linha) is { Success: true } a) (matricula, nome) = (a.Groups[1].Value, a.Groups[2].Value);
            else if (MatriculaDepois().Match(linha) is { Success: true } d) (nome, matricula) = (d.Groups[1].Value, d.Groups[2].Value);
            else if (Numerado().Match(linha) is { Success: true } n) nome = n.Groups[2].Value;
            else nome = linha;

            nome = string.Join(' ', nome.Trim('"').Split(' ', StringSplitOptions.RemoveEmptyEntries));
            var chave = Chave(nome);
            if (nome.Length < 2 || !nome.Any(char.IsLetter)) continue;
            if (chave is "nome" or "aluno" or "aluna" or "nome do aluno" or "estudante") continue;   // cabeçalho
            if (!vistos.Add(chave + "|" + matricula)) continue;
            alunos.Add(new Aluno(nome, matricula));
        }
        return alunos;
    }

    static string SoDigitos(string s) => new string(s.Where(char.IsDigit).ToArray()).TrimStart('0');

    /// <summary>Aluno da lista com a matrícula lida nas bolinhas (zeros à esquerda não importam).</summary>
    public static Aluno? PorMatricula(string? matricula, IReadOnlyList<Aluno> lista)
    {
        if (string.IsNullOrEmpty(matricula) || matricula.Contains('?')) return null;
        var m = SoDigitos(matricula);
        if (m.Length == 0) return null;
        var achados = lista.Where(a => a.Matricula.Length > 0 && SoDigitos(a.Matricula) == m).ToList();
        return achados.Count == 1 ? achados[0] : null;
    }

    static string[] Tokens(string nome) =>
        Chave(nome).Split((char[])[' ', '-', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !Particulas.Contains(t)).ToArray();

    /// <summary>
    /// Quanto o texto lido se parece com um nome da lista (0 a 1). Compara o nome inteiro e também
    /// palavra a palavra, porque o aluno pode escrever só parte do nome ("Maria Santos" para
    /// "Maria Eduarda Santos") ou abreviar.
    /// </summary>
    public static double Pontuar(string lido, string daLista)
    {
        var a = Tokens(lido);
        var b = Tokens(daLista);
        if (a.Length == 0 || b.Length == 0) return 0;

        var inteiro = Semelhanca(string.Join(' ', a), string.Join(' ', b));

        // Cada palavra lida casa com uma palavra da lista, na mesma ordem.
        double soma = 0, peso = 0;
        int j = 0;
        foreach (var t in a)
        {
            double melhor = 0;
            int melhorJ = -1;
            for (int k = j; k < b.Length; k++)
            {
                var s = Semelhanca(t, b[k]);
                // abreviação: "M." ou "Ma" no lugar de "Maria"
                if (t.Length <= 2 && b[k].StartsWith(t, StringComparison.Ordinal)) s = Math.Max(s, 0.8);
                if (s > melhor) { melhor = s; melhorJ = k; }
            }
            if (melhorJ >= 0 && melhor >= 0.5) j = melhorJ + 1;
            soma += melhor * t.Length;
            peso += t.Length;
        }
        var palavras = soma / peso;
        var primeiro = Semelhanca(a[0], b[0]);
        // Poucas palavras lidas valem um pouco menos (há mais chance de outro aluno servir também).
        var cobertura = Math.Min(1.0, a.Length / (double)Math.Min(b.Length, 3));
        var porPalavras = (0.7 * palavras + 0.3 * primeiro) * (0.9 + 0.1 * cobertura);
        return Math.Max(inteiro, porPalavras);
    }

    /// <summary>Melhor aluno da lista para o texto lido, com a pontuação dele e a do segundo colocado.</summary>
    public static (Aluno Aluno, double Pontos, double Segundo)? Casar(string lido, IReadOnlyList<Aluno> lista)
    {
        if (lista.Count == 0 || Tokens(lido).Length == 0) return null;
        var notas = lista.Select(a => (Aluno: a, Pontos: Pontuar(lido, a.Nome))).OrderByDescending(x => x.Pontos).ToList();
        // O segundo colocado só conta se for outro nome (a mesma pessoa repetida na lista não é dúvida).
        var segundo = notas.Skip(1).FirstOrDefault(x => Chave(x.Aluno.Nome) != Chave(notas[0].Aluno.Nome)).Pontos;
        return (notas[0].Aluno, notas[0].Pontos, segundo);
    }

    // ---------- Decisão final ----------

    public const double PontosSeguro = 0.78;
    public const double MargemSegura = 0.1;
    public const double PontosSugestao = 0.55;

    /// <summary>
    /// Escolhe o nome da prova: primeiro pela matrícula (se houver lista com matrículas), depois pelo
    /// nome da lista mais parecido com alguma das leituras do OCR, e por fim o próprio texto lido,
    /// limpo e corrigido. Devolve null se não houver nada escrito.
    /// </summary>
    public static NomeReconhecido? Escolher(IReadOnlyList<LeituraOcrNome>? leituras, string? matricula, IReadOnlyList<Aluno>? lista)
    {
        lista ??= [];
        if (PorMatricula(matricula, lista) is { } porMatricula)
            return new NomeReconhecido(porMatricula.Nome, OrigemNome.Matricula, true, "", 1);

        var candidatas = (leituras ?? [])
            .Select(l => (Leitura: l, Limpo: Limpar(l.Texto)))
            .Where(x => x.Limpo.Any(char.IsLetter))
            .ToList();
        if (candidatas.Count == 0) return null;

        // As leituras combinadas palavra a palavra e corrigidas pelo dicionário.
        var (texto, todasConhecidas, confianca) = Combinar(candidatas.Select(c => (c.Limpo, c.Leitura.Confianca)).ToList());
        var lido = candidatas.OrderByDescending(c => c.Leitura.Confianca).First().Leitura.Texto;

        if (lista.Count > 0)
        {
            (Aluno Aluno, double Pontos, double Segundo)? melhor = null;
            foreach (var t in candidatas.Select(c => c.Limpo).Prepend(texto))
                if (Casar(t, lista) is { } c && (melhor is null || c.Pontos > melhor.Value.Pontos))
                    melhor = c;
            if (melhor is { } m && m.Pontos >= PontosSugestao)
            {
                var seguro = m.Pontos >= PontosSeguro && m.Pontos - m.Segundo >= MargemSegura;
                return new NomeReconhecido(m.Aluno.Nome, OrigemNome.Lista, seguro, lido, m.Pontos);
            }
        }

        // Sem lista (ou nada parecido nela): o texto combinado.
        // "Seguro" só quando todas as palavras são nomes conhecidos e o OCR estava confiante.
        return new NomeReconhecido(texto, OrigemNome.Ocr, todasConhecidas && confianca >= 0.85, lido, confianca);
    }

    /// <summary>
    /// Há algo escrito na linha do nome? Conta a tinta no recorte, ignorando a linha impressa
    /// (as linhas de pixels quase todas escuras).
    /// </summary>
    public static bool TemEscrita(ImagemCinza recorte)
    {
        int w = recorte.Largura, h = recorte.Altura;
        var hist = new int[256];
        foreach (var p in recorte.Pixels) hist[p]++;
        // nível do papel: percentil 80
        int acumulado = 0, papel = 255;
        for (int v = 0; v < 256; v++) { acumulado += hist[v]; if (acumulado >= 0.8 * recorte.Pixels.Length) { papel = v; break; } }
        var limiar = papel * 0.6;
        long tinta = 0;
        for (int y = 0; y < h; y++)
        {
            int escuros = 0;
            for (int x = 0; x < w; x++) if (recorte[x, y] < limiar) escuros++;
            if (escuros > 0.45 * w) continue;      // linha impressa
            tinta += escuros;
        }
        return tinta > 0.002 * w * h;
    }
}
