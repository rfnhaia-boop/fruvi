# Gera as imagens usadas nos e-mails (wwwroot/email). Rode na raiz do projeto: python scripts/email-imagens.py
# No envio, o servidor coloca estas fotos dentro da própria mensagem (Emails/InlineImages.cs).
import base64
import glob
import io
import json
import os

from PIL import Image, ImageDraw, ImageFilter

SAIDA = "backend/src/Fruvi.Api/wwwroot/email"
FUNDO = (20, 19, 21)
IMG = json.load(open("assets/images.json", encoding="utf-8-sig"))
PRODUTOS = json.load(open("backend/src/Fruvi.Infrastructure/Persistence/SeedData/products.json", encoding="utf-8-sig"))
if isinstance(PRODUTOS, dict):
    PRODUTOS = PRODUTOS["products"]


def abrir(chave):
    return Image.open(io.BytesIO(base64.b64decode(IMG[chave].split(",", 1)[1])))


def jpg(im, destino, largura):
    im = im.convert("RGB")
    im.thumbnail((largura, largura * 2))
    im.save(destino, "JPEG", quality=82, optimize=True)


def corte(im, destino, largura, altura):
    im = im.convert("RGB")
    escala = max(largura / im.width, altura / im.height)
    im = im.resize((round(im.width * escala), round(im.height * escala)), Image.LANCZOS)
    x, y = (im.width - largura) // 2, (im.height - altura) // 2
    im.crop((x, y, x + largura, y + altura)).save(destino, "JPEG", quality=82, optimize=True)


def topo_senha(destino):
    """Arte única (morangos, brilho, logo e cadeado): assim fica igual em qualquer programa de e-mail."""
    L, A = 960, 760
    arte = Image.new("RGB", (L, A), FUNDO)

    brilho = Image.new("L", (L, A), 0)
    ImageDraw.Draw(brilho).ellipse((150, 120, 810, 680), fill=120)
    arte.paste((150, 8, 12), (0, 0), brilho.filter(ImageFilter.GaussianBlur(110)))

    fruta = abrir("morango").convert("RGB").resize((700, 700), Image.LANCZOS)
    mascara = Image.new("L", fruta.size, 0)
    ImageDraw.Draw(mascara).ellipse((55, 75, 645, 640), fill=255)
    arte.paste(fruta, (130, 40), mascara.filter(ImageFilter.GaussianBlur(45)))

    logo = abrir("wordmarkFruvi").convert("RGBA")
    logo = logo.crop(logo.getbbox())
    logo = logo.resize((230, round(230 * logo.height / logo.width)), Image.LANCZOS)
    arte.paste(logo, ((L - logo.width) // 2, 48), logo)

    # cadeado desenhado 4x maior e reduzido, para a borda ficar lisa
    s = 4
    selo = Image.new("RGBA", (180 * s, 180 * s), (0, 0, 0, 0))
    d = ImageDraw.Draw(selo)
    d.ellipse((0, 0, 180 * s, 180 * s), fill=FUNDO + (255,))
    d.ellipse((14 * s, 14 * s, 166 * s, 166 * s), fill=(229, 9, 11, 255))
    d.arc((64 * s, 46 * s, 116 * s, 106 * s), 180, 360, fill="white", width=10 * s)
    d.rectangle((64 * s, 74 * s, 74 * s, 92 * s), fill="white")
    d.rectangle((106 * s, 74 * s, 116 * s, 92 * s), fill="white")
    d.rounded_rectangle((52 * s, 86 * s, 128 * s, 138 * s), radius=12 * s, fill="white")
    d.ellipse((83 * s, 101 * s, 97 * s, 115 * s), fill=(229, 9, 11, 255))
    d.rectangle((87 * s, 110 * s, 93 * s, 125 * s), fill=(229, 9, 11, 255))
    selo = selo.resize((180, 180), Image.LANCZOS)
    arte.paste(selo, ((L - 180) // 2, A - 184), selo)

    arte.save(destino, "JPEG", quality=86, optimize=True)


os.makedirs(f"{SAIDA}/p", exist_ok=True)
os.makedirs(f"{SAIDA}/av", exist_ok=True)

logo = abrir("wordmarkFruvi").convert("RGBA")
logo.thumbnail((220, 220))
logo.save(f"{SAIDA}/logo.png", optimize=True)

for nome, chave in {"confirmado": "cestaMesh", "rota": "campPrimeira", "entregue": "editorialCafe", "boasvindas": "hero"}.items():
    corte(abrir(chave), f"{SAIDA}/{nome}.jpg", 960, 560)

topo_senha(f"{SAIDA}/senha.jpg")

for p in PRODUTOS:
    chave = "p_" + p["id"] if "p_" + p["id"] in IMG else p.get("imgKey", "")
    if chave in IMG:
        jpg(abrir(chave), f"{SAIDA}/p/{p['id']}.jpg", 200)
jpg(abrir("catFrutas"), f"{SAIDA}/p/_padrao.jpg", 240)

for arquivo in glob.glob("assets/avatares/*.webp"):
    im = Image.open(arquivo).convert("RGBA")
    im.thumbnail((96, 96))
    im.save(f"{SAIDA}/av/{os.path.splitext(os.path.basename(arquivo))[0]}.png", optimize=True)

total = sum(os.path.getsize(f) for f in glob.glob(f"{SAIDA}/**/*", recursive=True) if os.path.isfile(f))
print(len(glob.glob(f"{SAIDA}/p/*.jpg")), "produtos,", total // 1024, "KB no total")
