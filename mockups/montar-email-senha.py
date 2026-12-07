# Gera mockups/email-senha.html (prévia). Rode na raiz: python mockups/montar-email-senha.py
import base64
import io
import json

from PIL import Image, ImageDraw, ImageFilter

FUNDO = (20, 19, 21)
IMG = json.load(open("assets/images.json", encoding="utf-8-sig"))


def abrir(chave):
    return Image.open(io.BytesIO(base64.b64decode(IMG[chave].split(",", 1)[1])))


def dado(bytes_, tipo):
    return f"data:image/{tipo};base64," + base64.b64encode(bytes_).decode()


def arquivo(nome):
    return dado(open("backend/src/Fruvi.Api/wwwroot/email/" + nome, "rb").read(), "png")


def topo():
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

    saida = io.BytesIO()
    arte.save(saida, "JPEG", quality=86, optimize=True)
    return dado(saida.getvalue(), "jpeg")


def passo(n, titulo, texto):
    return f'<td class="passo"><i>{n}</i><b>{titulo}</b><small>{texto}</small></td>'


html = f"""<!doctype html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>E-mail de recuperar senha</title>
<style>
body{{margin:0;padding:20px 12px;background:#2A282C;color:#fff;font:14px/1.5 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif}}
.w{{max-width:420px;margin:0 auto}}
.cx{{display:flex;gap:10px;background:#fff;color:#202124;border-radius:12px;padding:10px 12px;margin-bottom:8px}}
.cx b,.cx span,.cx small{{display:block;line-height:1.35}}.cx span{{font-size:13px;font-weight:600}}.cx small{{color:#6B6B70;font-size:12px}}
.f{{width:34px;height:34px;border-radius:50%;background:#E5090B;color:#fff;display:flex;align-items:center;justify-content:center;font-weight:800;flex:none}}
article{{background:#141315;border-radius:24px;overflow:hidden;text-align:center}}
.topo{{display:block;width:100%}}
.m{{padding:14px 22px 6px}}
h1{{margin:0;font:700 30px/1.12 Georgia,"Times New Roman",serif;letter-spacing:-.01em}}
h1 em{{color:#FF4B4E}}
p{{margin:10px 0 0;color:#BDB9BE}}
.conta{{display:inline-flex;align-items:center;gap:9px;margin-top:16px;padding:6px 14px 6px 6px;border-radius:999px;background:#1F1D21;border:1px solid #322F35;font-size:13px}}
.conta img{{width:30px;height:30px;border-radius:50%}}
.btn{{display:block;margin:18px 0 10px;padding:17px;border-radius:999px;background:#E5090B;background-image:linear-gradient(180deg,#FF2A2D,#C80507);font-weight:700;font-size:16px;box-shadow:0 10px 28px rgba(229,9,11,.38)}}
.prazo{{font-size:12px;color:#8F8A91;margin:0}}
table{{width:100%;border-collapse:separate;border-spacing:6px 0;margin:20px 0 16px;table-layout:fixed}}
.passo{{background:#1C1A1E;border-radius:16px;padding:12px 6px;vertical-align:top}}
.passo i{{display:block;width:24px;height:24px;line-height:24px;margin:0 auto 7px;border-radius:50%;background:rgba(255,42,45,.16);color:#FF6C6E;font-style:normal;font-weight:700;font-size:12px}}
.passo b{{display:block;font-size:13px}}.passo small{{display:block;color:#8F8A91;font-size:11px;line-height:1.3;margin-top:2px}}
.aviso{{margin:0 22px;font-size:12px;border-top:1px solid #29272C;padding:14px 0 0}}
footer{{padding:12px 20px 22px;color:#6F6B71;font-size:11px}}
</style></head><body><div class="w">
<div class="cx"><div class="f">F</div><div><b>Fruvi</b><span>Ana, vamos criar sua nova senha 🍓</span><small>Um toque e você volta para as suas frutas</small></div></div>
<article>
<img class="topo" src="{topo()}" alt="Fruvi">
<div class="m">
<h1>Esqueceu a senha, <em>Ana?</em></h1>
<p>Acontece. Em um toque você volta para as suas frutas.</p>
<span class="conta"><img src="{arquivo('av/f-morango.png')}" alt="">ana@exemplo.com</span>
<span class="btn">Criar nova senha</span>
<p class="prazo">O link vale por 30 minutos e funciona uma vez só</p>
<table><tr>{passo(1, "Toque", "no botão vermelho")}{passo(2, "Crie", "8 ou mais, com número")}{passo(3, "Pronto", "é só entrar")}</tr></table>
</div>
<p class="aviso">Não foi você que pediu? Pode ignorar:<br>sua senha continua a mesma.</p>
<footer>Fruvi · Jundiaí-SP<br>A Fruvi nunca pede sua senha por e-mail ou mensagem.</footer>
</article></div></body></html>"""
open("mockups/email-senha.html", "w", encoding="utf-8").write(html)
