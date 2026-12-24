"""Monta a página de revisão das fotos: um arquivo só, abre sem internet e sem login.
As respostas ficam no aparelho de quem revisa e saem como texto para colar numa mensagem. Nada é aprovado no sistema.
Uso: python -X utf8 scripts/gerar-revisao-fotos.py [PASTA_DAS_FOTOS_NOVAS]
Foto nova entra ao lado da atual quando o nome do arquivo contém a chave (ex.: manga-keitt.png)."""
import base64, csv, html, io, json, os, re, sys, unicodedata
from PIL import Image

RAIZ = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
FASE = os.path.join(RAIZ, "docs", "evolucao-fruvi", "fase-04d1")
API = os.path.join(RAIZ, "backend", "src", "Fruvi.Api")
manifesto = {i["key"]: i for i in json.load(open(os.path.join(API, "Catalog", "images-manifest.json"), encoding="utf-8-sig"))}
linhas = [r for r in csv.DictReader(open(os.path.join(RAIZ, "docs", "evolucao-fruvi", "fase-04d", "inventario-catalogo.csv"), encoding="utf-8-sig"), delimiter=";")]
produtos = {r["codigo"]: r for r in linhas if r["tipo"] == "produto"}
divididas = [r for r in csv.DictReader(open(os.path.join(FASE, "fotos-divididas.csv"), encoding="utf-8-sig"), delimiter=";")]
novas_pasta = sys.argv[1] if len(sys.argv) > 1 else None

ESPERADAS = [
    ("manga-keitt", "Manga Keitt", "manga-keitt", "A Keitt é verde por fora. Hoje a loja usa a foto da Palmer, que é vermelha."),
    ("alface-roxa", "Alface roxa", "", "Confirmar se é esta a variedade e se é vendida separada. Não troca a crespa."),
    ("alface-lisa", "Alface lisa", "", "Confirmar se é esta a variedade e se é vendida separada. Não troca a crespa."),
    ("alface-mimosa", "Alface mimosa", "", "Confirmar se é esta a variedade e se é vendida separada. Não troca a crespa."),
    ("alho-roxo", "Alho roxo tipo 6", "", "Confirmar o tipo 6 com o fornecedor. Não troca a foto do Alho Extra Tipo 7."),
    ("coco-verde", "Coco verde com 10 unidades", "coco-verde", "A foto mostra os 10 cocos, mas na tela do produto o corte tira o de cima e parte da fileira de baixo. Precisa de mais espaço em volta."),
    ("kiwi-verde", "Kiwi verde, bandeja de 500 g", "kiwi-verde", "A venda é por peso (500 g). A foto mostra 6 kiwis, mas a quantidade pode variar."),
    ("laranja-pera-rio", "Laranja pera Rio, saco de 5 kg", "", "Confirmar o tamanho do saco. Não troca a foto do saco de 4 kg."),
    ("mandioca-descascada", "Mandioca descascada a vácuo", "mandioca-descascada", "A foto nova mostra a embalagem a vácuo. Na tela do produto ela encosta nas bordas. Confirmar se o pacote real é parecido."),
    ("tomate-para-molho", "Tomate para molho", "tomate-italiano", "Quase igual à foto atual. No catálogo chama Tomate Italiano; confirmar se é o mesmo tomate."),
]


def pacote():
    """O que o pacote de imagens pede para conferir, por produto (comparacao-pacote.csv)."""
    caminho = os.path.join(FASE, "comparacao-pacote.csv")
    if not os.path.isfile(caminho):
        return {}
    return {r["codigo"]: r["observacao"] for r in csv.DictReader(open(caminho, encoding="utf-8-sig"), delimiter=";")
            if r["codigo"] and r["acao_no_pacote"] == "Conferir" and not r["foto_nova"]}


def plano(s):
    return re.sub(r"[^a-z0-9]+", "-", unicodedata.normalize("NFD", s).encode("ascii", "ignore").decode().lower()).strip("-")


def embute(path, lado=460):
    im = Image.open(path).convert("RGB")
    im.thumbnail((lado, lado))
    out = io.BytesIO()
    im.save(out, "WEBP", quality=74)
    return "data:image/webp;base64," + base64.b64encode(out.getvalue()).decode()


def atual(chave):
    caminho = manifesto.get(chave, {}).get("path")
    for base in (RAIZ, os.path.join(API, "wwwroot")):
        if caminho and os.path.isfile(os.path.join(base, caminho)):
            return embute(os.path.join(base, caminho))
    return ""


novas = {plano(os.path.splitext(f)[0]): os.path.join(novas_pasta, f) for f in os.listdir(novas_pasta)
         if f.lower().endswith((".png", ".jpg", ".jpeg", ".webp"))} if novas_pasta else {}
