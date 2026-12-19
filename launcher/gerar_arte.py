"""Gera os recursos do launcher a partir da arte do site (pasta ../arte-origem).

  Recursos/fundo.jpg        fundo da janela (bg-home do site)
  Recursos/velaris.ico      ícone (sigilo do site sobre azul-noite), 16 a 256 px
  Recursos/*.ttf            Cinzel e Inter em TTF estático, com nome de família próprio
                            (o Windows Forms não lê woff2 nem fonte variável)

Precisa de Pillow e fonttools+brotli:  python -m pip install pillow fonttools brotli
Uso: python -I gerar_arte.py
"""
import io
from pathlib import Path

from PIL import Image, ImageDraw

AQUI = Path(__file__).resolve().parent
ORIGEM = AQUI.parent / "arte-origem"
REC = AQUI / "Recursos"

OURO = (212, 175, 112, 255)
OURO_CLARO = (242, 217, 164, 255)
FUNDO = (8, 13, 36, 255)

# Sigilo do site (img/velaris/sigilo.svg, viewBox 52x52), em coordenadas absolutas.
# O mesmo desenho está em Visual.cs.
CONTORNO = [(26, 3), (30, 8), (40, 12), (41, 23), (39, 32), (26, 45), (13, 32), (11, 23), (12, 12), (22, 8)]
LINHAS = [[(15, 14), (26, 9), (37, 14)], [(15, 31), (26, 41), (37, 31)], [(7, 19), (15, 24)], [(45, 19), (37, 24)],
          [(5, 15), (15, 19)], [(47, 15), (37, 19)]]
V = [(14, 15), (24, 15), (21, 17), (26.5, 31), (32, 17), (29, 15), (38, 15), (34.9, 18), (26.1, 37), (25.1, 37), (17, 18)]
ESTRELA1 = [(26, 0), (27.2, 3.3), (30, 4.5), (27.2, 5.5), (26, 9), (24.8, 5.5), (22, 4.5), (24.8, 3.3)]
ESTRELA2 = [(26, 44), (27.3, 47.1), (30, 48), (27.3, 48.9), (26, 52), (24.7, 48.9), (22, 48), (24.7, 47.1)]


def sigilo(tamanho, fundo=True):
    k = 8                                   # supersampling
    S = tamanho * k
    im = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    if fundo:
        r = int(S * 0.22)
        d.rounded_rectangle([0, 0, S - 1, S - 1], r, fill=FUNDO, outline=(212, 175, 112, 110), width=max(k, int(S * 0.02)))
    margem = S * (0.12 if fundo else 0.02)
    esc = (S - 2 * margem) / 52.0

    def p(pts):
        return [(margem + x * esc, margem + y * esc) for x, y in pts]
    traco = max(int(1.6 * esc if tamanho <= 32 else 1.25 * esc), k)
    d.line(p(CONTORNO + CONTORNO[:1]), fill=OURO, width=traco, joint="curve")
    if tamanho >= 32:                        # nos ícones pequenos as linhas finas viram borrão
        for l in LINHAS:
            d.line(p(l), fill=OURO, width=traco, joint="curve")
    d.polygon(p(V), fill=OURO_CLARO)
    d.polygon(p(ESTRELA1), fill=OURO_CLARO)
    d.polygon(p(ESTRELA2), fill=OURO_CLARO)
    return im.resize((tamanho, tamanho), Image.LANCZOS)


def fontes():
    from fontTools.ttLib import TTFont
    from fontTools.varLib import instancer
    for origem, peso, familia in (("cinzel", 600, "Velaris Cinzel"), ("inter", 400, "Velaris Inter"), ("inter", 600, "Velaris Inter Semi")):
        f = TTFont(ORIGEM / f"{origem}-latin.woff2")
        f.flavor = None
        if "fvar" in f:
            f = instancer.instantiateVariableFont(f, {"wght": peso})
        nomes = f["name"]
        for rec in list(nomes.names):
            if rec.nameID in (1, 4, 16, 17, 21, 22, 25):
                nomes.removeNames(nameID=rec.nameID)
        postscript = familia.replace(" ", "") + "-Regular"
        for pid, eid, lid in ((3, 1, 0x409), (1, 0, 0)):
            nomes.setName(familia, 1, pid, eid, lid)
            nomes.setName("Regular", 2, pid, eid, lid)
            nomes.setName(familia, 4, pid, eid, lid)
            nomes.setName(postscript, 6, pid, eid, lid)
        f["OS/2"].usWeightClass = 400
        f["OS/2"].fsSelection = (f["OS/2"].fsSelection & ~0b1100001) | 0b1000000   # REGULAR
        f["head"].macStyle = 0
        destino = REC / (familia.lower().replace(" ", "-") + ".ttf")
        f.save(destino)
        print("fonte", destino.name, destino.stat().st_size)


def main():
    REC.mkdir(exist_ok=True)
    fundo = Image.open(ORIGEM / "bg-home.webp").convert("RGB")
    fundo.save(REC / "fundo.jpg", quality=90, optimize=True, progressive=False)
    print("fundo", fundo.size, (REC / "fundo.jpg").stat().st_size)

    tamanhos = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    imgs = [sigilo(t) for t in tamanhos]
    imgs[-1].save(REC / "velaris.ico", format="ICO", sizes=[(t, t) for t in tamanhos], append_images=imgs[:-1])
    sigilo(512, fundo=False).save(AQUI / "sigilo_512.png")
    sigilo(256).save(AQUI / "icone_256.png")
    print("icone", (REC / "velaris.ico").stat().st_size)
    fontes()


if __name__ == "__main__":
    main()
