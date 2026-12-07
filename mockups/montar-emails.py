# Gera mockups/emails.html (prévia dos e-mails). Rode na raiz do projeto: python mockups/montar-emails.py
import base64
import io
import json

from PIL import Image

IMG = json.load(open("assets/images.json", encoding="utf-8-sig"))


def img(key, width, fmt="JPEG"):
    raw = base64.b64decode(IMG[key].split(",", 1)[1]) if key in IMG else open(key, "rb").read()
    im = Image.open(io.BytesIO(raw)).convert("RGBA" if fmt == "PNG" else "RGB")
    im.thumbnail((width, width * 2))
    out = io.BytesIO()
    im.save(out, fmt, **({"quality": 82} if fmt == "JPEG" else {}))
    return f"data:image/{fmt.lower()};base64," + base64.b64encode(out.getvalue()).decode()


LOGO = img("wordmarkFruvi", 220, "PNG")
AVATAR = img("assets/avatares/f-morango.webp", 120, "PNG")
MORANGO, BANANA, MANGA, UVA, KIWI = (img(k, 200) for k in ("morango", "p_banana-nanica", "manga", "uva", "p_kiwi-verde"))


def hero(key):
    return f'<img class="hero" src="{img(key, 720)}" alt="">'


def botao(texto):
    return f'<span class="botao">{texto}</span>'


def passos(n):
    nomes = ["Pago", "Separando", "A caminho", "Entregue"]
    return '<div class="passos">' + "".join(
        f'<div class="passo{" on" if i < n else ""}"><i></i>{t}</div>' for i, t in enumerate(nomes)) + "</div>"


def item(foto, nome, detalhe, preco):
    return f'<div class="item"><img src="{foto}" alt=""><div><b>{nome}</b><small>{detalhe}</small></div><span>{preco}</span></div>'


def sugestao(foto, nome, preco):
    return f'<div class="sug"><img src="{foto}" alt=""><b>{nome}</b><small>{preco}</small></div>'


def email(quando, assunto, previa, corpo, marketing=False):
    saida = '<a>Não quero mais receber ofertas</a>' if marketing else "Você recebeu porque fez um pedido ou criou uma conta."
    return f"""<section>
  <p class="quando">{quando}</p>
  <div class="caixa-entrada"><div class="bola">F</div><div><b>Fruvi</b><span>{assunto}</span><small>{previa}</small></div></div>
  <article>
    <header><img class="logo" src="{LOGO}" alt="Fruvi"><img class="avatar" src="{AVATAR}" alt=""></header>
    {corpo}
    <footer>Fruvi · Jundiaí-SP<br>{saida}</footer>
  </article>
</section>"""