imagens, usadas = {}, set()


def foto(chave):
    if chave and chave not in imagens:
        imagens[chave] = atual(chave)
    return chave if imagens.get(chave) else ""


def quadro(chave, legenda, vazio):
    corpo = f'<img data-k="{html.escape(chave)}" alt="{html.escape(legenda)}">' if chave else f'<div class="vazio">{vazio}</div>'
    return f"<figure>{corpo}<figcaption>{legenda}</figcaption></figure>"


def cartao(ident, titulo, unidade, nota, quadros, alerta="", decide=True):
    escolha = """<div class="op" role="group" aria-label="Decisão"><button data-v="serve">Serve</button><button data-v="refazer">Refazer</button><button data-v="duvida">Dúvida</button></div>
<input aria-label="Observação" placeholder="Observação">""" if decide else ""
    return f"""<{'article' if decide else 'div class="card"'} data-id="{html.escape(ident)}" data-nome="{html.escape(titulo)}"><div class="fotos">{quadros}</div>
<div class="corpo"><h3>{html.escape(titulo)}</h3><p class="un">{html.escape(unidade)}</p>{f'<span class="al {alerta}">{ {"trocar": "Trocar", "conferir": "Conferir", "serve": "Pode servir"}[alerta] }</span>' if alerta else ''}<p>{html.escape(nota)}</p>
{escolha}</div></{'article' if decide else 'div'}>"""


def nova(chave):
    achado = next((k for k in novas if chave in k), None)
    if not achado:
        return ""
    usadas.add(achado)
    imagens["nova:" + chave] = embute(novas[achado], 720)
    return "nova:" + chave


sec1 = "".join(cartao("nova-" + k, nome, produtos[pid]["unidade"] if pid else "ainda não é produto", nota,
                      quadro(foto(produtos[pid]["imagem"]) if pid else "", "Hoje na loja", "não existe na loja") + quadro(nova(k), "Foto nova", "aguardando arquivo"), decide="nova:" + k in imagens)
               for k, nome, pid, nota in ESPERADAS)
sec2 = "".join(cartao(r["codigo"], r["produto"], r["unidade"] + (" · pausado" if r["situacao"] == "Pausado" else ""), r["o_que_vi"],
                      quadro(foto(r["foto"]), "Mesma foto de: " + r["divide_com"], "sem foto"), r["parecer"]) for r in divididas)
vistos = {r["codigo"] for r in divididas}
publicados = [{"codigo": r["codigo"], "produto": r["produto"], "unidade": "só na loja publicada", "imagem": "p_" + r["codigo"]}
              for r in csv.DictReader(open(os.path.join(FASE, "produtos-so-na-loja-publicada.csv"), encoding="utf-8-sig"), delimiter=";")]
avisos = pacote()
resto = sorted([p for i, p in produtos.items() if i not in vistos] + publicados, key=lambda p: (p["codigo"] not in avisos, plano(p["produto"])))
sec3 = "".join(cartao(p["codigo"], p["produto"], p["unidade"], avisos.get(p["codigo"], ""), quadro(foto(p["imagem"]), "Hoje na loja", "sem foto"), "conferir" if p["codigo"] in avisos else "") for p in resto)
sobras = [k for k in novas if k not in usadas]
total = len(usadas) + len(divididas) + len(resto)

