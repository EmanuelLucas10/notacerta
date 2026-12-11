using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using NotaCerta.Celular;

namespace NotaCerta;

/// <summary>
/// Abre a sessão de envio pelo celular: servidor local + túnel da Cloudflare, e mostra o QR Code.
/// Sem internet (ou se o túnel falhar), cai para o endereço da rede local.
/// </summary>
public partial class PainelCelular : UserControl
{
    TunelCloudflare? _tunel;
    readonly CancellationTokenSource _cancelar = new();

    public SessaoCelular? Sessao { get; private set; }
    public ModoSessao Modo { get; set; }
    public string Titulo { get; set; } = "";

    /// <summary>Validação antes de abrir a sessão (ex.: a senha da correção). Devolve false para não abrir.</summary>
    public Func<bool>? AntesDeIniciar { get; set; }

    /// <summary>Disparado na thread da interface quando a sessão abriu.</summary>
    public event Action<SessaoCelular>? SessaoIniciada;

    public PainelCelular() => InitializeComponent();

    async void BtnIniciar_Click(object sender, RoutedEventArgs e)
    {
        if (Sessao is not null || AntesDeIniciar?.Invoke() == false) return;
        BtnIniciar.IsEnabled = false;
        try
        {
            await IniciarAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Estado("Não foi possível iniciar: " + ex.Message);
            BtnIniciar.IsEnabled = true;
        }
    }

    async Task IniciarAsync()
    {
        Estado("Iniciando o servidor no computador…");
        Sessao = await SessaoCelular.IniciarAsync(Modo, Titulo);
        SessaoIniciada?.Invoke(Sessao);

        string? url = null, aviso = null;
        if (await GarantirCloudflaredAsync())
        {
            try
            {
                Estado("Abrindo conexão segura pela internet (Cloudflare)…");
                _tunel = await TunelCloudflare.AbrirAsync(Sessao.Porta, _cancelar.Token);
                // Mostrar o QR antes do DNS valer faria o celular guardar "endereço não existe" por minutos.
                Estado("Ativando o link na internet (alguns segundos)…");
                if (!await _tunel.AguardarDisponivelAsync(Sessao.CaminhoBase + "info", _cancelar.Token))
                    Estado("O link demorou a responder; se o celular não abrir a página, aguarde um minuto e tente de novo.");
                url = _tunel.UrlPublica + Sessao.CaminhoBase;
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TimeoutException)
            {
                aviso = "O link pela internet falhou (" + ex.Message + "). ";
                _tunel?.Dispose();
                _tunel = null;
            }
        }

        var local = Sessao.UrlLocal;
        url ??= local;
        if (url is null)
        {
            Estado("Sem internet e sem rede local. Conecte o computador a uma rede e tente de novo.");
            return;
        }

        ImgQr.Source = Imagens.Qr(url);
        MolduraQr.Visibility = Visibility.Visible;
        TxtLink.Text = url;
        TxtLink.Visibility = Visibility.Visible;
        if (_tunel is not null && local is not null)
        {
            TxtLinkLocal.Text = Modo == ModoSessao.Correcao
                ? "Na mesma rede Wi-Fi também funciona, mas só com fotos (o navegador só libera a câmera ao vivo no link seguro): " + local
                : "Na mesma rede Wi-Fi também funciona: " + local;
            TxtLinkLocal.Visibility = Visibility.Visible;
        }
        BtnIniciar.Visibility = Visibility.Collapsed;
        Estado(aviso + (_tunel is not null
            ? "Pronto. Escaneie com a câmera do celular (funciona em qualquer rede, inclusive dados móveis). O link vale só enquanto esta janela estiver aberta."
            : "Pronto. O celular precisa estar no mesmo Wi-Fi deste computador. Se o Windows perguntar, permita o acesso à rede." +
              (Modo == ModoSessao.Correcao ? " Sem o link seguro da internet, o navegador não libera a câmera ao vivo: o celular usa \"Tirar foto\"." : "")));
    }

    /// <summary>Baixa o cloudflared na primeira vez, com autorização do usuário.</summary>
    async Task<bool> GarantirCloudflaredAsync()
    {
        if (TunelCloudflare.Instalado) return true;
        var r = MessageBox.Show(Window.GetWindow(this),
            "Para o celular enviar fotos de qualquer rede (inclusive dados móveis), o NotaCerta usa o túnel gratuito da Cloudflare.\n\n" +
            "É preciso baixar uma vez o programa oficial cloudflared.exe (cerca de 55 MB) do GitHub da Cloudflare.\n\n" +
            "Baixar agora? Se escolher Não, o celular precisará estar no mesmo Wi-Fi deste computador.",
            "Conexão pela internet", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return false;

        try
        {
            var progresso = new Progress<double>(p => Estado($"Baixando o cloudflared… {p:P0}"));
            await TunelCloudflare.BaixarAsync(progresso, _cancelar.Token);
            return true;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
        {
            Estado("Não foi possível baixar o cloudflared: " + ex.Message);
            return false;
        }
    }

    void Estado(string texto) => TxtEstado.Text = texto;

    /// <summary>Fecha túnel e servidor. Chame quando a janela fechar.</summary>
    public async Task EncerrarAsync()
    {
        _cancelar.Cancel();
        _tunel?.Dispose();
        _tunel = null;
        if (Sessao is not null)
        {
            await Sessao.DisposeAsync();
            Sessao.ApagarFotos();
            Sessao = null;
        }
    }
}
