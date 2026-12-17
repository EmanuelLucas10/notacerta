namespace NotaCerta.Core;

public enum TipoQuestao { Objetiva, Aberta, VerdadeiroFalso }

/// <summary>Altura das imagens das alternativas no papel.</summary>
public enum TamanhoImagens { Pequena, Media, Grande }

/// <summary>Uma afirmação de uma questão de verdadeiro ou falso.</summary>
public sealed class ItemVF
{
    public string Texto { get; set; } = "";

    /// <summary>Gabarito do item; nulo enquanto o professor não escolheu.</summary>
    public bool? Verdadeiro { get; set; }

    public ItemVF Clonar() => new() { Texto = Texto, Verdadeiro = Verdadeiro };
}

/// <summary>
/// Uma questão: objetiva (até 5 alternativas, A–E), de verdadeiro ou falso (vários itens, cada um com V e F
/// no gabarito) ou aberta (espaço com linhas para a resposta). Os textos aceitam a marcação de <c>TextoRico</c>.
/// </summary>
public sealed class Questao
{
    public const int MaxAlternativas = 5;
    public const int MaxLinhas = 40;
    public const int MaxBytesImagem = 6 * 1024 * 1024;
    public const int MinLarguraImagem = 20, MaxLarguraImagem = 100;
    public const int MaxItens = 10;
    public const double MaxValor = 100;

    /// <summary>Identifica a questão no banco; cópias na prova guardam o mesmo Id para atualizar o banco.</summary>
    public string Id { get; set; } = NovoId();

    public string Disciplina { get; set; } = "";
    public string Conteudo { get; set; } = "";

    /// <summary>Quando a questão foi gravada no banco pela última vez.</summary>
    public DateTime? AlteradaEm { get; set; }

    public TipoQuestao Tipo { get; set; } = TipoQuestao.Objetiva;
    public string Enunciado { get; set; } = "";

    /// <summary>Sempre 5 posições; a prova usa só as primeiras <see cref="DadosProva.NumAlternativas"/>.</summary>
    public string[] Alternativas { get; set; } = NovasAlternativas();

    /// <summary>Índice (0 a 4) da alternativa correta, ou -1 se ainda não definida.</summary>
    public int Correta { get; set; } = -1;

    /// <summary>Linhas em branco para a resposta de uma questão aberta.</summary>
    public int LinhasResposta { get; set; } = 6;

    /// <summary>Imagem opcional (PNG ou JPEG) mostrada logo abaixo do enunciado.</summary>
    public byte[]? Imagem { get; set; }

    /// <summary>Largura da imagem em % da coluna de texto (20 a 100).</summary>
    public int LarguraImagem { get; set; } = 60;

    /// <summary>Imagem opcional de cada alternativa (sempre 5 posições), no lugar do texto ou abaixo dele.</summary>
    public byte[]?[] ImagensAlternativas { get; set; } = new byte[]?[MaxAlternativas];

    public TamanhoImagens TamanhoImagensAlternativas { get; set; } = TamanhoImagens.Media;

    /// <summary>Afirmações de uma questão de verdadeiro ou falso.</summary>
    public List<ItemVF> Itens { get; set; } = [];

    /// <summary>Pontos da questão, usados quando <see cref="DadosProva.UsarValores"/> está ligado.</summary>
    public double Valor { get; set; } = 1;

    [System.Text.Json.Serialization.JsonIgnore] public bool VerdadeiroFalso => Tipo == TipoQuestao.VerdadeiroFalso;
    [System.Text.Json.Serialization.JsonIgnore] public bool Aberta => Tipo == TipoQuestao.Aberta;
    [System.Text.Json.Serialization.JsonIgnore] public bool TemImagemNasAlternativas => ImagensAlternativas.Any(i => i is not null);

    public bool Objetiva => Tipo == TipoQuestao.Objetiva;

    /// <summary>Em equação, maiúscula e minúscula são letras diferentes (V e v).</summary>
    bool TemEquacao => Alternativas.Any(a => a.Contains("<eq>", StringComparison.Ordinal));

    public static string NovoId() => Guid.NewGuid().ToString("N");

    public static string[] NovasAlternativas() => Enumerable.Repeat("", MaxAlternativas).ToArray();

