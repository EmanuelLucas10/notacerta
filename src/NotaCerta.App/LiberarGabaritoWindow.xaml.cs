using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>Abre o gabarito de uma prova gerada (com a senha) e o entrega aos alunos por link, página ou PDF.</summary>
public partial class LiberarGabaritoWindow : Window
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    readonly List<ProvaGerada> _provas = Armazenamento.CarregarGeradas();
    GabaritoLiberado? _gabarito;

    public LiberarGabaritoWindow()
    {
        InitializeComponent();
        Listar();
        if (_provas.Count > 0) LstProvas.SelectedIndex = 0;
        Loaded += (_, _) => PwdSenha.Focus();
    }

    void Listar()
    {
        LstProvas.Items.Clear();
        foreach (var p in _provas)
            LstProvas.Items.Add($"{p.Quando:dd/MM/yyyy HH:mm}  ·  {p.Titulo}  ·  {p.Codigos.Count} versão(ões)");
        LstProvas.Visibility = _provas.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        TxtVazio.Visibility = _provas.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        BtnAbrir.IsEnabled = PwdSenha.IsEnabled = _provas.Count > 0;
    }

    void LstProvas_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _gabarito = null;
        PainelSaida.IsEnabled = false;
        BtnRemover.IsEnabled = LstProvas.SelectedIndex >= 0;
        TxtStatus.Text = "";
    }

    async void BtnAbrir_Click(object sender, RoutedEventArgs e)
    {
        if (LstProvas.SelectedIndex < 0) return;
        var prova = _provas[LstProvas.SelectedIndex];
        var senha = PwdSenha.Password;
        if (senha.Length == 0) { Status("Digite a senha que você usou ao gerar a prova.", erro: true); return; }

        BtnAbrir.IsEnabled = LstProvas.IsEnabled = BtnRemover.IsEnabled = false;
        Status("Abrindo…");
        try
        {
            _gabarito = await Task.Run(() => GabaritoLiberado.Abrir(prova, senha));
            PainelSaida.IsEnabled = true;
            Status($"✓ Gabarito de {_gabarito.Versoes.Count} versão(ões) aberto. Escolha como entregar.");
        }
        catch (GabaritoInvalidoException ex)
        {
            PainelSaida.IsEnabled = false;
            Status(ex.SenhaIncorreta ? "Essa não é a senha desta prova." : ex.Message, erro: true);
        }
        finally
        {
            BtnAbrir.IsEnabled = LstProvas.IsEnabled = BtnRemover.IsEnabled = true;
        }
    }

    async void BtnLink_Click(object sender, RoutedEventArgs e)
    {
        if (_gabarito is null) return;
        var link = _gabarito.Link();
        try
        {
            Clipboard.SetText(link);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            Status("Outro programa está usando a área de transferência. Tente de novo.", erro: true);
            return;
        }
        Status("Link copiado. Conferindo a página do site…");
        // O site responde com a tela de correção a qualquer endereço, então não basta a página existir.
        bool? pronta;
        try { pronta = (await Http.GetStringAsync(GabaritoLiberado.PaginaPublica)).Contains(GabaritoLiberado.MarcaDaPagina); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { pronta = null; }
        Status(pronta switch
        {
            true => "✓ Link copiado. Cole no grupo da turma.",
            false => "O link foi copiado, mas o site ainda não tem a página do gabarito: por enquanto, use a página ou o PDF.",
            _ => "Link copiado, mas não consegui conferir o site (sem internet?). Abra o link antes de enviar.",
        }, erro: pronta != true);
    }

    void BtnHtml_Click(object sender, RoutedEventArgs e) =>
        Salvar("Página da web (*.html)|*.html", ".html", (g, caminho) => File.WriteAllText(caminho, g.Html()));

    void BtnPdf_Click(object sender, RoutedEventArgs e) =>
        Salvar("PDF (*.pdf)|*.pdf", ".pdf", GeradorPdf.SalvarGabarito);

    void Salvar(string filtro, string extensao, Action<GabaritoLiberado, string> gravar)
    {
        if (_gabarito is null) return;
        var dialogo = new SaveFileDialog { Title = "Salvar gabarito", Filter = filtro, FileName = "Gabarito - " + MainWindow.NomeDeArquivo(_gabarito.Titulo) + extensao };
        if (dialogo.ShowDialog(this) != true) return;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            gravar(_gabarito, dialogo.FileName);
            Status($"✓ Salvo em {dialogo.FileName}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status("Não foi possível salvar (o arquivo pode estar aberto): " + ex.Message, erro: true);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    void BtnRemover_Click(object sender, RoutedEventArgs e)
    {
        var i = LstProvas.SelectedIndex;
        if (i < 0) return;
        var r = MessageBox.Show(this, $"Tirar “{_provas[i].Titulo}” desta lista?\n\nNão será mais possível liberar o gabarito dela por aqui. As provas impressas continuam podendo ser corrigidas.",
            "Tirar da lista", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
        if (r != MessageBoxResult.Yes) return;
        _provas.RemoveAt(i);
        try
        {
            Armazenamento.SalvarGeradas(_provas);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status("Não foi possível salvar a lista: " + ex.Message, erro: true);
            return;
        }
        Listar();
        if (_provas.Count > 0) LstProvas.SelectedIndex = Math.Min(i, _provas.Count - 1);
    }

    void Status(string mensagem, bool erro = false)
    {
        TxtStatus.Text = mensagem;
        TxtStatus.SetResourceReference(TextBlock.ForegroundProperty, erro ? "CorErro" : "CorSucesso");
    }
}