pagina = f"""<!DOCTYPE html><html lang="pt-BR"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><meta name="robots" content="noindex">
<title>Fruvi · Revisão das fotos</title><style>
:root{{--r:#DE2A22;--ok:#A1CC29;--at:#FBBE24;--l:rgba(255,255,255,.12)}}*{{box-sizing:border-box;margin:0}}
body{{background:#121113;color:#f4f4f5;font:15px/1.5 Figtree,system-ui,-apple-system,"Segoe UI",sans-serif;padding:0 16px 230px}}
main,header{{max-width:1180px;margin:auto}}header{{padding:40px 0 8px}}h1{{font-size:28px;letter-spacing:-.02em}}h2{{font-size:20px;margin:44px 0 4px}}
.s{{color:#a1a1aa;max-width:64ch}}.g{{display:grid;gap:16px;margin-top:18px;grid-template-columns:repeat(auto-fill,minmax(270px,1fr))}}.g.duas{{grid-template-columns:repeat(auto-fill,minmax(min(100%,360px),1fr))}}
article,.card{{background:#1b1a1d;border:2px solid var(--l);border-radius:26px;overflow:hidden;display:flex;flex-direction:column}}
article[data-r=serve]{{border-color:var(--ok)}}article[data-r=refazer]{{border-color:var(--r)}}article[data-r=duvida]{{border-color:var(--at)}}
.fotos{{display:grid;grid-auto-flow:column;grid-auto-columns:1fr;gap:2px}}figure{{position:relative;min-width:0}}figure img,.vazio{{width:100%;aspect-ratio:1;object-fit:cover;display:block}}
.vazio{{display:grid;place-items:center;color:#a1a1aa;background:#232226;font-size:13px;text-align:center;padding:12px}}
figcaption{{font-size:12px;color:#d4d4d8;padding:8px 16px 0}}.corpo{{padding:12px 16px 16px;display:flex;flex-direction:column;gap:8px;flex:1}}h3{{font-size:16px}}.un{{color:#a1a1aa;font-size:13px;margin-top:-6px}}
.al{{align-self:flex-start;font-size:12px;font-weight:600;border-radius:99px;padding:3px 11px;border:1px solid}}.al.trocar{{color:#ff8f89}}.al.conferir{{color:var(--at)}}.al.serve{{color:var(--ok)}}
.op{{display:flex;gap:6px;margin-top:auto}}button{{font:inherit;color:#fff;background:#2a282c;border:1px solid var(--l);border-radius:99px;min-height:44px;padding:0 14px;cursor:pointer;flex:1}}
button:focus-visible,input:focus-visible{{outline:2px solid #fff;outline-offset:2px}}button[aria-pressed=true]{{background:#fff;color:#121113;font-weight:600}}
input{{font:inherit;font-size:16px;color:#fff;background:#121113;border:1px solid var(--l);border-radius:14px;min-height:44px;padding:0 14px;width:100%}}
footer{{position:fixed;inset:auto 0 0;background:#1b1a1df2;border-top:1px solid var(--l);padding:12px 16px}}footer div{{max-width:1180px;margin:auto;display:flex;gap:12px;align-items:center;justify-content:space-between}}footer button{{flex:none;background:var(--r);border:0;font-weight:600;padding:0 20px}}
[hidden]{{display:none!important}}html{{overflow-anchor:none}}.q{{color:#a1a1aa;font-weight:400}}#fim{{font-size:18px;margin-top:44px}}#feitas .fotos{{opacity:.62}}
#u{{flex-wrap:wrap;margin-bottom:12px}}#u b{{font-weight:600;flex:1 1 180px;min-width:0}}#u input{{flex:1 1 220px;width:auto;min-width:0}}#ud{{background:#2a282c;border:1px solid var(--l)}}
dialog{{margin:auto;width:min(560px,92vw);background:#1b1a1d;color:#fff;border:2px solid var(--l);border-radius:26px;padding:22px}}dialog::backdrop{{background:#000b}}textarea{{width:100%;height:46vh;background:#121113;color:#fff;border:1px solid var(--l);border-radius:14px;padding:12px;font:14px/1.5 ui-monospace,monospace;margin:12px 0}}
</style></head><body><header><h1>Revisão das fotos da Fruvi</h1><p class="s">Olhe cada foto e escolha: serve, refazer ou dúvida. O que você marca desce para “Já revisadas”; o que falta fica em cima. No fim, toque em “Copiar respostas” e mande a mensagem. Nada muda na loja por aqui.</p></header><main>
<section><h2>1. Fotos novas <span class="q"></span></h2><p class="s">Compare com a que está na loja. {'As que dizem “aguardando arquivo” ainda não chegaram.' if len(usadas) < len(ESPERADAS) else ''}</p><div class="g duas">{sec1}</div></section>
<section><h2>2. Fotos usadas em mais de um produto <span class="q"></span></h2><p class="s">A mesma foto aparece em dois ou três produtos. A etiqueta é uma sugestão; a decisão é sua.</p><div class="g">{sec2}</div></section>
<section><h2>3. As outras fotos da loja <span class="q"></span></h2><p class="s">Cada produto tem a sua. As que pedem conferência vêm primeiro.</p><div class="g">{sec3}</div></section>
<p id="fim" hidden>Tudo revisado. Agora é só tocar em “Copiar respostas”.</p>
<section id="sf"><h2>Já revisadas <span class="q"></span></h2><p class="s">Para mudar, escolha outra opção. Tocar de novo na mesma tira a marca e a foto volta para cima.</p><div class="g" id="feitas"></div></section></main>
<footer><div id="u" hidden><b id="un"></b><input id="uo" aria-label="Observação da foto marcada" placeholder="O que precisa mudar?"><button id="ud">Desfazer</button></div><div><span id="n" aria-live="polite"></span><button id="c">Copiar respostas</button></div></footer>
<dialog id="d" aria-labelledby="dt"><h3 id="dt">Respostas</h3><p class="s" id="dm"></p><textarea id="t" readonly></textarea><button id="f">Fechar</button></dialog>
<script>const F={json.dumps(imagens)};document.querySelectorAll('img[data-k]').forEach(i=>{{i.src=F[i.dataset.k]}});
const K='fruvi-revisao-04d1';let R={{}};try{{R=JSON.parse(localStorage.getItem(K))||{{}}}}catch{{}}
const A=[...document.querySelectorAll('article')],N={{serve:'SERVE',refazer:'REFAZER',duvida:'DÚVIDA'}};
const S=[...document.querySelectorAll('main section')],feitas=document.getElementById('feitas'),U=document.getElementById('u'),uo=document.getElementById('uo');let ultima=null;
document.querySelectorAll('main .g>*').forEach((a,i)=>{{a.ordem=i;a.casa=a.parentNode}});
const poe=a=>{{const g=R[a.dataset.id]?.v?feitas:a.casa;if(a.parentNode!==g)g.insertBefore(a,[...g.children].find(x=>x.ordem>a.ordem)||null)}};
// a próxima foto ocupa o lugar da que saiu, sem a tela pular
const marca=(a,v)=>{{const id=a.dataset.id,g=a.parentNode,y=a.getBoundingClientRect().top,emCima=g!==feitas,prox=A.find(x=>x.ordem>a.ordem&&(x.parentNode!==feitas)===emCima);
R[id]={{...R[id],v}};guarda();poe(a);ultima=v?a:null;U.hidden=!v;if(v){{document.getElementById('un').textContent=a.dataset.nome+': '+{{serve:'serve',refazer:'refazer',duvida:'dúvida'}}[v];uo.hidden=v==='serve';uo.value=R[id].o||''}}
pinta();const alvo=a.parentNode===g?a:prox;if(alvo){{scrollBy(0,alvo.getBoundingClientRect().top-y);alvo.querySelector(alvo===a?`[data-v=${{v}}]`:'.op button').focus({{preventScroll:true}})}}}};
const pinta=()=>{{A.forEach(a=>{{const r=R[a.dataset.id]||{{}};a.dataset.r=r.v||'';a.querySelectorAll('.op button').forEach(b=>b.setAttribute('aria-pressed',b.dataset.v===r.v))}});document.getElementById('n').textContent=A.filter(a=>R[a.dataset.id]?.v).length+' de '+A.length+' revisadas';
S.forEach(x=>{{const q=x.querySelector('.g').children.length;x.querySelector('.q').textContent='('+q+')';x.hidden=!q}});document.getElementById('fim').hidden=A.some(a=>!R[a.dataset.id]?.v)}};
const guarda=()=>{{try{{localStorage.setItem(K,JSON.stringify(R))}}catch{{}}}};
A.forEach(a=>{{const id=a.dataset.id,o=a.querySelector('input');o.value=R[id]?.o||'';o.oninput=()=>{{R[id]={{...R[id],o:o.value}};guarda()}};
a.querySelectorAll('.op button').forEach(b=>b.onclick=()=>marca(a,R[id]?.v===b.dataset.v?'':b.dataset.v));poe(a)}});
uo.oninput=()=>{{if(ultima){{const i=ultima.querySelector('input');i.value=uo.value;i.oninput()}}}};
document.getElementById('ud').onclick=()=>{{const a=ultima;if(!a)return;marca(a,'');a.scrollIntoView({{block:'center'}});a.querySelector('.op button').focus({{preventScroll:true}})}};
document.getElementById('c').onclick=async()=>{{const l=A.filter(a=>R[a.dataset.id]?.v||R[a.dataset.id]?.o).map(a=>{{const r=R[a.dataset.id];return (N[r.v]||'SEM DECISÃO')+' · '+a.dataset.nome+' ['+a.dataset.id+']'+(r.o?' · '+r.o:'')}});
const t=l.length?'Revisão das fotos da Fruvi\\n'+l.join('\\n'):'';document.getElementById('t').value=t;let m='Nenhuma foto revisada ainda.';if(t){{try{{await navigator.clipboard.writeText(t);m='Copiado. É só colar na mensagem.'}}catch{{m='Selecione o texto abaixo e copie.'}}}}
document.getElementById('dm').textContent=m;document.getElementById('d').showModal()}};document.getElementById('f').onclick=()=>document.getElementById('d').close();pinta();</script></body></html>"""
destino = os.path.join(FASE, "revisao-gustavo.html")
open(destino, "w", encoding="utf-8", newline="\n").write(pagina)
print(f"{total} fotos para revisar · {len(usadas)}/{len(ESPERADAS)} novas recebidas · {os.path.getsize(destino) // 1024} KB")
print("sem foto disponível:", [k for k, v in imagens.items() if not v])
if sobras:
    print("fotos novas sem lugar:", sobras)
