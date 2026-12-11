namespace NotaCerta.Core.Importacao;

/// <summary>Uma leitura do OCR para a linha do nome (o leitor tenta mais de uma versão da imagem).</summary>
public sealed record LeituraOcrNome(string Texto, double Confianca, string Variante);
