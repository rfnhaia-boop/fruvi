"""Catálogo de ponta a ponta pela API (só em servidor local de teste, com banco descartável).
Uso: python -X utf8 scripts/test-catalogo.py http://localhost:5190"""
import base64, io, json, random, sys, time, urllib.error, urllib.request
from PIL import Image

BASE = sys.argv[1].rstrip("/")
assert "localhost" in BASE or "127.0.0.1" in BASE, "somente servidor local"
total, fails = 0, []


def call(method, path, token=None, body=None, raw=False):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    req = urllib.request.Request(BASE + path, method=method, headers=headers, data=None if body is None else json.dumps(body).encode())
    for _ in range(3):
        try:
            with urllib.request.urlopen(req, timeout=90) as r:
                data = r.read()
                return r.status, data if raw else (json.loads(data) if data[:1] in (b"{", b"[") else None)
        except urllib.error.HTTPError as e:
            if e.code == 429:
                time.sleep(61)
                continue
            data = e.read()
            return e.code, data if raw else (json.loads(data) if data[:1] == b"{" else None)
    return 429, None


def check(name, ok, detail=""):
    global total
    total += 1
    print(("ok   " if ok else "FALHA ") + name, "" if ok else detail)
    if not ok:
        fails.append(name)


def photo(size, seed):
    rnd = random.Random(seed)
    img = Image.new("RGB", (8, 8))
    img.putdata([tuple(rnd.randrange(256) for _ in range(3)) for _ in range(64)])
    img = img.resize(size, Image.NEAREST)
    exif = Image.Exif()
    exif[0x010F] = "CAMERA-SECRETA"
    out = io.BytesIO()
    img.save(out, "JPEG", quality=90, exif=exif)
    return out.getvalue()


owner = call("POST", "/api/auth/login", body={"email": "rafael@fruvi.com.br", "password": "fruvi123"})[1]["token"]
run = str(int(time.time()))
store = lambda: call("GET", "/api/state/bootstrap")[1]
rows = lambda: {r["id"]: r for r in call("GET", "/api/catalog/products", owner)[1]}

# cadastro
name = f"Pitanga Teste {run}"
code, made = call("POST", "/api/catalog/drafts", owner, {"name": name, "unit": "Bandeja 200g", "category": "frutas"})
pid = (made or {}).get("id")
check("rascunho criado", code == 200 and pid, code)
check("rascunho fora da loja", name not in json.dumps(store(), ensure_ascii=False) and name not in json.dumps(call("GET", "/api/products")[1], ensure_ascii=False))
check("rascunho sem preço não publica", call("POST", f"/api/catalog/products/{pid}/state", owner, {"state": "active"})[0] == 400)
check("mesmo nome e unidade não duplica", call("POST", "/api/catalog/drafts", owner, {"name": name.upper(), "unit": "bandeja 200g"})[0] == 409)
alias = f"cerejinha{run}"
check("ficha salva", call("PATCH", f"/api/catalog/products/{pid}", owner, {"aliases": [alias], "supplierName": "SEGREDO DO FORNECEDOR", "weightGrams": 200, "description": "Bandeja com 200 g."})[0] == 200)
check("custo e preço pela rota de sempre", call("PATCH", f"/api/products/{pid}", owner, {"price": 9.9, "cost": 5, "quantity": 10, "reason": "correcao"})[0] in (200, 400))
if rows()[pid]["price"] == 0:
    reasons = call("PATCH", f"/api/products/{pid}", owner, {"price": 9.9})[1]["reasons"]
    first = reasons[0]
    key = first if isinstance(first, str) else first.get("id") or first.get("key") or first.get("code")
    check("preço com motivo", call("PATCH", f"/api/products/{pid}", owner, {"price": 9.9, "cost": 5, "quantity": 10, "reason": key})[0] == 200)
check("publicado", call("POST", f"/api/catalog/products/{pid}/state", owner, {"state": "active"})[0] == 200)
public = store()
mine = next((p for p in public["products"] if p["id"] == pid), {})
check("aparece na loja", mine.get("active") is True)
check("apelido vai para a busca da loja", alias in (mine.get("searchTerms") or ""))
check("busca pública acha pelo apelido", any(p["id"] == pid for p in call("GET", f"/api/products?q={alias}")[1]))
text = json.dumps(public, ensure_ascii=False)
check("loja sem dado interno", not any(w in text for w in ("SEGREDO DO FORNECEDOR", '"cost"', '"markupPct"', "mainSupplierId", "rejectReason", "aiGenerated", "supplierName", "decidedBy")))
check("esgotado some da loja", call("PATCH", f"/api/products/{pid}/stock", owner, {"quantity": 0})[0] == 200 and not next(p for p in store()["products"] if p["id"] == pid)["active"])
check("situação esgotado", rows()[pid]["state"] == "unavailable")
call("PATCH", f"/api/products/{pid}/stock", owner, {"quantity": 10})

