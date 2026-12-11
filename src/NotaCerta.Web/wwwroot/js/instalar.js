"use strict";
// Convite para instalar o site como app. Carregado antes do Blazor: o Chrome do Android dispara o
// "beforeinstallprompt" logo depois de abrir a página, e o pedido precisa ser guardado para o botão
// "Instalar agora". O iPhone não tem esse pedido: lá só dá para mostrar o caminho (Compartilhar →
// Adicionar à Tela de Início).
window.ncInstalar = (() => {
  let pedido = null;      // o "beforeinstallprompt" guardado
  let instaladoAgora = false;
  let ouvinte = null;     // o componente do Blazor, avisado quando algo muda

  addEventListener("beforeinstallprompt", e => { e.preventDefault(); pedido = e; avisar(); });
  addEventListener("appinstalled", () => { pedido = null; instaladoAgora = true; avisar(); });

  function avisar() { ouvinte?.invokeMethodAsync("MudouInstalacao").catch(() => { }); }

  function situacao() {
    const ua = navigator.userAgent;
    // O iPad com iPadOS 13+ se apresenta como Mac; o toque denuncia.
    const ios = /iPhone|iPad|iPod/.test(ua) || (/Macintosh/.test(ua) && navigator.maxTouchPoints > 1);
    const android = /Android/.test(ua);
    const instalado = instaladoAgora || navigator.standalone === true
      || matchMedia("(display-mode: standalone)").matches || matchMedia("(display-mode: fullscreen)").matches;
    // Navegadores de dentro de outros apps (Instagram, Facebook, WebView) não instalam.
    const interno = /Instagram|FBAN|FBAV|Line\/|; wv\)/.test(ua);
    let navegador = "chrome";
    if (ios) navegador = /CriOS/.test(ua) ? "chrome" : /FxiOS/.test(ua) ? "firefox" : /EdgiOS/.test(ua) ? "edge" : "safari";
    else if (/SamsungBrowser/.test(ua)) navegador = "samsung";
    else if (/Firefox/.test(ua)) navegador = "firefox";
    else if (/EdgA?\//.test(ua)) navegador = "edge";
    return {
      plataforma: ios ? "ios" : android ? "android" : "outro",
      navegador, instalado, interno,
      ipad: ios && !/iPhone|iPod/.test(ua),
      podePedir: pedido !== null,
      endereco: location.host,
    };
  }

  /** Abre a janela de instalação do navegador. Devolve "accepted", "dismissed" ou "indisponivel". */
  async function pedir() {
    if (!pedido) return "indisponivel";
    const p = pedido;
    pedido = null;              // cada pedido só pode ser usado uma vez
    await p.prompt();
    const { outcome } = await p.userChoice;
    if (outcome === "accepted") instaladoAgora = true;
    return outcome;
  }

  function ouvir(ref) { ouvinte = ref; }
  function esquecer() { ouvinte = null; }

  return { situacao, pedir, ouvir, esquecer };
})();
