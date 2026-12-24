"""Fase 04G: cinco tabelas seguidas do mesmo fornecedor, em foto. Na primeira a pessoa confirma os nomes; nas outras o sistema já deve saber.
Uso: python scripts/test-aprendizado-tabela.py http://localhost:5240 transcricao.tsv foto-original.jpg cruzamento.csv [saida.json]
Precisa de servidor com o leitor de foto e banco descartável. A tabela real é particular: os caminhos vêm de fora e nada dela é gravado no projeto."""
import base64, csv, io, json, random, re, sys, time, unicodedata, urllib.request, urllib.error
from difflib import SequenceMatcher
from PIL import Image, ImageChops, ImageDraw, ImageFilter, ImageFont

BASE = sys.argv[1]
if not BASE.startswith(("http://localhost", "http://127.0.0.1")): sys.exit("Só em servidor local.")
real = [l.rstrip("\n").split("\t") for l in open(sys.argv[2], encoding="utf8") if l.strip()]
destino = {r["texto_na_lista"]: r["codigo"] for r in csv.DictReader(open(sys.argv[4], encoding="utf-8-sig"), delimiter=";") if r["resultado"] == "ligada"}
rnd = random.Random(412)
fails, total, medidas = [], 0, []

def api(method, path, body=None):
    req = urllib.request.Request(BASE + path, method=method, data=json.dumps(body).encode() if body is not None else None, headers={"Content-Type": "application/json", "Authorization": "Bearer " + tok})
    try:
        with urllib.request.urlopen(req, timeout=100) as r: raw, code = r.read(), r.status
    except urllib.error.HTTPError as e: raw, code = e.read(), e.code
    return code, json.loads(raw) if raw[:1] in (b"{", b"[") else None

def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "ERRO ") + name + ("" if ok else f"  → {str(detail)[:600]}"))
    if not ok: fails.append(name)