# fotos
raw = photo((1600, 1200), run)
body = {"dataUrl": "data:image/jpeg;base64," + base64.b64encode(raw).decode(), "fileName": "p.jpg", "label": "Pitanga", "aiGenerated": True}
code, up = call("POST", "/api/catalog/images", owner, body)
check("foto enviada", code == 200 and not up["reused"], code)
check("mesma foto reaproveitada", call("POST", "/api/catalog/images", owner, body)[1]["key"] == up["key"])
check("foto em conferência fechada para visitante", call("GET", up["url"], raw=True)[0] == 404)
big = call("GET", up["url"], owner, raw=True)[1]
small = call("GET", up["url"] + "?w=240", owner, raw=True)[1]
check("versões em webp, menor é menor", big[:4] == b"RIFF" and small[:4] == b"RIFF" and len(small) < len(big) and max(Image.open(io.BytesIO(small)).size) == 240)
check("sem dado da câmera na versão pública", b"CAMERA-SECRETA" in raw and b"CAMERA-SECRETA" not in big)
check("original não é público", call("GET", f"/api/media/originals%2F{up['key']}.jpg")[0] == 404 and call("GET", f"/originals/{up['key']}.jpg", raw=True)[1][:2] != b"\xff\xd8")
public_keys = lambda: {m["key"] for m in call("GET", "/api/media")[1]}
check("foto em revisão fora da lista aberta", up["key"] not in public_keys())
check("arquivo falso recusado", call("POST", "/api/catalog/images", owner, {"dataUrl": "data:image/png;base64," + base64.b64encode(b"<svg onload=alert(1)>").decode()})[0] == 400)
check("reprovar pede motivo", call("POST", f"/api/catalog/images/{up['key']}/review", owner, {"status": "rejected"})[0] == 400)
check("reprovada", call("POST", f"/api/catalog/images/{up['key']}/review", owner, {"status": "rejected", "reason": "teste"})[0] == 200)
check("reprovada não entra no produto", call("POST", f"/api/catalog/images/{up['key']}/assign", owner, {"productId": pid})[0] == 400)
check("aprovada", call("POST", f"/api/catalog/images/{up['key']}/review", owner, {"status": "approved"})[0] == 200)
check("aprovada entra na lista aberta", up["key"] in public_keys())
check("vira principal", call("POST", f"/api/catalog/images/{up['key']}/assign", owner, {"productId": pid})[0] == 200 and rows()[pid]["imageKey"] == up["key"])
history = call("GET", f"/api/catalog/products/{pid}", owner)[1]["history"]
check("histórico com autor", len(history) == 1 and history[0]["by"])
check("volta à anterior", call("POST", f"/api/catalog/products/{pid}/image/restore", owner, {"changeId": history[0]["id"]})[0] == 200 and rows()[pid]["imageStatus"] == "missing")
check("fotos do app intactas", all(i["products"] is not None for i in call("GET", "/api/catalog/images", owner)[1]["images"]))

# categorias
cats = {c["key"]: c for c in public["categories"]}
check("categorias na loja, sem repetir", len({c["name"] for c in cats.values()}) == len(cats) and not cats["ovos"]["visible"])
check("nome repetido recusado", call("POST", "/api/catalog/categories", owner, {"name": "verduras"})[0] == 409)
check("oculta e volta", call("POST", "/api/catalog/categories", owner, {"key": "temperos", "visible": False})[0] == 200
      and not next(c for c in store()["categories"] if c["key"] == "temperos")["visible"]
      and call("POST", "/api/catalog/categories", owner, {"key": "temperos", "visible": True})[0] == 200)

# coleta de busca
call("POST", "/api/events", body={"sessionId": "sessao-" + run, "consent": True, "events": [{"type": "search_no_result", "query": q} for q in (f"lichia{run[-3:]}x", "fulano@exemplo.com", "11 98888-7777")]})
misses = json.dumps(call("GET", "/api/catalog/searches", owner)[1])
check("busca sem resultado aparece, sem dado pessoal", "lichia" in misses and "exemplo" not in misses and "98888" not in misses, misses)

# arquivar em vez de apagar
code, gone = call("DELETE", f"/api/products/{pid}", owner)
check("produto com histórico é arquivado", code == 200 and gone["archived"], code)
check("arquivado não volta pelo botão", call("PATCH", f"/api/products/{pid}/toggle", owner)[0] == 409)
check("reativa pela ficha", call("POST", f"/api/catalog/products/{pid}/state", owner, {"state": "paused"})[0] == 200)
code, free = call("POST", "/api/catalog/drafts", owner, {"name": f"Sem Uso {run}", "unit": "1 un"})
check("sem histórico pode ser apagado", call("DELETE", f"/api/products/{free['id']}", owner)[0] == 204 and free["id"] not in rows())

# inventário
check("inventário só para a equipe", call("GET", "/api/catalog/inventory.csv")[0] == 401)
csv = call("GET", "/api/catalog/inventory.csv", owner, raw=True)[1].decode("utf-8-sig")
check("inventário sem custo nem fornecedor", csv.startswith("tipo;codigo") and "SEGREDO" not in csv)
check("10 fotos esperadas", csv.count("\nimagem esperada;") == 10)

print(f"\n{total - len(fails)}/{total} no catálogo")
sys.exit(1 if fails else 0)
