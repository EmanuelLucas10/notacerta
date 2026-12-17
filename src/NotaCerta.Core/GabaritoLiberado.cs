using System.Buffers.Text;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NotaCerta.Core;

/// <summary>Uma geração de provas: os códigos dos QR de cada versão, cifrados com a senha do professor.</summary>
public sealed class ProvaGerada
{
    public string Titulo { get; set; } = "";
    public DateTime Quando { get; set; }
    public List<string> Codigos { get; set; } = [];
}

/// <summary>
/// Gabarito aberto pelo professor para os alunos conferirem. Não há servidor: as respostas vão dentro do
/// próprio link (depois do <c>#</c>, parte que o navegador nunca envia) ou dentro do arquivo HTML, e a
/// página (<c>Recursos/gabarito.html</c>) mostra a versão cujo código o aluno digitar.
/// </summary>
public sealed record GabaritoLiberado(string Titulo, IReadOnlyList<GabaritoDecodificado> Versoes)
{
    /// <summary>Página do site de correção que abre o link.</summary>
    public const string PaginaPublica = "https://notacerta10.netlify.app/gabarito.html";

    /// <summary>Texto que existe na página certa; o site responde com a tela de correção a endereços que não conhece.</summary>
    public const string MarcaDaPagina = "notacerta-gabarito";

    /// <summary>Abre todas as versões com a senha. Lança <see cref="GabaritoInvalidoException"/> se ela não servir.</summary>
    public static GabaritoLiberado Abrir(ProvaGerada prova, string senha)
    {
        if (prova.Codigos.Count == 0) throw new GabaritoInvalidoException("Esta prova não tem gabarito guardado.");
        // A primeira sozinha: com a senha errada, não faz o trabalho das outras.
        var primeira = GabaritoCrypto.Decodificar(prova.Codigos[0], senha);
        var outras = new GabaritoDecodificado[prova.Codigos.Count - 1];
        try
        {
            Parallel.For(0, outras.Length, i => outras[i] = GabaritoCrypto.Decodificar(prova.Codigos[i + 1], senha));
        }
        catch (AggregateException ex) when (ex.InnerException is GabaritoInvalidoException g)
        {
            throw g;
        }
        return new GabaritoLiberado(prova.Titulo, [primeira, .. outras]);
    }

    /// <summary>Respostas por questão: "C" numa objetiva, "VFV" numa de verdadeiro ou falso.</summary>
    public static IEnumerable<(int Numero, string Respostas, double? Valor)> Questoes(GabaritoDecodificado g) =>
        g.Letras.Select((letra, i) => (letra, g.Layout.Linha(i).Numero))
            .GroupBy(x => x.Numero)
            .Select(q => (q.Key, string.Concat(q.Select(x => x.letra)), g.Valores?.Questoes[q.Key - 1]));

    sealed class Dados
    {
        [JsonPropertyName("t")] public string Titulo { get; set; } = "";
        /// <summary>Código da prova → respostas por questão, separadas por espaço.</summary>
        [JsonPropertyName("v")] public SortedDictionary<string, string> Versoes { get; set; } = new(StringComparer.Ordinal);
        /// <summary>Código da prova → pontos de cada questão e, no fim, o total das abertas (só com valor por questão).</summary>
        [JsonPropertyName("p"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SortedDictionary<string, double[]>? Pontos { get; set; }
    }

    /// <summary>Os dados que a página lê. O JSON sai com &lt; e &gt; escapados, então pode ir dentro do HTML.</summary>
    public string Json()
    {
        var d = new Dados { Titulo = Titulo };
        foreach (var v in Versoes) d.Versoes[v.IdProva] = string.Join(' ', Questoes(v).Select(q => q.Respostas));
        if (Versoes.Any(v => v.Valores is not null))
        {
            d.Pontos = new(StringComparer.Ordinal);
            foreach (var v in Versoes)
                if (v.Valores is { } p) d.Pontos[v.IdProva] = [.. p.Questoes, p.Abertas];
        }
        return JsonSerializer.Serialize(d);
    }

    public string Link(string pagina = PaginaPublica)
    {
        using var saida = new MemoryStream();
        using (var compressor = new DeflateStream(saida, CompressionLevel.SmallestSize))
            compressor.Write(Encoding.UTF8.GetBytes(Json()));
        return pagina + "#" + Base64Url.EncodeToString(saida.ToArray());
    }

    /// <summary>A página pronta, com as respostas dentro: abre sem internet.</summary>
    public string Html() => Pagina().Replace("/*DADOS*/null", Json());

    public static string Pagina()
    {
        using var s = typeof(GabaritoLiberado).Assembly.GetManifestResourceStream("NotaCerta.gabarito.html")!;
        using var leitor = new StreamReader(s);
        return leitor.ReadToEnd();
    }
}
