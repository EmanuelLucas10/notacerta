namespace NotaCerta.Core;

/// <summary>Modelos prontos de formatação. <see cref="Personalizado"/> aparece quando o professor muda algum ajuste.</summary>
public enum ModeloFormatacao { Classico, DuasColunas, Economico, Ampliado, EmCaixas, Personalizado }

/// <summary>Como as alternativas ficam dispostas sob o enunciado.</summary>
public enum DisposicaoAlternativas { Automatica, Lista, DuasColunas, EmLinha }

public enum Espacamento { Compacto, Normal, Amplo }

/// <summary>Aparência das questões no PDF. O quadro GABARITO não muda, para a leitura por foto continuar funcionando.</summary>
public sealed class Formatacao
{
    public const double MinFonte = 8, MaxFonte = 18;

    public ModeloFormatacao Modelo { get; set; } = ModeloFormatacao.Classico;
    public double TamanhoFonte { get; set; } = 10.5;
    public int Colunas { get; set; } = 1;
    public DisposicaoAlternativas Alternativas { get; set; } = DisposicaoAlternativas.Lista;
    public Espacamento Espacamento { get; set; } = Espacamento.Normal;
    public bool LinhaEntreQuestoes { get; set; }
    public bool QuestoesEmCaixa { get; set; }

    public static IReadOnlyList<(ModeloFormatacao Modelo, string Nome, string Descricao)> Modelos { get; } =
    [
        (ModeloFormatacao.Classico, "Clássico", "Uma coluna, alternativas uma embaixo da outra."),
        (ModeloFormatacao.DuasColunas, "Duas colunas", "Folha dividida ao meio na vertical, como em vestibulares."),
        (ModeloFormatacao.Economico, "Econômico", "Duas colunas, texto menor e alternativas curtas lado a lado: gasta menos papel."),
        (ModeloFormatacao.Ampliado, "Ampliado", "Letra grande e mais espaço, para leitura facilitada."),
        (ModeloFormatacao.EmCaixas, "Em caixas", "Cada questão dentro de um quadro, alternativas organizadas automaticamente."),
        (ModeloFormatacao.Personalizado, "Personalizado", "Ajustes escolhidos à mão."),
    ];

    /// <summary>Os ajustes de um modelo pronto. Para <see cref="ModeloFormatacao.Personalizado"/>, devolve null.</summary>
    public static Formatacao? DoModelo(ModeloFormatacao modelo) => modelo switch
    {
        ModeloFormatacao.Classico => new() { Modelo = modelo },
        ModeloFormatacao.DuasColunas => new()
        {
            Modelo = modelo, TamanhoFonte = 10, Colunas = 2, Espacamento = Espacamento.Normal,
            Alternativas = DisposicaoAlternativas.Lista,
        },
        ModeloFormatacao.Economico => new()
        {
            Modelo = modelo, TamanhoFonte = 9.5, Colunas = 2, Espacamento = Espacamento.Compacto,
            Alternativas = DisposicaoAlternativas.Automatica,
        },
        ModeloFormatacao.Ampliado => new()
        {
            Modelo = modelo, TamanhoFonte = 14, Colunas = 1, Espacamento = Espacamento.Amplo,
            Alternativas = DisposicaoAlternativas.Lista, LinhaEntreQuestoes = true,
        },
        ModeloFormatacao.EmCaixas => new()
        {
            Modelo = modelo, TamanhoFonte = 10.5, Colunas = 1, Espacamento = Espacamento.Normal,
            Alternativas = DisposicaoAlternativas.Automatica, QuestoesEmCaixa = true,
        },
        _ => null,
    };

    public Formatacao Clonar() => (Formatacao)MemberwiseClone();

    public void Normalizar()
    {
        if (!Enum.IsDefined(Modelo)) Modelo = ModeloFormatacao.Personalizado;
        if (!Enum.IsDefined(Alternativas)) Alternativas = DisposicaoAlternativas.Lista;
        if (!Enum.IsDefined(Espacamento)) Espacamento = Espacamento.Normal;
        TamanhoFonte = double.IsFinite(TamanhoFonte) ? Math.Clamp(Math.Round(TamanhoFonte * 2) / 2, MinFonte, MaxFonte) : 10.5;
        Colunas = Math.Clamp(Colunas, 1, 2);
    }
}
