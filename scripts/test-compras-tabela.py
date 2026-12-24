"""Fase 04F: a mesma tabela de fornecedor em todos os formatos, comparada linha a linha com a transcrição conferida.
Uso: python scripts/test-compras-tabela.py http://localhost:5240 transcricao.tsv [foto-original.jpg] [cruzamento.csv]
A tabela real é particular: os caminhos vêm de fora e nada dela é gravado no projeto."""
import base64, csv, io, json, re, sys, threading, time, unicodedata, urllib.request, urllib.error
from difflib import SequenceMatcher
import openpyxl
from PIL import Image, ImageDraw, ImageFont
from reportlab.lib.pagesizes import A4
from reportlab.pdfgen import canvas

BASE = sys.argv[1]
if not BASE.startswith(("http://localhost", "http://127.0.0.1")): sys.exit("Só em servidor local.")
real = [l.rstrip("\n").split("\t") for l in open(sys.argv[2], encoding="utf8") if l.strip()]
foto = sys.argv[3] if len(sys.argv) > 3 else None
esperado = {}
if len(sys.argv) > 4:
    for r in csv.DictReader(open(sys.argv[4], encoding="utf-8-sig"), delimiter=";"):
        esperado[r["texto_na_lista"]] = r["codigo"] if r["resultado"] == "ligada" else ""
fails, total = [], 0

def api(method, path, body=None, token=None):
    req = urllib.request.Request(BASE + path, method=method, data=json.dumps(body).encode() if body is not None else None, headers={"Content-Type": "application/json"})
    if token: req.add_header("Authorization", "Bearer " + token)
    try:
        with urllib.request.urlopen(req, timeout=100) as r: raw, code = r.read(), r.status
    except urllib.error.HTTPError as e: raw, code = e.read(), e.code
    return code, json.loads(raw) if raw[:1] in (b"{", b"[") else None

def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "ERRO ") + name + ("" if ok else f"  → {str(detail)[:300]}"))
    if not ok: fails.append(name)

