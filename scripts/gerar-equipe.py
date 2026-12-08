"""Gera as fotos pequenas e os ícones do app da equipe (wwwroot/equipe). Rodar quando entrar foto nova no catálogo do app."""
import base64, io, json, pathlib
from PIL import Image, ImageDraw, ImageFont

RAIZ = pathlib.Path(__file__).resolve().parent.parent
DESTINO = RAIZ / "backend/src/Fruvi.Api/wwwroot/equipe"
(DESTINO / "fotos").mkdir(parents=True, exist_ok=True)
(DESTINO / "icones").mkdir(parents=True, exist_ok=True)

imagens = json.load(open(RAIZ / "assets/images.json", encoding="utf-8-sig"))
feitas = 0
for chave, dado in imagens.items():
    if not isinstance(dado, str) or not dado.startswith("data:image/") or "svg" in dado[:30]:
        continue
    if chave.lower().startswith(("logo", "wordmark", "avatar")):
        continue
    im = Image.open(io.BytesIO(base64.b64decode(dado.split(",", 1)[1]))).convert("RGB")
    lado = min(im.size)
    x, y = (im.width - lado) // 2, (im.height - lado) // 2
    im.crop((x, y, x + lado, y + lado)).resize((240, 240), Image.LANCZOS).save(DESTINO / "fotos" / f"{chave}.webp", quality=80)
    feitas += 1

# ícone da equipe: o mesmo do cliente com a faixa EQUIPE (desenhado grande e reduzido para ficar liso)
base = Image.open(RAIZ / "marca/icone-app-fruvi.png").convert("RGB").resize((800, 800), Image.LANCZOS)
d = ImageDraw.Draw(base)
d.rounded_rectangle((168, 628, 632, 748), radius=60, fill="#ff080a")
fonte = ImageFont.truetype("C:/Windows/Fonts/seguibl.ttf", 70)
letras, folga = "EQUIPE", 12
larguras = [d.textlength(c, font=fonte) for c in letras]
x = 400 - (sum(larguras) + folga * (len(letras) - 1)) / 2
for c, w in zip(letras, larguras):
    d.text((x, 688), c, font=fonte, fill="white", anchor="lm")
    x += w + folga
for tam in (180, 192, 512):
    base.resize((tam, tam), Image.LANCZOS).save(DESTINO / "icones" / f"equipe-{tam}.png")
print(feitas, "fotos e 3 ícones em", DESTINO)
