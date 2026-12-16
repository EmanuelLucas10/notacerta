using System.IO;
using System.Security.Cryptography;

namespace NotaCerta.Tests;

public sealed class AtualizadorTests : IDisposable
{
    readonly string _pasta = Directory.CreateTempSubdirectory("notacerta-atualizador-").FullName;
    string Exe => Path.Combine(_pasta, "NotaCerta.exe");

    public void Dispose() => Directory.Delete(_pasta, recursive: true);

    static string Json(string tag = "v3.1.0", string nome = "NotaCerta.exe", string host = "github.com", string digest = "\"sha256:ab12\"") =>
        $$"""{"tag_name":"{{tag}}","assets":[{"name":"{{nome}}","size":42,"browser_download_url":"https://{{host}}/x/NotaCerta.exe","digest":{{digest}}}]}""";

    [Fact]
    public void Interpreta_a_release_do_GitHub()
    {
        var v = Atualizador.Interpretar(Json());
        Assert.Equal(new Version(3, 1, 0), v.Versao);
        Assert.Equal(42, v.Tamanho);
        Assert.Equal("ab12", v.Sha256);
    }

    [Theory]
    [InlineData("v3.10.0", "v3.9.0")]
    [InlineData("v4.0", "v3.9.9")]
    public void Compara_versoes_por_numero(string maior, string menor) =>
        Assert.True(Atualizador.Interpretar(Json(maior)).Versao > Atualizador.Interpretar(Json(menor)).Versao);

    [Fact]
    public void Versao_com_dois_numeros_vale_o_mesmo_que_com_zero() =>
        Assert.Equal(Atualizador.Interpretar(Json("v3.1")).Versao, Atualizador.Interpretar(Json("v3.1.0")).Versao);

    [Fact]
    public void Recusa_release_sem_exe_sem_resumo_ou_de_outro_endereco()
    {
        Assert.Throws<InvalidDataException>(() => Atualizador.Interpretar(Json(nome: "outro.zip")));
        Assert.Throws<InvalidDataException>(() => Atualizador.Interpretar(Json(digest: "null")));
        Assert.Throws<InvalidDataException>(() => Atualizador.Interpretar(Json(host: "exemplo.com")));
        Assert.Throws<InvalidDataException>(() => Atualizador.Interpretar(Json(tag: "teste")));
    }

    [Fact]
    public async Task Confere_o_arquivo_baixado()
    {
        File.WriteAllText(Exe, "conteúdo");
        var bytes = File.ReadAllBytes(Exe);
        var certa = new VersaoPublicada(new(3, 1, 0), new("https://github.com/x"), bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
        await Atualizador.ConferirAsync(Exe, certa);
        await Assert.ThrowsAsync<InvalidDataException>(() => Atualizador.ConferirAsync(Exe, certa with { Sha256 = new string('0', 64) }));
        await Assert.ThrowsAsync<InvalidDataException>(() => Atualizador.ConferirAsync(Exe, certa with { Tamanho = 1 }));
    }

    [Fact]
    public void Troca_e_desfaz()
    {
        File.WriteAllText(Exe, "antigo");
        File.WriteAllText(Exe + ".novo", "novo");
        Atualizador.Substituir(Exe, Exe + ".novo");
        Assert.Equal("novo", File.ReadAllText(Exe));
        Atualizador.Desfazer(Exe);
        Assert.Equal("antigo", File.ReadAllText(Exe));
    }

    [Fact]
    public void Se_a_troca_falha_o_exe_antigo_volta()
    {
        File.WriteAllText(Exe, "antigo");
        Assert.ThrowsAny<IOException>(() => Atualizador.Substituir(Exe, Exe + ".novo"));
        Assert.Equal("antigo", File.ReadAllText(Exe));
    }
}
