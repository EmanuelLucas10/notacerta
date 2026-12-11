using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace NotaCerta;

/// <summary>Página de onde se pode recortar o cabeçalho, com o nome que aparece na janela.</summary>
public sealed record PaginaRecorte(string Rotulo, BitmapSource Imagem);

/// <summary>
/// Mostra as páginas importadas e deixa o professor marcar, arrastando o mouse, a área do cabeçalho
/// (como o recorte de tela do Windows). A seleção é guardada em frações da página, para não
/// depender do tamanho da janela.
/// </summary>
public partial class RecorteCabecalhoWindow : Window
{
    readonly IReadOnlyList<PaginaRecorte> _paginas;
    int _atual;
    Rect? _selecao;          // em frações (0..1) da página atual
    Point? _inicio;          // em frações, enquanto arrasta

    /// <summary>A área recortada, quando a janela fecha com "Usar como cabeçalho".</summary>
    public BitmapSource? Recorte { get; private set; }

    public RecorteCabecalhoWindow(IReadOnlyList<PaginaRecorte> paginas)
    {
        if (paginas.Count == 0) throw new ArgumentException("Nenhuma página para recortar.", nameof(paginas));
        InitializeComponent();
        _paginas = paginas;
        // Sugestão inicial: a faixa de cima da primeira página, onde o cabeçalho costuma estar.
        _selecao = new Rect(0.04, 0.025, 0.92, 0.17);
        MostrarPagina();
        PreviewKeyDown += (_, e) =>
        {
            // Sem atalho para Enter: um Enter que sobra do seletor de arquivos confirmaria o recorte sem querer.
            if (e.Key == Key.PageDown || (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.Control)) BtnProxima_Click(this, new RoutedEventArgs());
            else if (e.Key == Key.PageUp || (e.Key == Key.Left && Keyboard.Modifiers == ModifierKeys.Control)) BtnAnterior_Click(this, new RoutedEventArgs());
        };
    }

    void MostrarPagina()
    {
        var p = _paginas[_atual];
        ImgPagina.Source = p.Imagem;
        TxtPagina.Text = _paginas.Count == 1 ? p.Rotulo : $"{p.Rotulo}  ({_atual + 1} de {_paginas.Count})";
        BtnAnterior.IsEnabled = _atual > 0;
        BtnProxima.IsEnabled = _atual < _paginas.Count - 1;
        Rolagem.ScrollToTop();
        Desenhar();
    }

    void BtnAnterior_Click(object sender, RoutedEventArgs e)
    {
        if (_atual == 0) return;
        _atual--;
        _selecao = null;
        MostrarPagina();
    }

    void BtnProxima_Click(object sender, RoutedEventArgs e)
    {
        if (_atual >= _paginas.Count - 1) return;
        _atual++;
        _selecao = null;
        MostrarPagina();
    }

    void ImgPagina_SizeChanged(object sender, SizeChangedEventArgs e) => Desenhar();

    Point Fracao(MouseEventArgs e)
    {
        var p = e.GetPosition(ImgPagina);
        double w = Math.Max(1, ImgPagina.ActualWidth), h = Math.Max(1, ImgPagina.ActualHeight);
        return new Point(Math.Clamp(p.X / w, 0, 1), Math.Clamp(p.Y / h, 0, 1));
    }

    void Area_MouseDown(object sender, MouseButtonEventArgs e)
    {
        _inicio = Fracao(e);
        _selecao = new Rect(_inicio.Value, _inicio.Value);
        Area.CaptureMouse();
        Desenhar();
    }

    void Area_MouseMove(object sender, MouseEventArgs e)
    {
        if (_inicio is not { } ini || e.LeftButton != MouseButtonState.Pressed) return;
        _selecao = new Rect(ini, Fracao(e));
        Desenhar();
    }

    void Area_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_inicio is { } ini) _selecao = new Rect(ini, Fracao(e));
        _inicio = null;
        Area.ReleaseMouseCapture();
        Desenhar();
    }

    /// <summary>Área selecionada em pixels da imagem original, ou null se for pequena demais.</summary>
    Int32Rect? AreaEmPixels()
    {
        if (_selecao is not { } s) return null;
        var img = _paginas[_atual].Imagem;
        int W = img.PixelWidth, H = img.PixelHeight;
        int x = (int)Math.Round(s.X * W), y = (int)Math.Round(s.Y * H);
        int w = Math.Min(W - x, (int)Math.Round(s.Width * W)), h = Math.Min(H - y, (int)Math.Round(s.Height * H));
        return w >= 20 && h >= 10 ? new Int32Rect(x, y, w, h) : null;
    }

    void Desenhar()
    {
        double w = ImgPagina.ActualWidth, h = ImgPagina.ActualHeight;
        Sobreposicao.Width = w;
        Sobreposicao.Height = h;
        GeoPagina.Rect = new Rect(0, 0, w, h);

        if (_selecao is { } s && w > 0)
        {
            var r = new Rect(s.X * w, s.Y * h, s.Width * w, s.Height * h);
            GeoSelecao.Rect = r;
            Moldura.Visibility = Visibility.Visible;
            System.Windows.Controls.Canvas.SetLeft(Moldura, r.X);
            System.Windows.Controls.Canvas.SetTop(Moldura, r.Y);
            Moldura.Width = r.Width;
            Moldura.Height = r.Height;
            Escurecido.Visibility = Visibility.Visible;
        }
        else
        {
            GeoSelecao.Rect = Rect.Empty;
            Moldura.Visibility = Visibility.Collapsed;
            Escurecido.Visibility = Visibility.Collapsed;
        }

        var px = AreaEmPixels();
        BtnUsar.IsEnabled = px is not null;
        TxtTamanho.Text = px is { } a
            ? $"Área selecionada: {a.Width} × {a.Height} px"
            : "Arraste sobre a página para marcar o cabeçalho.";
    }

    void BtnUsar_Click(object sender, RoutedEventArgs e)
    {
        if (AreaEmPixels() is not { } area) return;
        var corte = new CroppedBitmap(_paginas[_atual].Imagem, area);
        corte.Freeze();
        Recorte = corte;
        DialogResult = true;
    }
}
