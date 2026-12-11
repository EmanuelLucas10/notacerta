using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using NotaCerta.Core;

namespace NotaCerta;

public partial class CorrecaoWindow : Window
{
    GabaritoDecodificado? _gabarito;
    string _codigoDecodificado = "";

    public CorrecaoWindow() => InitializeComponent();

    void BtnLerImagem_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog
        {
            Title = "Abrir imagem da prova",
            Filter = "Imagens|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif|Todos os arquivos|*.*",
        };
        if (dialogo.ShowDialog(this) != true) return;

        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            var imagem = new BitmapImage();
            imagem.BeginInit();
            imagem.CacheOption = BitmapCacheOption.OnLoad;
            imagem.UriSource = new Uri(dialogo.FileName);
            imagem.EndInit();

            var bgra = new FormatConvertedBitmap(imagem, PixelFormats.Bgra32, null, 0);
            var stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);

            var texto = LeitorQr.Ler(pixels, bgra.PixelWidth, bgra.PixelHeight);
            if (texto is null)
            {
                Mostrar("Nenhum QR Code encontrado na imagem. Tente uma foto mais nítida, bem iluminada e sem inclinação.");
                return;
            }
            TxtCodigo.Text = texto;
            Mostrar("QR Code lido. Informe a senha e clique em “Revelar gabarito”.");
            PwdSenha.Focus();
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            Mostrar("Não foi possível abrir a imagem: " + ex.Message);
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    void BtnRevelar_Click(object sender, RoutedEventArgs e)
    {
        if (Decifrar()) MostrarGabarito();
    }

    void BtnCorrigir_Click(object sender, RoutedEventArgs e)
    {
        if (!Decifrar()) return;
        if (string.IsNullOrWhiteSpace(TxtRespostas.Text))
        {
            Mostrar("Digite as respostas do aluno para corrigir.");
            TxtRespostas.Focus();
            return;
        }

        ResultadoCorrecao resultado;
        try
        {
            resultado = Corretor.Corrigir(_gabarito!.Respostas, TxtRespostas.Text);
        }
        catch (FormatException ex)
        {
            Mostrar(ex.Message);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Prova {_gabarito!.IdProva}");
        sb.AppendLine($"Acertos: {resultado.Acertos} de {resultado.Total}   ·   Em branco: {resultado.EmBranco}");
        sb.AppendLine($"Nota (0 a 10): {resultado.Nota10:0.00}");
        sb.AppendLine();
        foreach (var item in resultado.Itens)
        {
            var marcada = item.Marcada is int m ? Letras.De(m).ToString() : "–";
            var sinal = item.Acertou ? "✓" : "✗";
            sb.AppendLine($"{item.Numero,3}.  marcou {marcada}   correta {Letras.De(item.Correta)}   {sinal}");
        }
        Mostrar(sb.ToString());
    }

    /// <summary>Decifra o código atual (ou reaproveita o último, se nada mudou).</summary>
    bool Decifrar()
    {
        var codigo = TxtCodigo.Text.Trim();
        if (codigo.Length == 0) { Mostrar("Informe o código da prova ou leia o QR de uma imagem."); return false; }
        if (PwdSenha.Password.Length == 0) { Mostrar("Informe a senha."); PwdSenha.Focus(); return false; }

        var chave = codigo + "\n" + PwdSenha.Password;
        if (_gabarito is not null && chave == _codigoDecodificado) return true;

        try
        {
            Mouse.OverrideCursor = Cursors.Wait;
            _gabarito = GabaritoCrypto.Decodificar(codigo, PwdSenha.Password);
            _codigoDecodificado = chave;
            return true;
        }
        catch (GabaritoInvalidoException ex)
        {
            _gabarito = null;
            Mostrar(ex.Message);
            return false;
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }
    }

    void MostrarGabarito()
    {
        var g = _gabarito!;
        var sb = new StringBuilder();
        sb.AppendLine($"Prova {g.IdProva} — {g.Respostas.Count} questões");
        sb.AppendLine();
        for (int i = 0; i < g.Respostas.Count; i++)
        {
            sb.Append($"{i + 1,3}-{Letras.De(g.Respostas[i])}   ");
            if ((i + 1) % 5 == 0) sb.AppendLine();
        }
        sb.AppendLine().AppendLine();
        sb.AppendLine("Sequência: " + g.Letras);
        Mostrar(sb.ToString());
    }

    void Mostrar(string texto) => TxtResultado.Text = texto;
}
