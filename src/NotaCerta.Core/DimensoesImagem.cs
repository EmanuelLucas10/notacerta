namespace NotaCerta.Core;

/// <summary>Lê largura e altura de um PNG ou JPEG pelo cabeçalho, sem decodificar a imagem.</summary>
public static class DimensoesImagem
{
    public static (int Largura, int Altura)? Ler(byte[] dados)
    {
        if (dados.Length >= 24 && dados[0] == 0x89 && dados[1] == 'P' && dados[2] == 'N' && dados[3] == 'G')
        {
            int w = dados[16] << 24 | dados[17] << 16 | dados[18] << 8 | dados[19];
            int h = dados[20] << 24 | dados[21] << 16 | dados[22] << 8 | dados[23];
            return w > 0 && h > 0 ? (w, h) : null;
        }

        if (dados.Length >= 4 && dados[0] == 0xFF && dados[1] == 0xD8)
        {
            int p = 2;
            while (p + 9 < dados.Length)
            {
                if (dados[p] != 0xFF) { p++; continue; }
                var marcador = dados[p + 1];
                if (marcador == 0xFF) { p++; continue; }
                if (marcador is 0xD8 or 0x01 || marcador is >= 0xD0 and <= 0xD7) { p += 2; continue; }
                int tamanho = dados[p + 2] << 8 | dados[p + 3];
                // SOF0..SOF15, exceto DHT (C4), JPG (C8) e DAC (CC), trazem as dimensões.
                if (marcador is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
                {
                    int h = dados[p + 5] << 8 | dados[p + 6];
                    int w = dados[p + 7] << 8 | dados[p + 8];
                    return w > 0 && h > 0 ? (w, h) : null;
                }
                if (tamanho < 2) return null;
                p += 2 + tamanho;
            }
        }
        return null;
    }
}
