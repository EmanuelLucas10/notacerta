using System.Windows;

namespace NotaCerta;

public partial class SenhaWindow : Window
{
    public SenhaWindow() => InitializeComponent();

    public string Senha => PwdSenha.Password;

    void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (PwdSenha.Password.Length == 0)
        {
            PwdSenha.Focus();
            return;
        }
        DialogResult = true;
    }
}
