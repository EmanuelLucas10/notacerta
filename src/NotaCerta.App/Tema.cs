using System.Windows;
using System.Windows.Media;

namespace NotaCerta;

public static class Tema
{
    static readonly Dictionary<string, (string Claro, string Escuro)> Cores = new()
    {
        ["CorFundo"] = ("#F3F5F9", "#15181E"),
        ["CorPainel"] = ("#FFFFFF", "#1F232B"),
        ["CorCampo"] = ("#FFFFFF", "#272C35"),
        ["CorBotao"] = ("#E8ECF3", "#2E3440"),
        ["CorHover"] = ("#EEF2F8", "#2B313B"),
        ["CorBorda"] = ("#C9D1DE", "#3B4250"),
        ["CorTexto"] = ("#1B2330", "#E6E9EF"),
        ["CorTextoSuave"] = ("#5A6577", "#9AA4B5"),
        ["CorDestaque"] = ("#2459C4", "#4C82F0"),
        ["CorDestaqueTexto"] = ("#FFFFFF", "#FFFFFF"),
        ["CorSucesso"] = ("#1E7D3A", "#5CCB7D"),
        ["CorErro"] = ("#B42318", "#FF7A6E"),
    };

    public static void Aplicar(bool escuro)
    {
        var recursos = Application.Current.Resources;
        foreach (var (chave, (claro, noturno)) in Cores)
        {
            var cor = (Color)ColorConverter.ConvertFromString(escuro ? noturno : claro);
            var pincel = new SolidColorBrush(cor);
            pincel.Freeze();
            recursos[chave] = pincel;
        }
    }
}
