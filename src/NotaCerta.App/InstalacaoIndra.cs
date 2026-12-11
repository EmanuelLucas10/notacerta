using System.Windows;
using NotaCerta.Core.Importacao;

namespace NotaCerta;

/// <summary>Instala o Indra OCR depois de perguntar (usado na importação e na correção).</summary>
public static class InstalacaoIndra
{
    /// <summary>Devolve true se ficou instalado. <paramref name="status"/> recebe (mensagem, éErro).</summary>
    public static async Task<bool> InstalarAsync(Window dono, Action<string, bool> status)
    {
        status("Procurando o Python…", false);
        try
        {
            var python = await MotorIndra.AcharPythonAsync();
            if (python is null)
            {
                MessageBox.Show(dono,
                    "O Indra OCR precisa do Python 3.10 ou mais novo (a versão comum, não a “free-threaded”).\n\n" +
                    "Instale pelo site python.org ou pela Microsoft Store e tente de novo.",
                    "Python não encontrado", MessageBoxButton.OK, MessageBoxImage.Information);
                status("Python não encontrado.", true);
                return false;
            }
            var r = MessageBox.Show(dono,
                $"Vou criar um ambiente Python só do NotaCerta em:\n{MotorIndra.PastaAmbiente}\n\n" +
                "e instalar o pacote indra-ocr (via pip). Na primeira leitura ele ainda baixa cerca de 76 MB de modelos.\n\nContinuar?",
                "Instalar o Indra OCR", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) { status("Instalação cancelada.", false); return false; }

            await MotorIndra.InstalarAsync(python, new Progress<string>(s => status(s, false)), CancellationToken.None);
            status("✓ Indra OCR instalado.", false);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            status(ex.Message, true);
            return false;
        }
    }
}