tok = ""
tok = api("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
plano = lambda s: re.sub(r"[^a-z0-9]+", " ", "".join(c for c in unicodedata.normalize("NFD", s.lower()) if unicodedata.category(c) != "Mn")).strip()
sid = api("POST", "/api/purchasing/suppliers", {"name": f"Fornecedor Aprendizado {int(time.time())}", "defaultDiscountPct": 10})[1]["id"]
produtos = {p["id"]: p for p in api("GET", "/api/products")[1]}

# o que não existe neste banco de teste é cadastrado aqui, como a pessoa faria (só no banco descartável)
def cria(nome, un):
    uni = {"KG": "1 kg", "UND": "Unidade", "UN": "Unidade", "UNIDADE": "Unidade", "MAÇO": "Maço", "BDJ": "Bandeja", "PCT": "Pacote"}.get(un, un.lower())
    c, p = api("POST", "/api/products", {"name": "Teste " + nome.title(), "category": "Frutas", "unit": uni, "price": 10, "cost": 5, "stock": 10})
    if c not in (200, 201): sys.exit(f"não criou {nome}: {c} {p}")
    return p["id"]
novos = 0
for n, u, *_ in real:
    if destino.get(n) not in produtos: destino[n] = cria(n, u); novos += 1

def desenha(linhas, largura=400):
    """A mesma planilha que o fornecedor manda: título, cabeçalho, quatro colunas, grade e faixas."""
    k, h = 3, 39
    im = Image.new("RGB", (400 * k, h * (len(linhas) + 2)), "white"); d = ImageDraw.Draw(im)
    f, b = ImageFont.truetype("calibri.ttf", 27), ImageFont.truetype("calibrib.ttf", 27)
    xs = [0, 178 * k, 275 * k, 331 * k, 400 * k - 1]
    d.rectangle((0, 0, 1200, h), fill="#ffc000"); d.text((230, 6), "TABELA DE PREÇOS DO DIA", fill="black", font=f)
    d.rectangle((0, h, xs[3], 2 * h), fill="#b4c6e7")
    for x, t in zip((6, 600, 850, 1015), ("PRODUTO", "QUANTIDADE", "VALOR KG", "VALOR CAIXA")): d.text((x, h + 6), t, fill="black", font=b)
    br = lambda v: "R$ " + f"{float(v):.2f}".replace(".", ",")
    for i, (n, u, p, c) in enumerate(linhas):
        y = h * (i + 2)
        if i % 2 == 0: d.rectangle((0, y, 1200, y + h), fill="#e2efda")
        d.text((6, y + 6), n, fill="black", font=f)
        d.text(((xs[1] + xs[2]) / 2 - d.textlength(u, f) / 2, y + 6), u, fill="black", font=f)
        for v, x in ((p, xs[3]), (c, xs[4])):
            if v: d.text((x - 6 - d.textlength(br(v), f), y + 6), br(v), fill="black", font=f)
    for i in range(1, len(linhas) + 3): d.line((0, h * i - 1, 1200, h * i - 1), fill="black", width=3)
    for x in xs[1:]: d.line((x, h, x, im.height), fill="black", width=3)
    return im.resize((largura, im.height * largura // im.width), Image.LANCZOS)
def jpg(im, q=88):
    b = io.BytesIO(); im.save(b, "JPEG", quality=q); return b.getvalue()

def rodada(titulo, linhas, foto, esperado_sem_vinculo=()):
    """Importa, mede o que saiu sozinho e depois faz o que a pessoa faria, contando cada ação."""
    t = time.time()
    c, r = api("POST", "/api/purchasing/lists", {"supplierId": sid, "tableDate": time.strftime("%Y-%m-%d"), "scope": "full", "fileName": "tabela.jpg", "dataUrl": "data:image/jpeg;base64," + base64.b64encode(foto).decode()})
    seg = time.time() - t
    if c != 200: check(titulo + ": importa", False, (c, r)); return
    det = api("GET", f"/api/purchasing/lists/{r['id']}")[1]; rows = det["rows"]
    # cada linha da foto com a linha verdadeira, pela ordem e pelo nome
    def custo(i, j):
        L = rows[j]["line"]; return .7 * (1 - SequenceMatcher(None, plano(linhas[i][0]), plano(L["name"])).ratio()) + .3 * (L.get("price") != float(linhas[i][2]))
    A, B = len(linhas), len(rows); mat = [[(i + j) * .6 for j in range(B + 1)] for i in range(A + 1)]; c1 = [[custo(i, j) for j in range(B)] for i in range(A)]
    for i in range(1, A + 1):
        for j in range(1, B + 1): mat[i][j] = min(mat[i - 1][j] + .6, mat[i][j - 1] + .6, mat[i - 1][j - 1] + c1[i - 1][j - 1])
    par, i, j = [None] * A, A, B
    while i and j:
        if abs(mat[i][j] - mat[i - 1][j - 1] - c1[i - 1][j - 1]) < 1e-9: i -= 1; j -= 1; par[i] = j
        elif abs(mat[i][j] - mat[i - 1][j] - .6) < 1e-9: i -= 1
        else: j -= 1
    m = dict(rodada=titulo, linhas=len(linhas), lidas=len(rows), identificados=0, precos=0, auto_certas=0, auto_erradas=[], pendentes=0, segundos=round(seg, 1), acoes=0, preco_errado_calado=[], motivos=det["reasons"])
    recorrente = [n for n, *_ in linhas if n not in esperado_sem_vinculo]; m["recorrentes"] = len(recorrente)
    for (n, u, p, cx), i in zip(linhas, par):
        if i is None: m["preco_errado_calado"].append("linha sumiu: " + n); continue
        x, L = rows[i], rows[i]["line"]
        nome = SequenceMatcher(None, plano(n), plano(L["name"])).ratio() >= .75
        m["identificados"] += nome
        certo = L.get("price") == float(p) and (L.get("boxPrice") or 0) == float(cx or 0)
        m["precos"] += certo
        if not certo and not L.get("doubt") and L.get("price") is not None: m["preco_errado_calado"].append(f"{n}: {p}/{cx} lido {L.get('price')}/{L.get('boxPrice')}")
        cod = (x.get("product") or {}).get("id")
        if cod and (cod != destino.get(n) or n in esperado_sem_vinculo): m["auto_erradas"].append(f"{n} → {cod}")
        elif cod: m["auto_certas"] += 1
    m["pendentes"] = sum(1 for x in rows if not x["autoSelect"])
    # a pessoa: corrige valor em dúvida (ou confirma), liga o produto, e aprova tudo no fim
    versao = det["list"]["version"]
    def muda(linha, **corpo):
        nonlocal versao
        m["acoes"] += 1
        c, d = api("PATCH", f"/api/purchasing/lists/{r['id']}/lines/{linha}", {"version": versao, **corpo})
        if c != 200: check(f"{titulo}: correção aceita", False, (c, d, corpo)); return
        versao = d.get("version", versao) if isinstance(d, dict) else versao
    usados = set()
    for (n, u, p, cx), i in zip(linhas, par):
        if i is None: continue
        x, L = rows[i], rows[i]["line"]; usados.add(i); corpo = {}
        if L.get("doubt") or L.get("price") != float(p) or (L.get("boxPrice") or 0) != float(cx or 0):
            corpo["price"] = float(p)
            corpo.update({"boxPrice": float(cx)} if cx else {"noBox": True})
        if (x.get("product") or {}).get("id") != destino[n]:
            corpo["productId"] = destino[n]
            if L.get("confidence") is not None and L["confidence"] < 60 or plano(L["name"]) != plano(n): corpo["name"] = n
        # tabela em maço/UND para produto vendido de outro jeito: a pessoa diz o fator (aqui, 1 para 1; industrial, 8 maços)
        if "unit_mismatch" in x["flags"] and not L.get("factor"): corpo["factor"] = 8 if "INDUSTRIAL" in n else 1
        if corpo: muda(L["id"], **corpo)
    for i, x in enumerate(rows):
        if i not in usados: muda(x["line"]["id"], status="ignored")
    # depois de ligar pode aparecer unidade que não bate: mesma resposta da pessoa
    det = api("GET", f"/api/purchasing/lists/{r['id']}")[1]; por_linha = {rows[i]["line"]["id"]: n for (n, *_), i in zip(linhas, par) if i is not None}
    for x in det["rows"]:
        if "unit_mismatch" in x["flags"]: muda(x["line"]["id"], factor=8 if "INDUSTRIAL" in por_linha.get(x["line"]["id"], "") else 1)
    if any("box_without_content" in x["flags"] and x["line"].get("price") for x in det["rows"]):
        c, d = api("POST", f"/api/purchasing/lists/{r['id']}/skip-box", {"version": versao}); m["acoes"] += 1
        check(f"{titulo}: 'não compramos por caixa' de uma vez", c == 200, (c, d))
    det = api("GET", f"/api/purchasing/lists/{r['id']}")[1]
    m["sem_acao_por_linha"] = len(rows) - m["acoes"]
    aprovar = [x["line"]["id"] for x in det["rows"] if x["approvable"] and x["line"]["status"] == "pending"]
    c, a = api("POST", f"/api/purchasing/lists/{r['id']}/approve", {"version": det["list"]["version"], "lineIds": aprovar, "reason": "teste de aprendizado"}); m["acoes"] += 1
    m["aprovadas"] = (a or {}).get("applied", 0) if c == 200 else f"erro {c} {a}"
    m["restaram"] = sorted({x["reason"] for x in det["rows"] if x["line"]["status"] == "pending" and not x["approvable"]})
    medidas.append(m)
    print(f"\n== {titulo}: {seg:.1f} s | {m['lidas']} linhas de {m['linhas']} | identificados {m['identificados']} | preços certos {m['precos']} | ligou sozinho certo {m['auto_certas']} de {m['recorrentes']} recorrentes ({100 * m['auto_certas'] / max(1, m['recorrentes']):.1f}%), errado {len(m['auto_erradas'])} | pendentes {m['pendentes']} | ações da pessoa {m['acoes']} | aprovadas {m['aprovadas']} {m['restaram']}")
    print("     motivos:", ", ".join(f"{x['label']} {x['count']}" for x in m["motivos"]))
    faltou = [f"{n} (lido {rows[i]['line']['name'] if i is not None else '—'}, {rows[i]['line']['match'] if i is not None else ''})" for (n, *_), i in zip(linhas, par) if n in recorrente and not (i is not None and rows[i].get("product"))]
    if faltou and len(faltou) < 40: print("     sem ligação:", "; ".join(faltou))
    check(f"{titulo}: nenhuma ligação errada", not m["auto_erradas"], m["auto_erradas"])
    check(f"{titulo}: nenhum preço errado sem aviso e nenhuma linha sumida", not m["preco_errado_calado"], m["preco_errado_calado"])
    return m

muda_preco = lambda ls: [[n, u, f"{max(.5, round(float(p) * rnd.uniform(.88, 1.12), 1)):.2f}", f"{round(float(c) * rnd.uniform(.9, 1.1)):.2f}" if c else ""] for n, u, p, c in ls]
um = rodada("1 tabela original", real, open(sys.argv[3], "rb").read())
dois = muda_preco(real); m2 = rodada("2 preços novos", dois, jpg(desenha(dois)))
tres = muda_preco(real); rnd.shuffle(tres); m3 = rodada("3 ordem trocada", tres, jpg(desenha(tres)))
# 4: seis ausentes, quatro novos, quatro com unidade ou embalagem diferente
quatro = muda_preco(real); del quatro[10:16]
troca = {"ACELGA": "KG", "KIWI VERDE BDJ": "300 GR", "COCO VERDE": "20 UND", "PEPINO COMUM": "UND"}
mudou = [l[0] for l in quatro if l[0] in troca]
for l in quatro: l[1] = troca.get(l[0], l[1])
inedito = [["ROMÃ IMPORTADA", "KG", "22.90", "210.00"], ["CEBOLA NACIONAL CX 5", "KG", "11.20", "215.00"], ["MANGA ROSA", "KG", "8.40", ""], ["CEBOLA CHATA", "KG", "9.90", "180.00"]]
for l in inedito: destino[l[0]] = cria(l[0], l[1]); quatro.insert(rnd.randrange(len(quatro)), l)
m4 = rodada("4 novos, ausentes e unidade trocada", quatro, jpg(desenha(quatro)), set(mudou) | {l[0] for l in inedito})
# 5: a mesma tabela fotografada: maior, torta, com sombra e menos contraste
cinco = muda_preco([l for l in quatro])
im = desenha(cinco, 1100).rotate(1.1, Image.BICUBIC, expand=True, fillcolor=(205, 200, 190)); w, h = im.size
luz = Image.linear_gradient("L").rotate(90).resize((w, h)).point(lambda v: int(255 - v * .4)); im = ImageChops.multiply(im, Image.merge("RGB", (luz, luz, luz))).filter(ImageFilter.GaussianBlur(.7))
m5 = rodada("5 foto torta, com sombra", cinco, jpg(im, 72))

def meta(m): return 100 * m["auto_certas"] / m["recorrentes"]
print()
for m in (m2, m3, m4, m5): check(f"{m['rodada']}: pelo menos 95% dos recorrentes ligados sozinhos ({meta(m):.1f}%)", meta(m) >= 95)
if len(sys.argv) > 5: json.dump(medidas, open(sys.argv[5], "w", encoding="utf8"), ensure_ascii=False, indent=1)
print(f"\nprodutos cadastrados no banco de teste: {novos}\n{total - len(fails)}/{total} no aprendizado"); sys.exit(1 if fails else 0)
