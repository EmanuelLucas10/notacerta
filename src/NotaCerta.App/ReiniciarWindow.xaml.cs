using System.Windows;

namespace NotaCerta;

/// <summary>Confirmação de "Reiniciar tudo": diz o que será apagado e se o banco de questões vai junto.</summary>
public partial class ReiniciarWindow : Window
{
    public bool ApagarBanco => ChkBanco.IsChecked == true;

    public ReiniciarWindow(int questoesProva, int questoesBanco)
    {
        InitializeComponent();
        TxtResumo.Text =
            $"Isto apaga as {questoesProva} questão(ões) da prova atual, a instituição, o título, a logo, " +
            "o cabeçalho anexado e a formatação, e volta tudo ao padrão.";
        TxtBanco.Text = $"Apagar também o banco de questões ({questoesBanco} questão(ões))";
        ChkBanco.IsEnabled = questoesBanco > 0;
    }

    void BtnConfirmar_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