    /// <summary>Cópia com o mesmo Id (a mesma questão em outro lugar).</summary>
    public Questao Clonar() => new()
    {
        Id = Id,
        Disciplina = Disciplina,
        Conteudo = Conteudo,
        AlteradaEm = AlteradaEm,
        Imagem = Imagem,
        LarguraImagem = LarguraImagem,
        Tipo = Tipo,
        Enunciado = Enunciado,
        Alternativas = (string[])Alternativas.Clone(),
        Correta = Correta,
        LinhasResposta = LinhasResposta,
        ImagensAlternativas = (byte[]?[])ImagensAlternativas.Clone(),
        TamanhoImagensAlternativas = TamanhoImagensAlternativas,
        Itens = Itens.Select(i => i.Clonar()).ToList(),
        Valor = Valor,
    };

    /// <summary>Cópia que vira uma questão nova (ex.: “Duplicar”).</summary>
    public Questao ClonarComoNova()
    {
        var q = Clonar();
        q.Id = NovoId();
        q.AlteradaEm = null;
        return q;
    }

    /// <summary>Corrige dados vindos de arquivo (nulos, tamanho errado do vetor, valores fora da faixa).</summary>
    public void Normalizar()
    {
        Enunciado ??= "";
        if (string.IsNullOrWhiteSpace(Id)) Id = NovoId();
        Disciplina = (Disciplina ?? "").Trim();
        Conteudo = (Conteudo ?? "").Trim();
        Imagem = ImagemValida(Imagem);
        var imagens = new byte[]?[MaxAlternativas];
        if (ImagensAlternativas is not null)
            for (int i = 0; i < Math.Min(imagens.Length, ImagensAlternativas.Length); i++)
                imagens[i] = ImagemValida(ImagensAlternativas[i]);
        ImagensAlternativas = imagens;
        if (!Enum.IsDefined(TamanhoImagensAlternativas)) TamanhoImagensAlternativas = TamanhoImagens.Media;
        Itens ??= [];
        Itens.RemoveAll(i => i is null);
        if (Itens.Count > MaxItens) Itens.RemoveRange(MaxItens, Itens.Count - MaxItens);
        foreach (var i in Itens) i.Texto ??= "";
        Valor = ValorValido(Valor) ? Math.Round(Valor, 2) : 1;
        LarguraImagem = Math.Clamp(LarguraImagem, MinLarguraImagem, MaxLarguraImagem);
        var alts = NovasAlternativas();
        if (Alternativas is not null)
            for (int i = 0; i < Math.Min(alts.Length, Alternativas.Length); i++)
                alts[i] = Alternativas[i] ?? "";
        Alternativas = alts;
        if (Correta is < -1 or >= MaxAlternativas) Correta = -1;
        LinhasResposta = Math.Clamp(LinhasResposta, 1, MaxLinhas);
        if (!Enum.IsDefined(Tipo)) Tipo = TipoQuestao.Objetiva;
    }

    static byte[]? ImagemValida(byte[]? imagem) =>
        imagem is null or { Length: 0 } || imagem.Length > MaxBytesImagem || DimensoesImagem.Ler(imagem) is null ? null : imagem;

    public static bool ValorValido(double valor) => valor >= 0.01 && valor <= MaxValor;

    /// <summary>Problemas que impedem a questão de entrar numa prova com <paramref name="numAlternativas"/> alternativas.</summary>
    public List<string> Validar(int numAlternativas)
    {
        var erros = new List<string>();
        if (string.IsNullOrWhiteSpace(Enunciado)) erros.Add("o enunciado está vazio");
        if (VerdadeiroFalso)
        {
            if (Itens.Count == 0) erros.Add("faltam os itens de verdadeiro ou falso");
            for (int i = 0; i < Itens.Count; i++)
            {
                if (string.IsNullOrWhiteSpace(Itens[i].Texto)) erros.Add($"o item {Letras.DeItem(i)} está vazio");
                if (Itens[i].Verdadeiro is null) erros.Add($"marque V ou F no item {Letras.DeItem(i)}");
            }
            return erros;
        }
        if (!Objetiva) return erros;

        for (int i = 0; i < numAlternativas; i++)
            if (string.IsNullOrWhiteSpace(Alternativas[i]) && ImagensAlternativas[i] is null)
                erros.Add($"a alternativa {Letras.De(i)} está vazia");

        var repetidas = Alternativas.Take(numAlternativas)
            .Select((texto, i) => (texto: texto.Trim(), i))
            .Where(a => a.texto.Length > 0 && ImagensAlternativas[a.i] is null)
            .GroupBy(a => a.texto, TemEquacao ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1);
        foreach (var g in repetidas)
            erros.Add("alternativas repetidas: " + string.Join(" e ", g.Select(a => Letras.De(a.i))));

        if (Correta < 0) erros.Add("nenhuma alternativa correta marcada");
        else if (Correta >= numAlternativas)
            erros.Add($"a alternativa correta ({Letras.De(Correta)}) não existe numa prova com {numAlternativas} alternativas");
        return erros;
    }
}

