"use strict";
// Parte do site que precisa do navegador: câmera, captura dos quadros em tons de cinza, WebCrypto,
// desenho e download. Toda a leitura e a correção acontecem no C# (o mesmo código do app de computador),
// e nada sai deste aparelho.
window.nc = (() => {
  const LADO_QUADRO = 1600;   // quadros da câmera ao vivo
  const LADO_FOTO = 2200;     // fotos escolhidas
  const PAUSA = 100;          // ms entre o fim de uma leitura e o próximo quadro
  // Mais contraste separa os quadrados pretos e as bolinhas do papel (o C# ainda corrige sombra e pouca luz).
  const FILTRO = "contrast(1.4) brightness(1.05)";

  let stream = null, video = null, contorno = null, avisoEl = null, motor = null;
  let rodando = false, geracao = 0, wakeLock = null, retomar = false;
  const esperar = ms => new Promise(r => setTimeout(r, ms));

  // ---------------- imagem ----------------

  function cinza(canvas) {
    const g = canvas.getContext("2d", { willReadFrequently: true });
    const d = g.getImageData(0, 0, canvas.width, canvas.height).data;
    const n = canvas.width * canvas.height, px = new Uint8Array(n);
    for (let i = 0, j = 0; i < n; i++, j += 4) px[i] = (d[j] * 77 + d[j + 1] * 150 + d[j + 2] * 29) >> 8;
    return px;
  }

  function desenharReduzido(origem, w, h, maiorLado, realcar) {
    const k = Math.min(1, maiorLado / Math.max(w, h));
    const c = document.createElement("canvas");
    c.width = Math.max(1, Math.round(w * k)); c.height = Math.max(1, Math.round(h * k));
    const g = c.getContext("2d", { willReadFrequently: true });
    if (realcar && "filter" in g) g.filter = FILTRO;
    g.drawImage(origem, 0, 0, c.width, c.height);
    return c;
  }

  // ---------------- câmera ----------------

  async function ligarCamera(v, c, a) {
    video = v; contorno = c; avisoEl = a;
    if (stream && stream.getVideoTracks().some(t => t.readyState === "live")) {
      if (video.srcObject !== stream) { video.srcObject = stream; try { await video.play(); } catch { } }
      return { ok: true, lanterna: temLanterna() };
    }
    if (!window.isSecureContext || !navigator.mediaDevices?.getUserMedia)
      return { ok: false, erro: "Este navegador não libera a câmera nesta página." };
    aviso("Ligando a câmera…");
    try {
      stream = await navigator.mediaDevices.getUserMedia({
        audio: false,
        video: { facingMode: { ideal: "environment" }, width: { ideal: 1920 }, height: { ideal: 1080 } },
      });
    } catch (e) {
      stream = null;
      return { ok: false, erro: e && e.name === "NotAllowedError" ? "Permissão da câmera negada." : "Câmera indisponível." };
    }
    video.srcObject = stream;
    try { await video.play(); } catch { }
    const trilha = stream.getVideoTracks()[0];
    try {
      const cap = trilha.getCapabilities?.();
      if (cap?.focusMode?.includes("continuous")) await trilha.applyConstraints({ advanced: [{ focusMode: "continuous" }] });
    } catch { }
    await realcarNaCamera(trilha);
    manterTelaLigada();
    return { ok: true, lanterna: temLanterna() };
  }

  function temLanterna() {
    try { return !!stream?.getVideoTracks()[0]?.getCapabilities?.()?.torch; } catch { return false; }
  }

  // Pede à própria câmera mais contraste e nitidez, quando o aparelho deixa (Chrome no Android costuma deixar).
  async function realcarNaCamera(trilha) {
    let cap;
    try { cap = trilha.getCapabilities?.(); } catch { }
    if (!cap) return;
    const faixa = (c, f) => c && typeof c.max === "number" && c.max > c.min ? c.min + (c.max - c.min) * f : null;
    const ajustes = [];
    const contraste = faixa(cap.contrast, 0.75); if (contraste !== null) ajustes.push({ contrast: contraste });
    const nitidez = faixa(cap.sharpness, 0.8); if (nitidez !== null) ajustes.push({ sharpness: nitidez });
    if (cap.exposureMode?.includes("continuous")) ajustes.push({ exposureMode: "continuous" });
    if (cap.whiteBalanceMode?.includes("continuous")) ajustes.push({ whiteBalanceMode: "continuous" });
    for (const a of ajustes) { try { await trilha.applyConstraints({ advanced: [a] }); } catch { } }
  }

  async function manterTelaLigada() {
    try {
      if (!wakeLock && navigator.wakeLock) {
        wakeLock = await navigator.wakeLock.request("screen");
        wakeLock.addEventListener("release", () => wakeLock = null);
      }
    } catch { }
  }

  function desligarCamera() {
    parar();
    stream?.getTracks().forEach(t => t.stop());
    stream = null;
    try { wakeLock?.release(); } catch { }
    wakeLock = null;
  }

  async function lanterna(ligar) {
    const t = stream?.getVideoTracks()[0];
    if (!t) return false;
    try { await t.applyConstraints({ advanced: [{ torch: ligar }] }); return true; } catch { return false; }
  }

  // ---------------- laço da câmera ao vivo ----------------

  function iniciar(ref) {
    motor = ref;
    parar();
    rodando = true;
    laco(geracao);
  }

  function parar() { rodando = false; geracao++; }   // a geração impede dois laços ao mesmo tempo

  async function laco(g) {
    const ativo = () => rodando && g === geracao;
    while (ativo()) {
      if (!video?.videoWidth) { await esperar(200); continue; }
      const c = desenharReduzido(video, video.videoWidth, video.videoHeight, LADO_QUADRO, true);
      const px = cinza(c);
      let r;
      try {
        r = await motor.invokeMethodAsync("Quadro", px, c.width, c.height);
      } catch (e) {
        console.error(e);
        aviso("Erro na leitura. Tentando de novo…", "alerta");
        await esperar(1000);
        continue;
      }
      if (!ativo()) break;
      desenhar(r.cantos, r.estado);
      aviso(r.mensagem, r.tipo);
      if (r.parar) { rodando = false; break; }
      await esperar(PAUSA);
    }
  }

  // Contorno dos 4 quadrados sobre o vídeo (que usa object-fit: cover).
  function desenhar(cantos, estado) {
    if (!contorno) return;
    const dpr = window.devicePixelRatio || 1;
    const W = contorno.clientWidth, H = contorno.clientHeight;
    contorno.width = W * dpr; contorno.height = H * dpr;
    const g = contorno.getContext("2d");
    g.setTransform(dpr, 0, 0, dpr, 0, 0);
    g.clearRect(0, 0, W, H);
    if (!cantos || cantos.length !== 8 || !video?.videoWidth) return;
    const vw = video.videoWidth, vh = video.videoHeight;
    const s = Math.max(W / vw, H / vh), ox = (W - vw * s) / 2, oy = (H - vh * s) / 2;
    g.beginPath();
    for (let i = 0; i < 4; i++) {
      const x = ox + cantos[2 * i] * vw * s, y = oy + cantos[2 * i + 1] * vh * s;
      i ? g.lineTo(x, y) : g.moveTo(x, y);
    }
    g.closePath();
    g.lineWidth = 4;
    g.strokeStyle = estado === "senhaincorreta" || estado === "codigoinvalido" ? "#ff7a6e" : estado === "mesmafolha" ? "#f0b35a" : "#5ccb7d";
    g.fillStyle = "#5ccb7d22";
    g.fill(); g.stroke();
  }

  function aviso(texto, tipo) {
    if (!avisoEl) return;
    avisoEl.querySelector("span").textContent = texto;
    avisoEl.className = "aviso " + (tipo || "");
  }

  document.addEventListener("visibilitychange", () => {
    if (document.hidden) { if (rodando) { parar(); retomar = true; } }
    else if (retomar && motor) { retomar = false; motor.invokeMethodAsync("Retomar"); }
  });

  // ---------------- fotos ----------------

  // Lê as fotos escolhidas, uma de cada vez, e manda cada uma ao C#.
  async function lerFotos(input, ref) {
    const arquivos = [...input.files];
    input.value = "";
    for (let i = 0; i < arquivos.length; i++) {
      const a = arquivos[i];
      let px = null, w = 0, h = 0, erro = null;
      try {
        const bmp = await createImageBitmap(a);
        const c = desenharReduzido(bmp, bmp.width, bmp.height, LADO_FOTO, true);
        bmp.close?.();
        px = cinza(c); w = c.width; h = c.height;
      } catch {
        erro = "Não foi possível abrir a imagem.";
      }
      await ref.invokeMethodAsync("Foto", a.name, i + 1, arquivos.length, px, w, h, erro);
    }
  }

  // ---------------- cripto (WebCrypto) ----------------

  async function pbkdf2(senha, sal, iteracoes, tamanho) {
    const k = await crypto.subtle.importKey("raw", new TextEncoder().encode(senha), "PBKDF2", false, ["deriveBits"]);
    const b = await crypto.subtle.deriveBits({ name: "PBKDF2", hash: "SHA-256", salt: sal, iterations: iteracoes }, k, tamanho * 8);
    return new Uint8Array(b);
  }

  // AES-GCM das provas impressas no formato antigo; null = a etiqueta não bateu (senha errada).
  async function aesGcm(chave, nonce, cifra, etiqueta, aad) {
    try {
      const k = await crypto.subtle.importKey("raw", chave, "AES-GCM", false, ["decrypt"]);
      const dados = new Uint8Array(cifra.length + etiqueta.length);
      dados.set(cifra); dados.set(etiqueta, cifra.length);
      const p = await crypto.subtle.decrypt({ name: "AES-GCM", iv: nonce, additionalData: aad, tagLength: 128 }, k, dados);
      return new Uint8Array(p);
    } catch {
      return null;
    }
  }

  // ---------------- saída ----------------

  function canvasDeCinza(px, w, h) {
    const c = document.createElement("canvas");
    c.width = w; c.height = h;
    const g = c.getContext("2d");
    const img = g.createImageData(w, h);
    for (let i = 0, j = 0; i < px.length; i++, j += 4) { img.data[j] = img.data[j + 1] = img.data[j + 2] = px[i]; img.data[j + 3] = 255; }
    g.putImageData(img, 0, 0);
    return c;
  }

  // Imagem em tons de cinza → JPEG em data URL (recorte do nome guardado com o resultado).
  function jpeg(px, w, h, qualidade) {
    return canvasDeCinza(px, w, h).toDataURL("image/jpeg", qualidade || 0.8);
  }

  // Quadro endireitado com as bolinhas destacadas: círculos = [x, y, r, cor] repetidos (0 verde, 1 vermelho, 2 laranja).
  function quadroAnotado(px, w, h, circulos) {
    const c = canvasDeCinza(px, w, h);
    const g = c.getContext("2d");
    const cores = ["#1ea046", "#d92d20", "#e88a00"];
    g.lineWidth = Math.max(2, w / 330);
    for (let i = 0; i + 3 < circulos.length; i += 4) {
      g.strokeStyle = cores[circulos[i + 3]] || "#1ea046";
      g.beginPath(); g.arc(circulos[i], circulos[i + 1], circulos[i + 2], 0, 2 * Math.PI); g.stroke();
    }
    return c.toDataURL("image/jpeg", 0.85);
  }

  function baixar(nome, texto, tipo) {
    const url = URL.createObjectURL(new Blob([texto], { type: tipo }));
    const a = document.createElement("a");
    a.href = url; a.download = nome;
    document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 2000);
  }

  async function lerTexto(input) {
    const a = input.files?.[0];
    input.value = "";
    if (!a) return null;
    const bytes = new Uint8Array(await a.arrayBuffer());
    try { return new TextDecoder("utf-8", { fatal: true }).decode(bytes); }
    catch { return new TextDecoder("windows-1252").decode(bytes); }
  }

  function vibrar(ms) { try { navigator.vibrate?.(ms); } catch { } }
  function clicar(el) { el?.click(); }
  function focar(el) { setTimeout(() => el?.focus(), 50); }

  return {
    ligarCamera, desligarCamera, lanterna, iniciar, parar, aviso, desenhar, lerFotos,
    pbkdf2, aesGcm, jpeg, quadroAnotado, baixar, lerTexto, vibrar, clicar, focar,
  };
})();
