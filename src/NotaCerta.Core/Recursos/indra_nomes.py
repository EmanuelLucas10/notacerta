"""Leitor de nomes do NotaCerta: fica aberto e lê recortes da linha do nome com o Indra OCR.

Protocolo (uma linha JSON por pedido, em UTF-8):
  entrada: {"id": 1, "img": "C:\\...\\nome.png"}
  saída:   {"id": 1, "leituras": [{"texto": "...", "conf": 0.97, "variante": "limpa"}, ...]}
Na partida escreve {"pronto": true} (ou {"erro": "..."}) depois de carregar os modelos.
"""
import json
import sys

sys.stdout.reconfigure(encoding="utf-8")
sys.stdin.reconfigure(encoding="utf-8")


def responder(obj):
    sys.stdout.write(json.dumps(obj, ensure_ascii=False) + "\n")
    sys.stdout.flush()


try:
    import cv2
    import numpy as np
    import indra_ocr
    from indra_ocr.pipeline import OrtOCR

    ocr = OrtOCR(indra_ocr.model_dir(None, math=False), threads=2)
except Exception as e:  # noqa: BLE001 - qualquer falha de carga vai para o app
    responder({"erro": f"{type(e).__name__}: {e}"})
    sys.exit(1)

PAPEL = 245


def sem_linhas(g):
    """Apaga linhas impressas horizontais (a linha do nome) pela faixa inteira, inclusive a borda
    borrada, mas preserva as colunas em que um traço de letra atravessa a linha."""
    g = g.copy()
    papel = float(np.percentile(g, 85))
    escuro = g < papel * 0.6
    h = g.shape[0]
    linhas = np.where(escuro.mean(axis=1) > 0.45)[0]
    if len(linhas) == 0:
        return g
    # agrupa linhas de pixels consecutivas em faixas
    faixas, ini = [], linhas[0]
    for a, b in zip(linhas, linhas[1:]):
        if b - a > 1:
            faixas.append((ini, a))
            ini = b
    faixas.append((ini, linhas[-1]))
    for a, b in faixas:
        folga = max(2, (b - a + 1) // 2 + 1)
        y0, y1 = max(0, a - folga), min(h - 1, b + folga)
        fora = max(2, folga)
        acima = escuro[max(0, y0 - fora)] if y0 - fora >= 0 else np.zeros(g.shape[1], bool)
        abaixo = escuro[min(h - 1, y1 + fora)] if y1 + fora < h else np.zeros(g.shape[1], bool)
        # um traço que cruza costuma passar um pouco para os lados também: alarga a proteção
        manter = cv2.dilate((acima | abaixo).astype(np.uint8)[None, :], np.ones((1, 5), np.uint8))[0].astype(bool)
        g[y0:y1 + 1, ~manter] = int(papel)
    return g


def caixa_da_escrita(g):
    """Retângulo da tinta (sem a linha impressa e sem pontinhos soltos), ou None."""
    papel = float(np.percentile(g, 85))
    escuro = (g < papel * 0.6).astype(np.uint8)
    n, rotulos, stats, _ = cv2.connectedComponentsWithStats(escuro, connectivity=8)
    grandes = [i for i in range(1, n) if stats[i, cv2.CC_STAT_AREA] >= 12]
    if not grandes:
        return None
    ys, xs = np.where(np.isin(rotulos, grandes))
    return xs.min(), xs.max(), ys.min(), ys.max()


def recortar_em(g, caixa):
    """Recorta a imagem original em volta da escrita, com margem proporcional à altura dela."""
    x0, x1, y0, y1 = caixa
    m = int((y1 - y0) * 0.35) + 10
    c = g[max(0, y0 - m): y1 + m + 1, max(0, x0 - m): x1 + m + 1]
    papel = int(np.percentile(g, 85))
    return cv2.copyMakeBorder(c, m, m, m, m, cv2.BORDER_CONSTANT, value=papel)


def realcar(g):
    """Estica o contraste (papel → branco, tinta → preto) para fotos lavadas ou com caneta clara."""
    claro = float(np.percentile(g, 90))
    escuro = float(np.percentile(g, 1))
    if claro - escuro < 20:
        return g
    r = (g.astype(np.float32) - escuro) * (255.0 / (claro - escuro))
    return np.clip(r, 0, 255).astype(np.uint8)


def ler(g):
    caixas = ocr.detect(g)
    if len(caixas) == 0:
        return "", 0.0
    # O nome é uma linha só: fica a caixa mais larga e as que estão na mesma faixa e têm altura
    # parecida. Pedaços soltos (sobras da linha impressa, pontos, riscos) ficam de fora.
    larg = caixas[:, 2] - caixas[:, 0]
    alt = caixas[:, 3] - caixas[:, 1]
    p = int(np.argmax(larg))
    y0, y1, hp = caixas[p, 1], caixas[p, 3], alt[p]
    sobrepoe = np.minimum(caixas[:, 3], y1) - np.maximum(caixas[:, 1], y0)
    manter = (sobrepoe >= 0.5 * np.minimum(alt, hp)) & (alt >= 0.55 * hp)
    caixas = caixas[manter]
    caixas = caixas[np.argsort(caixas[:, 0])]
    lidos = ocr.recognize(g, caixas)
    partes = [(t, c, (b[2] - b[0])) for (t, c, _), b in zip(lidos, caixas) if t and t.strip()]
    if not partes:
        return "", 0.0
    texto = " ".join(t.strip() for t, _, _ in partes)
    # confiança média ponderada pela largura de cada pedaço
    peso = sum(w for _, _, w in partes) or 1.0
    conf = sum(c * w for _, c, w in partes) / peso
    return texto, float(conf)


responder({"pronto": True})

for linha in sys.stdin:
    linha = linha.strip().lstrip("﻿")
    if not linha:
        continue
    try:
        pedido = json.loads(linha)
    except json.JSONDecodeError as e:
        responder({"id": None, "erro": f"pedido inválido: {e}", "leituras": []})
        continue
    if pedido.get("sair"):
        break
    resposta = {"id": pedido.get("id"), "leituras": []}
    try:
        img = cv2.imread(pedido["img"], cv2.IMREAD_GRAYSCALE)
        if img is None:
            raise ValueError("imagem ilegível")
        # A linha impressa fica na imagem: o Indra lida bem com texto sublinhado, e apagá-la come o pé
        # das letras apoiadas nela. Ela só é ignorada para decidir onde está a escrita.
        # Recortar em volta da escrita piorou nos testes (o Indra inventa letras nas pontas da linha
        # cortada); as variações são da imagem inteira, só para ter leituras independentes para comparar.
        variantes = [
            ("original", img),
            ("realcada", realcar(img)),
            ("menor", cv2.resize(img, None, fx=0.7, fy=0.7, interpolation=cv2.INTER_AREA)),
        ]
        for nome, g in variantes:
            texto, conf = ler(g)
            resposta["leituras"].append({"texto": texto, "conf": round(conf, 4), "variante": nome})
    except Exception as e:  # noqa: BLE001
        resposta["erro"] = f"{type(e).__name__}: {e}"
    responder(resposta)
