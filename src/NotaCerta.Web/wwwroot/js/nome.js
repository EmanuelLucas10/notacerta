"use strict";
// Leitura do nome escrito à mão, no próprio aparelho, com o reconhecedor de letra à mão do Indra OCR
// (rec_hw.onnx, de datalab-to/indra-ocr, licença datalab-openrail-m) no ONNX Runtime Web.
// O C# prepara o recorte (sem a linha impressa, na altura que o modelo espera) e decide o nome; aqui só
// roda o modelo e transforma a saída (CTC) em texto. Nada sai do aparelho: só os arquivos do leitor são
// baixados, uma vez, e ficam guardados no navegador para funcionar sem internet.
window.ncNome = (() => {
  const ORT = "https://cdn.jsdelivr.net/npm/onnxruntime-web@1.31.1/dist/";
  const MODELO = "https://huggingface.co/datalab-to/indra-ocr/resolve/a04fa100e778192aa54d040a983983c6d3ee4ce5/";
  const CACHE = "notacerta-leitor-nome-v1";
  const ARQUIVOS = [
    { url: ORT + "ort.wasm.min.js", tamanho: 53796 },
    { url: ORT + "ort-wasm-simd-threaded.mjs", tamanho: 24738 },
    { url: ORT + "ort-wasm-simd-threaded.wasm", tamanho: 14848852 },
    { url: MODELO + "meta.json", tamanho: 212035 },
    { url: MODELO + "rec_hw.onnx", tamanho: 5073807 },
  ];

  let preparo = null;    // Promise do leitor pronto
  let sessao = null, letras = null;
  let ouvinte = null;    // componente avisado do progresso do download

  /** Já está tudo baixado (então a leitura funciona sem internet)? */
  async function guardado() {
    try {
      const c = await caches.open(CACHE);
      for (const a of ARQUIVOS) if (!(await c.match(a.url))) return false;
      return true;
    } catch { return false; }
  }

  async function baixar(c, a, aoAvancar) {
    const r = await fetch(a.url, { mode: "cors" });
    if (!r.ok) throw new Error(`download falhou (${r.status}) em ${a.url.split("/").pop()}`);
    const partes = [];
    const leitor = r.body.getReader();
    for (;;) {
      const { done, value } = await leitor.read();
      if (done) break;
      partes.push(value);
      aoAvancar(value.length);
    }
    const blob = new Blob(partes);
    await c.put(a.url, new Response(blob, { headers: { "Content-Type": r.headers.get("Content-Type") || "application/octet-stream" } }));
    return blob;
  }

  async function arquivos() {
    const c = await caches.open(CACHE);
    const total = ARQUIVOS.reduce((s, a) => s + a.tamanho, 0);
    let feito = 0;
    const avisar = n => { feito += n; ouvinte?.invokeMethodAsync("AoProgredir", Math.min(1, feito / total)).catch(() => { }); };
    const blobs = [];
    for (const a of ARQUIVOS) {
      const r = await c.match(a.url);
      if (r) { const b = await r.blob(); blobs.push(b); avisar(a.tamanho); }
      else blobs.push(await baixar(c, a, avisar));
    }
    return blobs;
  }

  function carregarScript(url) {
    return new Promise((ok, falha) => {
      const s = document.createElement("script");
      s.src = url; s.onload = ok; s.onerror = () => falha(new Error("não carregou o ONNX Runtime"));
      document.head.appendChild(s);
    });
  }

  async function preparar() {
    const [ortJs, ortMjs, ortWasm, meta, modelo] = await arquivos();
    // Os arquivos vêm do cache como blob: o navegador só importa script com o tipo certo.
    const comTipo = (b, tipo) => URL.createObjectURL(new Blob([b], { type: tipo }));
    if (!window.ort) await carregarScript(comTipo(ortJs, "text/javascript"));
    ort.env.wasm.numThreads = 1;      // sem isolamento entre origens não há threads no navegador
    ort.env.wasm.wasmPaths = { mjs: comTipo(ortMjs, "text/javascript"), wasm: comTipo(ortWasm, "application/wasm") };
    letras = JSON.parse(JSON.parse(await meta.text()).vocab).chars;
    sessao = await ort.InferenceSession.create(new Uint8Array(await modelo.arrayBuffer()), { executionProviders: ["wasm"] });
  }

  /** Baixa (na primeira vez) e carrega o leitor. Devolve null se deu certo, ou a mensagem de erro. */
  async function iniciar(ref) {
    if (ref) ouvinte = ref;
    preparo ??= preparar().catch(e => { preparo = null; throw e; });
    try { await preparo; return null; }
    catch (e) { return String(e?.message || e); }
  }

  /**
   * Lê linhas já preparadas pelo C#: cada uma é o mapa de tinta (0 = papel, 255 = tinta) com `altura`
   * linhas e `largura` colunas. Devolve [{ texto, conf }] na mesma ordem.
   */
  async function ler(linhas) {
    if (!sessao) { const e = await iniciar(); if (e) throw new Error(e); }
    const saida = [];
    for (const l of linhas) {
      const W = Math.ceil(Math.max(l.largura, 32) / 8) * 8;
      const x = new Float32Array(l.altura * W);
      const tinta = l.tinta;          // Uint8Array (0..255): o C# manda bytes, bem mais rápido que números
      for (let y = 0; y < l.altura; y++)
        for (let i = 0, o = y * W, p = y * l.largura; i < l.largura; i++) x[o + i] = tinta[p + i] / 255;
      const r = await sessao.run({
        x: new ort.Tensor("float32", x, [1, 1, l.altura, W]),
        widths: new ort.Tensor("int64", BigInt64Array.from([BigInt(l.largura)]), [1]),
      }, ["ids", "lengths", "logits"]);
      saida.push(decodificar(r.ids.data, Number(r.lengths.data[0]), r.logits.data, r.logits.dims[2]));
    }
    return saida;
  }

  /** CTC guloso: junta repetidos, tira o "branco"; confiança = média da probabilidade de cada letra. */
  function decodificar(ids, n, logits, V) {
    let texto = "", soma = 0, k = 0, anterior = -1;
    for (let t = 0; t < n; t++) {
      const id = Number(ids[t]);
      if (id !== 0 && id !== anterior) {
        if (id <= letras.length) texto += letras[id - 1];
        let max = -Infinity;
        for (let v = 0; v < V; v++) max = Math.max(max, logits[t * V + v]);
        let s = 0;
        for (let v = 0; v < V; v++) s += Math.exp(logits[t * V + v] - max);
        soma += 1 / s; k++;
      }
      anterior = id;
    }
    return { texto: texto.split(/\s+/).filter(Boolean).join(" "), conf: k ? soma / k : 0 };
  }

  function esquecer() { ouvinte = null; }

  return { guardado, iniciar, ler, esquecer };
})();