/// <summary>Dados da prova que o professor preenche (sem a senha, que nunca é salva).</summary>
public sealed class DadosProva
{
    public const int MaxVersoes = 100;
    public const int MinAlternativas = 2;
    public const int MaxDigitosMatricula = 8;
    public const int MaxBytesLogo = 3 * 1024 * 1024;
    public const int MaxBytesCabecalho = 6 * 1024 * 1024;

    public string Instituicao { get; set; } = "";
    public string Titulo { get; set; } = "";
    public int Versoes { get; set; } = 1;

    /// <summary>Alternativas por questão objetiva, de 2 a 5 (vale para a prova inteira).</summary>
    public int NumAlternativas { get; set; } = 5;

    /// <summary>Dígitos da matrícula em bolinhas no gabarito; 0 desliga.</summary>
    public int DigitosMatricula { get; set; }

    /// <summary>Cada versão com as questões em outra ordem (dentro de objetivas, verdadeiro ou falso e abertas).</summary>
    public bool EmbaralharQuestoes { get; set; } = true;

    /// <summary>Cada versão com as alternativas (e os itens de verdadeiro ou falso) em outra ordem.</summary>
    public bool EmbaralharAlternativas { get; set; } = true;

    /// <summary>Cada questão vale os pontos dela, impressos na prova. Desligado: todas valem igual e a nota vai de 0 a 10.</summary>
    public bool UsarValores { get; set; }

    /// <summary>Imagem opcional (PNG ou JPEG) com o símbolo da instituição.</summary>
    public byte[]? Logo { get; set; }

    /// <summary>Imagem pronta do cabeçalho (ex.: o cabeçalho oficial da escola), usada no lugar do cabeçalho padrão.</summary>
    public byte[]? CabecalhoAnexo { get; set; }

    /// <summary>Usar <see cref="CabecalhoAnexo"/> em vez de instituição, logo, título e campos.</summary>
    public bool UsarCabecalhoAnexo { get; set; }

    public Formatacao Formatacao { get; set; } = new();

    public List<Questao> Questoes { get; set; } = [];

    public IEnumerable<Questao> Objetivas => Questoes.Where(q => q.Objetiva);
    [System.Text.Json.Serialization.JsonIgnore] public IEnumerable<Questao> VerdadeiroFalso => Questoes.Where(q => q.VerdadeiroFalso);
    public IEnumerable<Questao> Abertas => Questoes.Where(q => q.Aberta);

    /// <summary>Soma dos valores de todas as questões.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public double ValorTotal => Math.Round(Questoes.Sum(q => q.Valor), 2);

    /// <summary>Alternativas desenhadas no gabarito: só com verdadeiro ou falso, bastam as duas colunas V e F.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int AlternativasNoGabarito => Objetivas.Any() ? NumAlternativas : MinAlternativas;

    public DadosProva Clonar() => new()
    {
        Instituicao = Instituicao,
        Titulo = Titulo,
        Versoes = Versoes,
        NumAlternativas = NumAlternativas,
        DigitosMatricula = DigitosMatricula,
        EmbaralharQuestoes = EmbaralharQuestoes,
        EmbaralharAlternativas = EmbaralharAlternativas,
        UsarValores = UsarValores,
        Logo = Logo,
        CabecalhoAnexo = CabecalhoAnexo,
        UsarCabecalhoAnexo = UsarCabecalhoAnexo,
        Formatacao = Formatacao.Clonar(),
        Questoes = Questoes.Select(q => q.Clonar()).ToList(),
    };

    public void Normalizar()
    {
        Instituicao ??= "";
        Titulo ??= "";
        Questoes ??= [];
        Questoes.RemoveAll(q => q is null);
        foreach (var q in Questoes) q.Normalizar();
        Versoes = Math.Clamp(Versoes, 1, MaxVersoes);
        NumAlternativas = Math.Clamp(NumAlternativas, MinAlternativas, Questao.MaxAlternativas);
        DigitosMatricula = Math.Clamp(DigitosMatricula, 0, MaxDigitosMatricula);
        if (Logo is { Length: 0 } || Logo?.Length > MaxBytesLogo) Logo = null;
        if (CabecalhoAnexo is { Length: 0 } || CabecalhoAnexo?.Length > MaxBytesCabecalho
            || (CabecalhoAnexo is not null && DimensoesImagem.Ler(CabecalhoAnexo) is null))
            CabecalhoAnexo = null;
        if (CabecalhoAnexo is null) UsarCabecalhoAnexo = false;
        Formatacao ??= new Formatacao();
        Formatacao.Normalizar();
    }

