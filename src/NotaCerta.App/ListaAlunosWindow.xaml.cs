using System.IO;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>Edita a lista da turma: colar, digitar ou importar de .txt/.csv.</summary>
public partial class ListaAlunosWindow : Window
{
    public List<Aluno> Alunos { get; private set; } = [];

    public ListaAlunosWindow(IReadOnlyList<Aluno> atuais)
    {
        InitializeComponent();
        TxtLista.Text = string.Join(Environment.NewLine,
            atuais.Select(a => a.Matricula.Length > 0 ? $"{a.Matricula}; {a.Nome}" : a.Nome));
        AtualizarResumo();
        Loaded += (_, _) => { TxtLista.Focus(); TxtLista.CaretIndex = TxtLista.Text.Length; };
    }

    void TxtLista_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => AtualizarResumo();

    void AtualizarResumo()
    {
        if (TxtResumo is null) return;
        var lista = NomesAlunos.LerLista(TxtLista.Text);
        var comMatricula = lista.Count(a => a.Matricula.Length > 0);
        TxtResumo.Text = lista.Count == 0
            ? "Nenhum aluno na lista: o nome será o texto lido na folha, corrigido."
            : $"{lista.Count} aluno(s)" + (comMatricula > 0 ? $", {comMatricula} com matrícula" : ", sem matrícula") + ".";
    }

    void BtnImportar_Click(object sender, RoutedEventArgs e)
    {
        var dialogo = new OpenFileDialog
        {
            Title = "Lista da turma",
            Filter = "Listas (*.txt;*.csv)|*.txt;*.csv|Todos os arquivos|*.*",
        };
        if (dialogo.ShowDialog(this) != true) return;
        try
        {
            var bytes = File.ReadAllBytes(dialogo.FileName);
            // Planilhas exportadas pelo Excel em português costumam vir em Windows-1252.
            string texto;
            try { texto = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
            catch (DecoderFallbackException) { texto = Encoding.Latin1.GetString(bytes); }
            var lidos = NomesAlunos.LerLista(texto);
            if (lidos.Count == 0)
            {
                MessageBox.Show(this, "Não encontrei nomes nesse arquivo.", "Lista da turma", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var atual = TxtLista.Text.TrimEnd();
            TxtLista.Text = (atual.Length > 0 ? atual + Environment.NewLine : "") +
                string.Join(Environment.NewLine, lidos.Select(a => a.Matricula.Length > 0 ? $"{a.Matricula}; {a.Nome}" : a.Nome));
        }
        catch (IOException ex)
        {
            MessageBox.Show(this, "Não foi possível ler o arquivo:\n" + ex.Message, "Erro", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void BtnLimpar_Click(object sender, RoutedEventArgs e) => TxtLista.Clear();

    void BtnSalvar_Click(object sender, RoutedEventArgs e)
    {
        Alunos = NomesAlunos.LerLista(TxtLista.Text);
        DialogResult = true;
    }
}
