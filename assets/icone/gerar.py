"""Gera os ícones do NotaCerta a partir dos SVGs desta pasta.

Uso (na raiz do repositório):
    python assets/icone/gerar.py

Precisa do Pillow (pip install pillow) e do Google Chrome ou do Microsoft Edge,
que desenham os SVGs exatamente como um navegador.

Saídas:
    src/NotaCerta.App/NotaCerta.ico            ícone do app do PC (16 a 256 px)
    src/NotaCerta.Web/wwwroot/favicon.ico      ícone da aba do navegador
    src/NotaCerta.Web/wwwroot/favicon.svg
    src/NotaCerta.Web/wwwroot/icon-192.png     ícones do app instalado (PWA)
    src/NotaCerta.Web/wwwroot/icon-512.png
    src/NotaCerta.Web/wwwroot/icon-maskable-192.png
    src/NotaCerta.Web/wwwroot/icon-maskable-512.png
    src/NotaCerta.Web/wwwroot/apple-touch-icon.png   (iPhone, 180 px)
"""
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image

AQUI = Path(__file__).resolve().parent
RAIZ = AQUI.parent.parent
APP = RAIZ / "src" / "NotaCerta.App"
WEB = RAIZ / "src" / "NotaCerta.Web" / "wwwroot"
LADO = 1024  # renderiza grande e reduz, para as bordas ficarem suaves


def navegador() -> str:
    candidatos = [
        os.environ.get("NAVEGADOR", ""),
        r"C:\Program Files\Google\Chrome\Application\chrome.exe",
        r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
        r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        shutil.which("msedge") or "",
        shutil.which("chrome") or "",
        shutil.which("chromium") or "",
    ]
    for c in candidatos:
        if c and Path(c).exists():
            return c
    sys.exit("Edge ou Chrome não encontrado (defina NAVEGADOR com o caminho).")


def renderizar(svg: Path, pasta: Path) -> Image.Image:
    html = pasta / (svg.stem + ".html")
    png = pasta / (svg.stem + ".png")
    html.write_text(
        "<!doctype html><html><head><style>html,body{margin:0;background:transparent}"
        f"img{{display:block;width:{LADO}px;height:{LADO}px}}</style></head>"
        f"<body><img src=\"{svg.as_uri()}\"></body></html>",
        encoding="utf-8",
    )
    subprocess.run(
        [
            navegador(),
            "--headless=new",
            "--disable-gpu",
            "--hide-scrollbars",
            "--force-device-scale-factor=1",
            "--default-background-color=00000000",
            f"--window-size={LADO},{LADO}",
            f"--user-data-dir={pasta / 'perfil'}",
            f"--screenshot={png}",
            html.as_uri(),
        ],
        check=True,
        capture_output=True,
        timeout=120,
    )
    img = Image.open(png).convert("RGBA")
    if img.size != (LADO, LADO):
        sys.exit(f"{svg.name}: o navegador devolveu {img.size}, esperado {LADO}x{LADO}.")
    return img


def reduzir(img: Image.Image, lado: int) -> Image.Image:
    return img.resize((lado, lado), Image.LANCZOS)


def main() -> None:
    with tempfile.TemporaryDirectory() as tmp:
        pasta = Path(tmp)
        normal = renderizar(AQUI / "notacerta.svg", pasta)
        pequeno = renderizar(AQUI / "notacerta-pequeno.svg", pasta)
        maskable = renderizar(AQUI / "notacerta-maskable.svg", pasta)

    def icone(lado: int) -> Image.Image:
        # Até 32 px a versão simplificada é mais legível.
        return reduzir(pequeno if lado <= 32 else normal, lado)

    # App do PC: todos os tamanhos que o Windows usa (barra de tarefas, Explorer, Alt+Tab).
    tamanhos_pc = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
    imagens = [icone(t) for t in tamanhos_pc]
    imagens[-1].save(APP / "NotaCerta.ico", format="ICO",
                     sizes=[(t, t) for t in tamanhos_pc], append_images=imagens[:-1])

    # Site.
    tamanhos_fav = [16, 32, 48]
    fav = [icone(t) for t in tamanhos_fav]
    fav[-1].save(WEB / "favicon.ico", format="ICO",
                 sizes=[(t, t) for t in tamanhos_fav], append_images=fav[:-1])
    shutil.copyfile(AQUI / "notacerta-pequeno.svg", WEB / "favicon.svg")
    for lado in (192, 512):
        icone(lado).save(WEB / f"icon-{lado}.png", optimize=True)
        reduzir(maskable, lado).convert("RGB").save(WEB / f"icon-maskable-{lado}.png", optimize=True)
    # O iPhone não aceita transparência: usa o fundo inteiro e arredonda sozinho.
    reduzir(maskable, 180).convert("RGB").save(WEB / "apple-touch-icon.png", optimize=True)

    print("Ícones gerados.")


if __name__ == "__main__":
    main()