PEDIDO = [
    email("Pagamento aprovado", "Ana, seus morangos estão garantidos 🍓", "Entrega terça, das 08h às 13h",
          hero("cestaMesh") + f"""<div class="miolo">
      <h2>Tudo certo, Ana!</h2><p>Pagamento recebido. Agora é com a gente.</p>
      {passos(1)}
      <div class="quadro destaque"><small>Chega em</small><strong>Terça, 09/12</strong><span>das 08h às 13h · na portaria</span></div>
      <div class="quadro">
        {item(MORANGO, "Morango", "2 bandejas", "R$ 19,80")}
        {item(BANANA, "Banana nanica", "1 kg", "R$ 8,90")}
        {item(MANGA, "Manga", "3 unidades", "R$ 14,70")}
        <div class="total"><span>Total com entrega</span><b>R$ 50,40</b></div>
      </div>
      {botao("Acompanhar meu pedido")}
    </div>"""),
    email("Saiu para entrega", "Está chegando, Ana 🛵", "Pedido FV-1042 saiu agora",
          hero("campPrimeira") + f"""<div class="miolo">
      <h2>Já saiu daqui!</h2><p>Seus 3 itens estão a caminho da sua portaria.</p>
      {passos(3)}
      <div class="quadro destaque"><small>Hoje</small><strong>até as 13h</strong><span>Avise a portaria, se precisar</span></div>
      {botao("Ver onde está")}
    </div>"""),
    email("Entregue", "Chegou! Como vieram as frutas?", "Conte pra gente em 1 toque",
          hero("editorialCafe") + f"""<div class="miolo">
      <h2>Bom apetite, Ana!</h2><p>Como as frutas chegaram?</p>
      <div class="notas"><span>😍<small>Perfeitas</small></span><span>🙂<small>Boas</small></span><span>😕<small>Teve problema</small></span></div>
      <div class="quadro"><b class="titulo">Dica para durar mais</b><p class="dica">Lave os morangos só na hora de comer. A banana fica fora da geladeira.</p></div>
      <p class="nota">Veio algo ruim? Avise em até 24 horas que a gente resolve.</p>
    </div>"""),
    email("Criou a conta", "Ana, sua feira agora vai até você", "Conheça o que está no ponto",
          hero("hero") + f"""<div class="miolo">
      <h2>Boas-vindas, Ana!</h2><p>Você disse que gosta de frutas doces. Separamos estas:</p>
      <div class="sugs">{sugestao(MORANGO, "Morango", "bandeja")}{sugestao(MANGA, "Manga", "unidade")}{sugestao(UVA, "Uva", "500 g")}</div>
      {botao("Montar minha primeira cesta")}
    </div>"""),
]

VOLTAR = [
    email("Fruta acabando (pelo que ela costuma comprar)", "Sua banana já deve estar no fim 🍌", "Repita o último pedido em 1 toque",
          hero("banana") + f"""<div class="miolo">
      <h2>Acabou a banana?</h2><p>Faz 7 dias, Ana. Quer a mesma feira da última vez?</p>
      <div class="quadro">
        {item(BANANA, "Banana nanica", "1 kg", "R$ 8,90")}
        {item(MORANGO, "Morango", "2 bandejas", "R$ 19,80")}
      </div>
      {botao("Repetir meu pedido")}
    </div>""", marketing=True),
    email("Sumiu há 20 dias", "Ana, guardamos um presente pra você", "Vale até domingo",
          hero("cestaFrutasW") + f"""<div class="miolo">
      <h2>Saudade de você</h2><p>Para voltar com a fruteira cheia:</p>
      <div class="quadro cupom"><small>Seu cupom (exemplo)</small><strong>VOLTA10</strong><span>10% no próximo pedido · até domingo</span></div>
      <div class="sugs">{sugestao(KIWI, "Kiwi", "na época")}{sugestao(MANGA, "Manga", "favorita")}{sugestao(UVA, "Uva", "na época")}</div>
      {botao("Usar meu cupom")}
    </div>""", marketing=True),
]

