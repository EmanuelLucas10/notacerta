using System.Windows;

namespace NotaCerta;

/// <summary>Baixa a versão nova mostrando o andamento; enquanto isso as outras janelas ficam bloqueadas.</summary>
public partial class AtualizacaoWindow : Window
{
    readonly VersaoPublicada _versao;
    readonly string _executavel;
    readonly CancellationTokenSource _cancelar = new();

    /// <summary>Caminho do arquivo baixado e conferido.</summary>
    public string? Baixado { get; private set; }
    public Exception? Erro { get; private set; }

    public AtualizacaoWindow(VersaoPublicada versao, string executavel)
    {
        InitializeComponent();
        _versao = versao;
        _executavel = executavel;
        TxtTitulo.Text = $"Baixando a versão {versao.Versao}…";
    }

    async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        var total = _versao.Tamanho / 1048576.0;
        var progresso = new Progress<double>(p =>
        {
            Barra.Value = p;
            TxtProgresso.Text = $"{p * total:0} de {total:0} MB";
        });
        try
        {
            Baixado = await Atualizador.BaixarAsync(_versao, _executavel, progresso, _cancelar.Token);
            DialogResult = true;
        }
        catch (OperationCanceledException) when (_cancelar.IsCancellationRequested) { }   // a janela já foi fechada
        catch (Exception ex)
        {
            Erro = ex;
            DialogResult = false;
        }
    }

    void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => _cancelar.Cancel();
}
