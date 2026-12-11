using System.Windows;
using NotaCerta.Core;

namespace NotaCerta;

/// <summary>Pergunta em qual disciplina (e conteúdo) guardar todas as questões da prova no banco.</summary>
public partial class EnviarAoBancoWindow : Window
{
    readonly BancoQuestoes _banco;

    public string Disciplina => CmbDisciplina.Text.Trim();
    public string Conteudo => CmbConteudo.Text.Trim();
    /// <summary>Só classificar as questões que ainda não têm disciplina; as outras mantêm a sua.</summary>
    public bool SoAsSemDisciplina => ChkSoSem.IsChecked == true;

    public EnviarAoBancoWindow(BancoQuestoes banco, IReadOnlyList<Questao> prova, string sugestao)
    {
        InitializeComponent();
        _banco = banco;
        TxtTitulo.Text = $"Adicionar as {prova.Count} questões da prova ao banco";

        // Disciplinas do banco e as que as questões já têm.
        var disciplinas = banco.Disciplinas()
            .Concat(prova.Select(q => q.Disciplina.Trim()).Where(d => d.Length > 0))
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        CmbDisciplina.ItemsSource = disciplinas;
        // Sugestão: a disciplina que a maioria das questões já tem.
        CmbDisciplina.Text = prova.Select(q => q.Disciplina.Trim()).Where(d => d.Length > 0)
            .GroupBy(d => d, StringComparer.CurrentCultureIgnoreCase).OrderByDescending(g => g.Count())
            .Select(g => g.Key).FirstOrDefault() ?? sugestao;

        var comDisciplina = prova.Count(q => q.Disciplina.Trim().Length > 0);
        TxtSoSem.Text = comDisciplina == 0
            ? "Só nas questões sem disciplina (nenhuma tem ainda)"
            : $"Manter a disciplina das {comDisciplina} questão(ões) que já têm uma; usar esta só nas outras";
        ChkSoSem.IsEnabled = comDisciplina > 0;
    }

    void CmbConteudo_DropDownOpened(object? sender, EventArgs e)
    {
        var atual = CmbConteudo.Text;
        CmbConteudo.ItemsSource = _banco.Conteudos(Disciplina.Length > 0 ? Disciplina : null);
        CmbConteudo.Text = atual;
    }

    void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (Disciplina.Length == 0)
        {
            TxtErro.Visibility = Visibility.Visible;
            CmbDisciplina.Focus();
            return;
        }
        DialogResult = true;
    }
}