CSS = """
*{box-sizing:border-box}
body{margin:0;background:#2A282C;color:#fff;font:14px/1.5 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif;padding:24px 16px 40px}
h1{max-width:760px;margin:0 auto 4px;font-size:20px}
.sub{max-width:760px;margin:0 auto 18px;color:#B4B0B5}
h1:not(:first-child){margin-top:40px}
.grade{display:grid;grid-template-columns:repeat(auto-fit,minmax(330px,360px));gap:26px 24px;justify-content:center;align-items:start}
.quando{margin:0 0 8px;color:#FF8A8C;font-size:12px;font-weight:700;text-transform:uppercase;letter-spacing:.06em}
.caixa-entrada{display:flex;gap:10px;background:#fff;color:#202124;border-radius:12px;padding:10px 12px;margin-bottom:8px}
.caixa-entrada b,.caixa-entrada span,.caixa-entrada small{display:block;line-height:1.35}
.caixa-entrada span{font-size:13px;font-weight:600}
.caixa-entrada small{color:#6B6B70;font-size:12px}
.bola{width:34px;height:34px;border-radius:50%;background:#E5090B;color:#fff;display:flex;align-items:center;justify-content:center;font-weight:800;flex:none}
article{background:#141315;border-radius:22px;overflow:hidden;box-shadow:0 20px 50px rgba(0,0,0,.35)}
header{display:flex;justify-content:space-between;align-items:center;padding:16px 20px;background:linear-gradient(135deg,#F0171A,#9E0507)}
.logo{width:82px}
.avatar{width:38px;height:38px;border-radius:50%;background:#FFE3E3;border:2px solid rgba(255,255,255,.75)}
.hero{display:block;width:100%;height:210px;object-fit:cover}
.miolo{padding:20px 20px 4px;text-align:center}
h2{margin:0;font-size:27px;line-height:1.15;letter-spacing:-.5px}
p{margin:6px 0 0;color:#B9B5BA}
.passos{display:grid;grid-template-columns:repeat(4,1fr);margin:20px 0 4px;font-size:11px;color:#6F6B71}
.passo i{display:block;height:5px;margin:0 2px 7px;border-radius:9px;background:#302E32}
.passo.on{color:#fff}.passo.on i{background:#FF2A2D}
.quadro{background:#1F1D21;border:1px solid #2F2C31;border-radius:16px;padding:12px 14px;margin:16px 0;text-align:left}
.destaque,.cupom{text-align:center;padding:16px}
.destaque small,.cupom small{display:block;color:#A29DA3;font-size:11px;text-transform:uppercase;letter-spacing:.08em}
.destaque strong{display:block;font-size:26px;line-height:1.25}
.destaque span,.cupom span{color:#B9B5BA;font-size:13px}
.cupom{border:2px dashed #FF2A2D;background:rgba(255,42,45,.08)}
.cupom strong{display:block;font-size:32px;letter-spacing:3px;color:#FF5557}
.item{display:flex;align-items:center;gap:12px;padding:6px 0}
.item img{width:48px;height:48px;border-radius:12px;object-fit:cover}
.item div{flex:1}.item b,.item small{display:block;line-height:1.3}.item small{color:#8F8A91;font-size:12px}
.total{display:flex;justify-content:space-between;border-top:1px solid #322F34;margin-top:8px;padding-top:10px}
.botao{display:block;margin:16px 0 8px;padding:14px;border-radius:999px;background:linear-gradient(180deg,#FF2A2D,#D9070A);font-weight:700;font-size:15px;box-shadow:0 10px 24px rgba(255,20,22,.28)}
.notas{display:grid;grid-template-columns:repeat(3,1fr);gap:8px;margin-top:16px}
.notas span{background:#1F1D21;border:1px solid #2F2C31;border-radius:16px;padding:12px 4px;font-size:30px}
.notas small{display:block;font-size:11px;color:#C9C5CA}
.titulo{display:block}.dica{font-size:13px}.nota{font-size:12px;margin-bottom:8px}
.sugs{display:grid;grid-template-columns:repeat(3,1fr);gap:8px;margin:16px 0 4px}
.sug{background:#1F1D21;border-radius:14px;overflow:hidden;padding-bottom:8px}
.sug img{width:100%;aspect-ratio:1;object-fit:cover;display:block}
.sug b,.sug small{display:block;line-height:1.35}.sug b{margin-top:6px}.sug small{color:#8F8A91;font-size:11px}
footer{margin-top:12px;padding:16px 20px 20px;border-top:1px solid #262428;color:#6F6B71;font-size:11px;text-align:center}
footer a{text-decoration:underline;color:#9A959C}
"""

html = f"""<!doctype html>
<html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>E-mails da Fruvi — prévia 2</title><style>{CSS}</style></head><body>
<h1>Sobre o pedido</h1><p class="sub">Sempre enviados.</p>
<div class="grade">{"".join(PEDIDO)}</div>
<h1>Para a pessoa voltar</h1><p class="sub">Só para quem aceita ofertas, no máximo 1 por semana.</p>
<div class="grade">{"".join(VOLTAR)}</div>
</body></html>"""

open("mockups/emails.html", "w", encoding="utf-8").write(html)
print("ok", len(html) // 1024, "KB")
