using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.JSInterop;
using NotaCerta.Core;

namespace NotaCerta.Web.Servicos;

/// <summary>Uma prova corrigida, como fica guardada neste aparelho.</summary>
public sealed class ResultadoSalvo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];
    public int Numero { get; set; }
    public DateTime Quando { get; set; } = DateTime.Now;
    public string IdProva { get; set; } = "";
    public string Matricula { get; set; } = "";
    public string Nome { get; set; } = "";
    /// <summary>"matricula" (achado pela matrícula na lista), "lista" (lido na folha e achado na lista),
    /// "ocr" (lido na folha), "digitado" ou "".</summary>
    public string OrigemNome { get; set; } = "";
    /// <summary>O nome foi lido na folha sem segurança: pedir para conferir.</summary>
    public bool NomeConfirmar { get; set; }
    /// <summary>O texto como o leitor viu na folha (antes de corrigir ou casar com a lista).</summary>
    public string NomeLido { get; set; } = "";
    public int Acertos { get; set; }
    public int Total { get; set; }
    public int EmBranco { get; set; }
    public int Anuladas { get; set; }
    public double Nota { get; set; }
    /// <summary>Marcações lidas, uma letra por questão ("-" em branco, "*" mais de uma).</summary>
    public string Marcadas { get; set; } = "";
    public string Gabarito { get; set; } = "";
    public string Assinatura { get; set; } = "";
    /// <summary>Recorte da linha do nome (JPEG em data URL), para conferir ou digitar o nome.</summary>
    public string RecorteNome { get; set; } = "";
}

/// <summary>Resultados e lista da turma, guardados no armazenamento local do navegador (nada vai para servidor).</summary>
public sealed class Dados(IJSRuntime js)
{
    const string ChaveResultados = "notacerta.resultados.v1";
    const string ChaveTurma = "notacerta.turma.v1";
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public List<ResultadoSalvo> Resultados { get; private set; } = [];
    public List<Aluno> Turma { get; private set; } = [];
    public string? ErroAoSalvar { get; private set; }

    public async Task CarregarAsync()
    {
        try
        {
            var r = await js.InvokeAsync<string?>("localStorage.getItem", ChaveResultados);
            if (!string.IsNullOrEmpty(r)) Resultados = JsonSerializer.Deserialize<List<ResultadoSalvo>>(r, Json) ?? [];
            var t = await js.InvokeAsync<string?>("localStorage.getItem", ChaveTurma);
            if (!string.IsNullOrEmpty(t)) Turma = JsonSerializer.Deserialize<List<Aluno>>(t, Json) ?? [];
        }
        catch (Exception ex) when (ex is JsonException or JSException)
        {
            Resultados = [];
        }
    }

    public async Task SalvarResultadosAsync() => await Gravar(ChaveResultados, JsonSerializer.Serialize(Resultados, Json));

    public async Task SalvarTurmaAsync(List<Aluno> turma)
    {
        Turma = turma;
        await Gravar(ChaveTurma, JsonSerializer.Serialize(Turma, Json));
    }

    async Task Gravar(string chave, string valor)
    {
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", chave, valor);
            ErroAoSalvar = null;
        }
        catch (JSException)
        {
            ErroAoSalvar = "O navegador não deixou guardar os resultados (espaço cheio?). Exporte o CSV para não perdê-los.";
        }
    }

    public ResultadoSalvo? Repetido(string assinatura) => Resultados.FirstOrDefault(r => r.Assinatura == assinatura);

    public async Task<ResultadoSalvo> AdicionarAsync(Analise a, string recorteNome)
    {
        var leitura = a.Leitura!;
        var c = a.Correcao!;
        var r = new ResultadoSalvo
        {
            Numero = Resultados.Count == 0 ? 1 : Resultados.Max(x => x.Numero) + 1,
            IdProva = leitura.IdProva,
            Matricula = leitura.Matricula ?? "",
            Acertos = c.Acertos,
            Total = c.Total,
            EmBranco = c.EmBranco,
            Anuladas = c.Anuladas,
            Nota = Math.Round(c.Nota10, 2),
            Marcadas = CorrecaoAoVivo.Assinatura(leitura).Split('|')[2],
            Gabarito = a.Gabarito!.Letras,
            Assinatura = CorrecaoAoVivo.Assinatura(leitura),
            RecorteNome = recorteNome,
        };
        var aluno = NomesAlunos.PorMatricula(r.Matricula, Turma);
        if (aluno is not null) { r.Nome = aluno.Nome; r.OrigemNome = "matricula"; }
        Resultados.Add(r);
        await SalvarResultadosAsync();
        return r;
    }

    public async Task RemoverAsync(ResultadoSalvo r)
    {
        Resultados.Remove(r);
        await SalvarResultadosAsync();
    }

    public async Task ApagarTudoAsync()
    {
        Resultados.Clear();
        await SalvarResultadosAsync();
    }

    /// <summary>CSV para Excel/Planilhas em português (";" e vírgula decimal).</summary>
    public string Csv()
    {
        var pt = CultureInfo.GetCultureInfo("pt-BR");
        var sb = new StringBuilder("﻿");
        sb.AppendLine("Nº;Nome;Matrícula;Prova;Nota;Acertos;Questões;Em branco;Anuladas;Respostas;Gabarito;Data");
        foreach (var r in Resultados.OrderBy(r => r.Numero))
            sb.AppendLine(string.Join(';',
                r.Numero.ToString(pt), Campo(r.Nome), Campo(r.Matricula), r.IdProva, r.Nota.ToString("0.0#", pt),
                r.Acertos, r.Total, r.EmBranco, r.Anuladas, r.Marcadas, r.Gabarito, r.Quando.ToString("dd/MM/yyyy HH:mm", pt)));
        return sb.ToString();
    }

    static string Campo(string s) =>
        s.IndexOfAny([';', '"', '\n', '\r']) >= 0 || s.StartsWith('=') || s.StartsWith('+') || s.StartsWith('-') || s.StartsWith('@')
            ? "\"" + (s.StartsWith('=') || s.StartsWith('+') || s.StartsWith('-') || s.StartsWith('@') ? "'" : "") + s.Replace("\"", "\"\"") + "\""
            : s;
}