    public List<string> Validar()
    {
        var erros = new List<string>();
        if (string.IsNullOrWhiteSpace(Titulo)) erros.Add("Informe o título da atividade.");
        if (UsarCabecalhoAnexo && CabecalhoAnexo is null) erros.Add("Escolha a imagem do cabeçalho ou volte ao cabeçalho padrão.");
        if (Versoes is < 1 or > MaxVersoes) erros.Add($"O número de versões deve ficar entre 1 e {MaxVersoes}.");
        if (NumAlternativas is < MinAlternativas or > Questao.MaxAlternativas)
            erros.Add($"O número de alternativas deve ficar entre {MinAlternativas} e {Questao.MaxAlternativas}.");
        if (DigitosMatricula is < 0 or > MaxDigitosMatricula)
            erros.Add($"A matrícula pode ter de 0 a {MaxDigitosMatricula} dígitos.");
        if (Questoes.Count == 0) erros.Add("Cadastre ao menos uma questão.");

        var maxLinhas = LayoutGabarito.MaxQuestoes(AlternativasNoGabarito, DigitosMatricula);
        var objetivas = Objetivas.Count();
        var itens = VerdadeiroFalso.Sum(q => q.Itens.Count);
        if (objetivas + itens > maxLinhas)
            erros.Add(itens == 0
                ? $"O gabarito comporta até {maxLinhas} questões objetivas; há {objetivas}."
                : $"O gabarito comporta até {maxLinhas} linhas; há {objetivas + itens} ({objetivas} objetivas e {itens} itens de verdadeiro ou falso).");

        for (int i = 0; i < Questoes.Count; i++)
        {
            var problemas = Questoes[i].Validar(NumAlternativas);
            if (UsarValores && !Questao.ValorValido(Questoes[i].Valor)) problemas.Add("o valor precisa ficar entre 0,01 e 100 pontos");
            if (problemas.Count > 0) erros.Add($"Questão {i + 1}: {string.Join("; ", problemas)}.");
        }
        return erros;
    }
}

/// <summary>Questão já posicionada numa versão: ordem e alternativas embaralhadas.</summary>
public sealed record QuestaoEmbaralhada(
    int Numero,
    TipoQuestao Tipo,
    string Enunciado,
    IReadOnlyList<string> Alternativas,
    int Correta,
    int LinhasResposta = 0,
    byte[]? Imagem = null,
    int LarguraImagem = 60)
{
    /// <summary>Imagem de cada alternativa, na mesma ordem delas (vazio quando nenhuma tem).</summary>
    public IReadOnlyList<byte[]?> ImagensAlternativas { get; init; } = [];
    public TamanhoImagens TamanhoImagensAlternativas { get; init; } = TamanhoImagens.Media;

    /// <summary>Itens de verdadeiro ou falso, já na ordem desta versão.</summary>
    public IReadOnlyList<ItemVF> Itens { get; init; } = [];

    public double Valor { get; init; } = 1;
}

/// <summary>Uma versão da prova. <see cref="CodigoQr"/> é nulo quando não há questões objetivas.</summary>
public sealed record VersaoProva(string Id, IReadOnlyList<QuestaoEmbaralhada> Questoes, string? CodigoQr, InfoLayout? Layout)
{
    /// <summary>Uma resposta por linha do gabarito: a alternativa das objetivas e, nos itens de V ou F, 0 = V e 1 = F.</summary>
    public IReadOnlyList<int> Gabarito =>
        Questoes.Where(q => q.Tipo == TipoQuestao.Objetiva).Select(q => q.Correta)
            .Concat(Questoes.Where(q => q.Tipo == TipoQuestao.VerdadeiroFalso).SelectMany(q => q.Itens).Select(i => i.Verdadeiro == true ? 0 : 1))
            .ToArray();
}

public static class Letras
{
    public static char De(int indice) => (char)('A' + indice);

    /// <summary>Item de uma questão de verdadeiro ou falso: a, b, c…</summary>
    public static char DeItem(int indice) => (char)('a' + indice);

    public static int? Indice(char letra)
    {
        letra = char.ToUpperInvariant(letra);
        return letra is >= 'A' and <= 'E' ? letra - 'A' : null;
    }
}
