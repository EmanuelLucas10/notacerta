using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace NotaCerta;

/// <summary>
/// Converte .docx/.doc/.odt/.rtf em PDF usando o que estiver instalado: primeiro o Microsoft Word
/// (automação COM, invisível), depois o LibreOffice (modo sem janela). Serve só para mostrar as
/// páginas na hora de recortar o cabeçalho; o texto das questões é lido direto do arquivo.
/// </summary>
public static class ConversorDocumento
{
    static readonly TimeSpan Limite = TimeSpan.FromSeconds(90);

    /// <summary>Caminho de um PDF temporário (quem chama apaga) ou null se não houver conversor.</summary>
    public static async Task<string?> ParaPdfAsync(string caminho)
    {
        var origem = Path.GetFullPath(caminho);
        var pasta = Path.Combine(Path.GetTempPath(), "NotaCerta", "conv-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(pasta);

        var pdf = await PeloWordAsync(origem, Path.Combine(pasta, "documento.pdf"));
        pdf ??= await PeloLibreOfficeAsync(origem, pasta);
        return pdf;
    }

    static Task<string?> PeloWordAsync(string origem, string destino)
    {
        var tipo = Type.GetTypeFromProgID("Word.Application");
        if (tipo is null) return Task.FromResult<string?>(null);

        var tcs = new TaskCompletionSource<string?>();
        // A automação do Office precisa de uma thread STA própria.
        var t = new Thread(() =>
        {
            dynamic? word = null;
            dynamic? doc = null;
            try
            {
                word = Activator.CreateInstance(tipo)!;
                word.Visible = false;
                word.DisplayAlerts = 0; // wdAlertsNone
                // Open(FileName, ConfirmConversions, ReadOnly, AddToRecentFiles)
                doc = word.Documents.Open(origem, false, true, false);
                doc.ExportAsFixedFormat(destino, 17); // wdExportFormatPDF
                tcs.TrySetResult(File.Exists(destino) ? destino : null);
            }
            catch (Exception ex) when (ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                           or InvalidOperationException or UnauthorizedAccessException or IOException)
            {
                tcs.TrySetResult(null);
            }
            finally
            {
                try { doc?.Close(0); } catch (COMException) { }
                try { word?.Quit(0); } catch (COMException) { }
                if (doc is not null) Marshal.FinalReleaseComObject(doc);
                if (word is not null) Marshal.FinalReleaseComObject(word);
            }
        }) { IsBackground = true, Name = "NotaCerta-Word" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return Task.WhenAny(tcs.Task, Task.Delay(Limite)).ContinueWith(w => w.Result == tcs.Task ? tcs.Task.Result : null);
    }

    static async Task<string?> PeloLibreOfficeAsync(string origem, string pasta)
    {
        var soffice = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LibreOffice", "program", "soffice.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LibreOffice", "program", "soffice.exe"),
        }.FirstOrDefault(File.Exists);
        if (soffice is null) return null;

        // Perfil próprio: não briga com um LibreOffice que o usuário já tenha aberto.
        var perfil = new Uri(Path.Combine(pasta, "perfil")).AbsoluteUri;
        var psi = new ProcessStartInfo(soffice)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in new[] { $"-env:UserInstallation={perfil}", "--headless", "--norestore", "--convert-to", "pdf", "--outdir", pasta, origem })
            psi.ArgumentList.Add(a);

        try
        {
            using var p = Process.Start(psi);
            if (p is null) return null;
            using var cts = new CancellationTokenSource(Limite);
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                return null;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
        var pdf = Path.Combine(pasta, Path.GetFileNameWithoutExtension(origem) + ".pdf");
        return File.Exists(pdf) ? pdf : null;
    }
}