tok = api("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
A = lambda m, p, b=None: api(m, p, b, tok)
sid = {}
for n in ("Formatos", "Fluxo", "Segundo"):
    c, s = A("POST", "/api/purchasing/suppliers", {"name": f"Fornecedor {n} {int(time.time())}", "defaultDiscountPct": 10})
    sid[n] = s["id"]
hoje = time.strftime("%Y-%m-%d")
br = lambda v: f"{float(v):.2f}".replace(".", ",")
plano = lambda s: re.sub(r"[^a-z0-9]+", " ", "".join(c for c in unicodedata.normalize("NFD", s.lower()) if unicodedata.category(c) != "Mn")).strip()
linhas = [[n, u, br(p), br(c) if c else ""] for n, u, p, c in real]
CAB = ["PRODUTO", "UNIDADE", "VALOR KG", "VALOR CAIXA"]

def xlsx():
    wb = openpyxl.Workbook(); ws = wb.active; ws.append(CAB)
    for n, u, p, c in real: ws.append([n, u, float(p), float(c) if c else None])
    b = io.BytesIO(); wb.save(b); return b.getvalue()
def xlsx_real():
    # como o fornecedor manda: título em cima, unidade na coluna "QUANTIDADE"
    wb = openpyxl.Workbook(); ws = wb.active; ws.append(["TABELA DE PREÇOS DO DIA"]); ws.append(["PRODUTO", "QUANTIDADE", "VALOR KG", "VALOR CAIXA"])
    for n, u, p, c in real: ws.append([n, u, float(p), float(c) if c else None])
    b = io.BytesIO(); wb.save(b); return b.getvalue()
def pdf():
    b = io.BytesIO(); c = canvas.Canvas(b, pagesize=A4); y = 800
    for l in [CAB] + linhas:
        for x, t in zip((40, 300, 380, 460), l): c.setFont("Helvetica", 9); c.drawString(x, y, t)
        y -= 14
        if y < 40: c.showPage(); y = 800
    c.save(); return b.getvalue()
def imagem():
    f = ImageFont.truetype("arial.ttf", 26); im = Image.new("RGB", (1500, 60 + 40 * (len(linhas) + 1)), "white"); d = ImageDraw.Draw(im)
    for i, l in enumerate([CAB] + linhas):
        for x, t in zip((30, 800, 1000, 1250), [l[0], l[1]] + [("R$ " + v if v and i else v) for v in l[2:]]): d.text((x, 20 + 40 * i), t, fill="black", font=f)
    b = io.BytesIO(); im.save(b, "PNG"); return b.getvalue()
def escaneado(png):
    b = io.BytesIO(); Image.open(io.BytesIO(png)).convert("RGB").save(b, "PDF", resolution=150); return b.getvalue()

def importa(quem, texto=None, nome=None, dados=None, scope="full"):
    corpo = {"supplierId": sid[quem], "tableDate": hoje, "scope": scope}
    corpo.update({"text": texto} if texto is not None else {"fileName": nome, "dataUrl": "data:application/octet-stream;base64," + base64.b64encode(dados).decode()})
    t = time.time(); code, r = A("POST", "/api/purchasing/lists", corpo)
    return code, r, time.time() - t

def mede(nome, resp, seg):
    code, r = resp
    if code != 200: check(f"{nome}: importa", False, (code, r)); return None
    det = A("GET", f"/api/purchasing/lists/{r['id']}")[1]; rows = det["rows"]
    livres = list(rows); m = dict(linhas=len(rows), nome=0, preco=0, unidade=0, caixa=0, errado=[], ligou=0, ligou_errado=[], ligar=0)
    for n, u, p, c in real:
        alvo = {plano(n), plano(n + " " + u), plano(re.sub(r"\s*\d+ KG$", "", n))}  # em texto solto a embalagem pode ficar no nome
        perto = lambda x: max(SequenceMatcher(None, a, plano(x["line"]["name"])).ratio() for a in alvo)
        best = max(livres, key=perto, default=None)
        if best is None or perto(best) < 0.75: m["errado"].append(f"faltou {n}"); continue
        livres.remove(best); L = best["line"]; m["nome"] += 1
        if L.get("price") is not None and abs(L["price"] - float(p)) < .005: m["preco"] += 1
        else: m["errado"].append(f"{n}: {p} lido {L.get('price')}")
        if (L.get("boxPrice") is None) == (not c) and (not c or abs(L["boxPrice"] - float(c)) < .005): m["caixa"] += 1
        # custo calculado aqui, sem usar o sistema: preço menos 10%, dividido pelo que vem na embalagem
        q = re.match(r"^(\d+) (KG|GR|UND|OVOS)$", u); pr = best.get("product")
        if best.get("netCost") is not None and pr and L.get("price") is not None and abs(L["price"] - float(p)) < .005:
            uq = plano(pr["unit"]); porcao = re.search(r"(\d+(?:[.,]\d+)?) ?(kg|g|un)", pr["unit"].lower()); vende = 1.0
            if porcao: vende = float(porcao[1].replace(",", ".")) / (1000 if porcao[2] == "g" else 1)
            tem = (int(q[1]) / (1000 if q[2] == "GR" else 1)) if q else 1.0
            certo = float(p) * .9 / tem * (vende if q or (u == "KG" and porcao) else 1)
            m["custo"] = m.get("custo", 0) + 1
            if abs(best["netCost"] - certo) > .006: m["custo_errado"] = m.get("custo_errado", []) + [f"{n} ({u} a {p}) custo {best['netCost']}, certo {certo:.2f} por {pr['unit']}"]
        cod = (best.get("product") or {}).get("id", "")
        if esperado.get(n): m["ligar"] += 1
        if cod and cod == esperado.get(n): m["ligou"] += 1
        elif cod: m["ligou_errado"].append(f"{n} → {cod} (certo: {esperado.get(n) or 'nenhum'})")
    auto = [x for x in rows if x["autoSelect"]]
    print(f"\n== {nome}: {seg:.1f} s | {m['linhas']} linhas lidas de {len(real)} | nome {m['nome']} | preço certo {m['preco']} | caixa certa {m['caixa']} | ligou sozinho certo {m['ligou']} de {m['ligar']}, errado {len(m['ligou_errado'])} | já marcadas para aprovar {len(auto)} | precisam de gente {len(rows) - len(auto)}")
    check(f"{nome}: custo por unidade de venda igual ao calculado fora ({m.get('custo', 0)} linhas)", not m.get("custo_errado"), m.get("custo_errado"))
    for e in (m["errado"][:12] + m["ligou_errado"][:12]): print("     ", e)
    print("      aviso ao usuário:", r["readNote"])
    m.update(det=det, id=r["id"], versao=det["list"]["version"]); return m

png = imagem()
for nome, args in (("texto colado", dict(texto="\n".join(f"{n};{u};{p};{c}" for n, u, p, c in linhas))), ("texto com tabulação", dict(texto="\n".join("\t".join(l) for l in linhas))),
                   ("mensagem solta", dict(texto="\n".join(f"{n} {u} R$ {p}" for n, u, p, c in linhas))),
                   ("CSV", dict(nome="t.csv", dados=("\n".join(";".join(l) for l in [CAB] + linhas)).encode("utf-8-sig"))), ("XLSX", dict(nome="t.xlsx", dados=xlsx())), ("XLSX como o fornecedor manda", dict(nome="r.xlsx", dados=xlsx_real())), ("PDF de texto", dict(nome="t.pdf", dados=pdf()))):
    c, r, s = importa("Formatos", **args); m = mede(nome, (c, r), s)
    if m: check(f"{nome}: 96 linhas com preço certo", m["linhas"] == len(real) and m["preco"] == len(real), (m["linhas"], m["preco"])); check(f"{nome}: nenhuma ligação errada", not m["ligou_errado"], m["ligou_errado"])
    if m and nome != "mensagem solta": check(f"{nome}: preço da caixa certo", m["caixa"] == len(real), m["caixa"])
for nome, arq, dados in (("foto limpa (gerada)", "t.png", png), ("PDF escaneado", "s.pdf", escaneado(png)), *([("FOTO ORIGINAL", "o.jpg", open(foto, "rb").read())] if foto else [])):
    c, r, s = importa("Formatos", nome=arq, dados=dados); m = mede(nome, (c, r), s)
    if m and not m["linhas"]: print(f"NÃO TESTADO  {nome}: este servidor não tem leitor de imagem; rode na imagem Docker")
    if m and m["linhas"]: check(f"{nome}: nenhum preço errado entra marcado para aprovar", not [e for e in m["errado"] if "lido" in e and any(x["autoSelect"] and plano(x["line"]["name"]) == plano(e.split(":")[0]) for x in m["det"]["rows"])], m["errado"])

print("\n== fluxo com 96 linhas")
txt = "\n".join(f"{n};{u};{p};{c}" for n, u, p, c in linhas)
antes = {p["id"]: (p["cost"], p["price"]) for p in A("GET", "/api/products")[1]}
_, r, _ = importa("Fluxo", txt); d = A("GET", f"/api/purchasing/lists/{r['id']}")[1]; auto = [x for x in d["rows"] if x["autoSelect"]]
res = [None, None]
def ap(i): res[i] = A("POST", f"/api/purchasing/lists/{r['id']}/approve", {"version": d["list"]["version"], "lineIds": [x["line"]["id"] for x in auto], "reason": "teste"})
ts = [threading.Thread(target=ap, args=(i,)) for i in (0, 1)]; [t.start() for t in ts]; [t.join() for t in ts]
aplic = sum((x[1] or {}).get("applied", 0) for x in res if x[0] == 200)
check("duas aprovações ao mesmo tempo aplicam uma vez", aplic == len(auto), res)
dep = {p["id"]: (p["cost"], p["price"]) for p in A("GET", "/api/products")[1]}
ids = {x["product"]["id"]: x["netCost"] for x in auto}
check("custo aplicado = tabela menos 10%", all(abs(dep[i][0] - c) < .0001 for i, c in ids.items()), [(i, dep[i][0], c) for i, c in ids.items() if abs(dep[i][0] - c) >= .0001][:5])
check("só os aprovados mudaram", all(dep[i][0] == antes[i][0] for i in antes if i not in ids))
check("preço de venda não mudou sozinho", all(dep[i][1] == antes[i][1] for i in antes))
c, r2, _ = importa("Fluxo", txt); d2 = A("GET", f"/api/purchasing/lists/{r2['id']}")[1] if c == 200 else None
check("arquivo repetido não reaplica (aponta sem mudança ou recusa)", c != 200 or not [x for x in d2["rows"] if x["autoSelect"] and x["direction"] in ("up", "down")], (c, d2 and len([x for x in d2['rows'] if x['autoSelect']])))
c, r3, _ = importa("Segundo", "\n".join(f"{n};{u};{br(float(p) * 0.9)}" for n, u, p, _ in real[:20])); d3 = A("GET", f"/api/purchasing/lists/{r3['id']}")[1]
check("segundo fornecedor convive com o primeiro", c == 200 and len(d3["rows"]) == 20)
v = A("GET", f"/api/purchasing/lists/{r['id']}")[1]["list"]["version"]
c, rv = A("POST", f"/api/purchasing/lists/{r['id']}/revert", {"version": v, "reason": "teste de reversão"})
fim = {p["id"]: p["cost"] for p in A("GET", "/api/products")[1]}
check("desfazer volta todos os custos", c == 200 and all(abs(fim[i] - antes[i][0]) < .0001 for i in antes), (c, rv))
print(f"\n{total - len(fails)}/{total} em compras"); sys.exit(1 if fails else 0)
