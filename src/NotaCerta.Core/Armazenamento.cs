using System.Text.Json;

namespace NotaCerta.Core;

/// <summary>Tudo que o app guarda entre uma sessão e outra. A senha nunca é salva.</summary>
public sealed class EstadoApp
{
    public DadosProva Prova { get; set; } = new();
    public bool TemaEscuro { get; set; }
    /// <summary>Lista da turma usada para reconhecer o nome escrito na folha (opcional).</summary>
    public List<Aluno> Alunos { get; set; } = [];
}

public static class Armazenamento
{
    static readonly JsonSerializerOptions Opcoes = new() { WriteIndented = true };

    /// <summary>Pasta dos dados; a variável NOTACERTA_DADOS troca por outra (testes, pen drive).</summary>
    public static string Pasta { get; } =
        Environment.GetEnvironmentVariable("NOTACERTA_DADOS") is { Length: > 0 } outra
            ? outra
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NotaCerta");

    public static string CaminhoPadrao { get; } = Path.Combine(Pasta, "dados.json");

    /// <summary>Carrega o estado salvo. Se o arquivo estiver corrompido, guarda uma cópia e recomeça.</summary>
    public static (EstadoApp Estado, string? Aviso) Carregar(string? caminho = null)
    {
        caminho ??= CaminhoPadrao;
        if (!File.Exists(caminho)) return (new EstadoApp(), null);

        try
        {
            var estado = JsonSerializer.Deserialize<EstadoApp>(File.ReadAllText(caminho), Opcoes) ?? new EstadoApp();
            estado.Prova ??= new DadosProva();
            estado.Prova.Normalizar();
            estado.Alunos = (estado.Alunos ?? []).Where(a => a is { Nome.Length: > 0 }).Select(a => a with { Matricula = a.Matricula ?? "" }).ToList();
            return (estado, null);
        }
        catch (JsonException)
        {
            var copia = Path.ChangeExtension(caminho, $".corrompido-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(caminho, copia, overwrite: true);
            return (new EstadoApp(),
                $"O arquivo de dados estava corrompido e não pôde ser lido. Uma cópia foi guardada em:\n{copia}");
        }
    }

    public static void Salvar(EstadoApp estado, string? caminho = null)
    {
        caminho ??= CaminhoPadrao;
        GravarJson(estado, caminho);
    }

    /// <summary>O banco fica num arquivo próprio: pode crescer (imagens) e não precisa ser regravado a cada tecla.</summary>
    public static string CaminhoBanco { get; } = Path.Combine(Pasta, "banco.json");

    public static (BancoQuestoes Banco, string? Aviso) CarregarBanco(string? caminho = null)
    {
        caminho ??= CaminhoBanco;
        if (!File.Exists(caminho)) return (new BancoQuestoes(), null);
        try
        {
            var banco = JsonSerializer.Deserialize<BancoQuestoes>(File.ReadAllText(caminho), Opcoes) ?? new BancoQuestoes();
            banco.Normalizar();
            return (banco, null);
        }
        catch (JsonException)
        {
            var copia = Path.ChangeExtension(caminho, $".corrompido-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(caminho, copia, overwrite: true);
            return (new BancoQuestoes(),
                $"O banco de questões estava corrompido e não pôde ser lido. Uma cópia foi guardada em:\n{copia}");
        }
    }

    public static void SalvarBanco(BancoQuestoes banco, string? caminho = null) => GravarJson(banco, caminho ?? CaminhoBanco);

    /// <summary>Provas geradas neste computador: só os códigos dos QR, que sem a senha não revelam nada.</summary>
    public static string CaminhoGeradas { get; } = Path.Combine(Pasta, "geradas.json");

    public const int MaxGeradas = 300;

    public static List<ProvaGerada> CarregarGeradas(string? caminho = null)
    {
        caminho ??= CaminhoGeradas;
        if (!File.Exists(caminho)) return [];
        try
        {
            return (JsonSerializer.Deserialize<List<ProvaGerada>>(File.ReadAllText(caminho), Opcoes) ?? [])
                .Where(p => p is { Codigos.Count: > 0 }).ToList();
        }
        catch (JsonException)
        {
            File.Copy(caminho, Path.ChangeExtension(caminho, $".corrompido-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
            return [];
        }
    }

    public static void SalvarGeradas(List<ProvaGerada> geradas, string? caminho = null) => GravarJson(geradas, caminho ?? CaminhoGeradas);

    /// <summary>Anota as versões recém-geradas, para o professor liberar o gabarito depois.</summary>
    public static void RegistrarGerada(string titulo, IReadOnlyList<VersaoProva> versoes, string? caminho = null)
    {
        var codigos = versoes.Select(v => v.CodigoQr).OfType<string>().ToList();
        if (codigos.Count == 0) return;
        var lista = CarregarGeradas(caminho);
        lista.Insert(0, new ProvaGerada { Titulo = titulo.Trim(), Quando = DateTime.Now, Codigos = codigos });
        if (lista.Count > MaxGeradas) lista.RemoveRange(MaxGeradas, lista.Count - MaxGeradas);
        SalvarGeradas(lista, caminho);
    }

    /// <summary>
    /// Copia os dados da prova e o banco para "copias\reinicio-AAAAMMDD-HHMMSS" antes de reiniciar.
    /// Devolve a pasta da cópia, ou null se ainda não havia nada salvo.
    /// </summary>
    public static string? GuardarCopiaDeSeguranca()
    {
        var arquivos = new[] { CaminhoPadrao, CaminhoBanco }.Where(File.Exists).ToList();
        if (arquivos.Count == 0) return null;
        var destino = Path.Combine(Pasta, "copias", $"reinicio-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(destino);
        foreach (var a in arquivos) File.Copy(a, Path.Combine(destino, Path.GetFileName(a)), overwrite: true);
        return destino;
    }

    /// <summary>Lê questões de um arquivo exportado: banco (<c>{"Questoes": [...]}</c>) ou prova do NotaCerta.</summary>
    public static List<Questao> LerQuestoesDeArquivo(string caminho)
    {
        BancoQuestoes? lido;
        try
        {
            // Banco e prova guardam as questões na mesma propriedade "Questoes".
            lido = JsonSerializer.Deserialize<BancoQuestoes>(File.ReadAllText(caminho), Opcoes);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("O arquivo não é um banco de questões válido do NotaCerta.", ex);
        }
        if (lido is null || lido.Questoes is null || lido.Questoes.Count == 0)
            throw new InvalidDataException("O arquivo não tem questões do NotaCerta.");
        lido.Normalizar();
        return lido.Questoes;
    }

    public static void ExportarProva(DadosProva prova, string caminho) => GravarJson(prova, caminho);

    public static DadosProva ImportarProva(string caminho)
    {
        DadosProva? prova;
        try
        {
            prova = JsonSerializer.Deserialize<DadosProva>(File.ReadAllText(caminho), Opcoes);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("O arquivo não é um banco de questões válido do NotaCerta.", ex);
        }
        if (prova is null) throw new InvalidDataException("O arquivo está vazio.");
        prova.Normalizar();
        return prova;
    }

    /// <summary>Grava num arquivo temporário e troca no fim, para não deixar um JSON pela metade.</summary>
    static void GravarJson<T>(T valor, string caminho)
    {
        var pasta = Path.GetDirectoryName(Path.GetFullPath(caminho))!;
        Directory.CreateDirectory(pasta);
        var temporario = caminho + ".tmp";
        File.WriteAllText(temporario, JsonSerializer.Serialize(valor, Opcoes));
        File.Move(temporario, caminho, overwrite: true);
    }
}
