using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NotaCerta.Celular;

/// <summary>
/// Consulta DNS mínima por UDP, usada para perguntar direto aos servidores autoritativos do domínio
/// se um nome já existe. Diferente dos resolvedores comuns, eles não guardam respostas negativas,
/// então consultar cedo demais não "envenena" nada.
/// </summary>
public static class DnsDireto
{
    const ushort TipoA = 1, TipoNs = 2;

    /// <summary>Servidores de nome (NS) de um domínio, perguntando a um resolvedor público.</summary>
    public static async Task<List<string>> ServidoresDeNomeAsync(string dominio, CancellationToken ct)
    {
        foreach (var resolvedor in new[] { "1.1.1.1", "8.8.8.8" })
        {
            var resposta = await ConsultarAsync(IPAddress.Parse(resolvedor), dominio, TipoNs, ct);
            if (resposta is null) continue;
            var nomes = LerRespostas(resposta).Where(r => r.Tipo == TipoNs).Select(r => LerNome(resposta, r.InicioDados)).ToList();
            if (nomes.Count > 0) return nomes;
        }
        return [];
    }

    /// <summary>Endereço IPv4 de <paramref name="nome"/> segundo o servidor <paramref name="servidor"/>, ou null se ainda não existe.</summary>
    public static async Task<IPAddress?> EnderecoAsync(IPAddress servidor, string nome, CancellationToken ct)
    {
        var resposta = await ConsultarAsync(servidor, nome, TipoA, ct);
        if (resposta is null) return null;
        var a = LerRespostas(resposta).FirstOrDefault(r => r.Tipo == TipoA && r.Tamanho == 4);
        return a.Tipo == TipoA ? new IPAddress(resposta.AsSpan(a.InicioDados, 4)) : null;
    }

    static async Task<byte[]?> ConsultarAsync(IPAddress servidor, string nome, ushort tipo, CancellationToken ct)
    {
        var id = (ushort)Random.Shared.Next(ushort.MaxValue);
        var pacote = new List<byte> { (byte)(id >> 8), (byte)id, 0x00, 0x00, 0, 1, 0, 0, 0, 0, 0, 0 }; // sem recursão
        foreach (var rotulo in nome.TrimEnd('.').Split('.'))
        {
            var b = Encoding.ASCII.GetBytes(rotulo);
            pacote.Add((byte)b.Length);
            pacote.AddRange(b);
        }
        pacote.AddRange([0, (byte)(tipo >> 8), (byte)tipo, 0, 1]);
        if (tipo == TipoNs) pacote[2] = 0x01; // para o resolvedor público, pedir recursão

        using var udp = new UdpClient(servidor.AddressFamily);
        using var limite = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limite.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            await udp.SendAsync(pacote.ToArray(), new IPEndPoint(servidor, 53), limite.Token);
            var r = await udp.ReceiveAsync(limite.Token);
            var buf = r.Buffer;
            if (buf.Length < 12 || buf[0] != (byte)(id >> 8) || buf[1] != (byte)id) return null;
            return (buf[3] & 0x0F) == 0 ? buf : null; // RCODE 0 = sem erro (3 = nome não existe)
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (SocketException) { return null; }
    }

    static List<(ushort Tipo, int InicioDados, int Tamanho)> LerRespostas(byte[] b)
    {
        int perguntas = b[4] << 8 | b[5], respostas = b[6] << 8 | b[7];
        int p = 12;
        for (int i = 0; i < perguntas; i++) { p = PularNome(b, p) + 4; }
        var lista = new List<(ushort, int, int)>();
        for (int i = 0; i < respostas && p < b.Length; i++)
        {
            p = PularNome(b, p);
            if (p + 10 > b.Length) break;
            var tipo = (ushort)(b[p] << 8 | b[p + 1]);
            var tam = b[p + 8] << 8 | b[p + 9];
            p += 10;
            if (p + tam > b.Length) break;
            lista.Add((tipo, p, tam));
            p += tam;
        }
        return lista;
    }

    static int PularNome(byte[] b, int p)
    {
        while (p < b.Length)
        {
            var len = b[p];
            if (len == 0) return p + 1;
            if ((len & 0xC0) == 0xC0) return p + 2; // ponteiro de compressão
            p += len + 1;
        }
        return p;
    }

    static string LerNome(byte[] b, int p)
    {
        var partes = new List<string>();
        for (int saltos = 0; p < b.Length && saltos < 20;)
        {
            var len = b[p];
            if (len == 0) break;
            if ((len & 0xC0) == 0xC0) { p = (len & 0x3F) << 8 | b[p + 1]; saltos++; continue; }
            partes.Add(Encoding.ASCII.GetString(b, p + 1, len));
            p += len + 1;
        }
        return string.Join('.', partes);
    }
}
