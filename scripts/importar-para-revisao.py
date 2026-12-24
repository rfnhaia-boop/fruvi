"""Envia uma pasta de fotos para a conferência do catálogo. Só em servidor local.
Nenhuma foto é aprovada nem ligada a produto: isso é feito por uma pessoa, na aba Conferência.
Uso: python -X utf8 scripts/importar-para-revisao.py http://localhost:5193 PASTA [--ia]
  --ia marca as fotos como feitas por inteligência artificial (use só se for verdade)."""
import base64, json, os, sys, urllib.request

base, pasta = sys.argv[1].rstrip("/"), sys.argv[2]
assert base.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
TIPOS = {".png": "image/png", ".jpg": "image/jpeg", ".jpeg": "image/jpeg", ".webp": "image/webp"}


def call(method, path, body=None, token=None):
    req = urllib.request.Request(base + path, method=method, data=None if body is None else json.dumps(body).encode(),
                                 headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + token} if token else {})})
    with urllib.request.urlopen(req, timeout=120) as r:
        return json.loads(r.read())


token = call("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]  # conta de teste do banco local
antes = {p["id"]: (p["price"], p["imageKey"], p["active"]) for p in call("GET", "/api/catalog/products", token=token)}
arquivos = sorted(f for f in os.listdir(pasta) if os.path.splitext(f)[1].lower() in TIPOS)
assert arquivos, "nenhuma foto na pasta"
for f in arquivos:
    nome, ext = os.path.splitext(f)
    dados = base64.b64encode(open(os.path.join(pasta, f), "rb").read()).decode()
    r = call("POST", "/api/catalog/images", {"dataUrl": f"data:{TIPOS[ext.lower()]};base64,{dados}", "fileName": f, "label": nome,
                                             "aiGenerated": True if "--ia" in sys.argv else None}, token)
    print(f"{f}: {'já estava no acervo' if r['reused'] else 'enviada'} · {r['width']}×{r['height']}{' · resolução baixa' if r['lowResolution'] else ''} · {r['key']}")

depois = {p["id"]: (p["price"], p["imageKey"], p["active"]) for p in call("GET", "/api/catalog/products", token=token)}
assert antes == depois, "algum produto mudou durante a importação"
print(f"{len(arquivos)} fotos na conferência, sem aprovação. Nenhum produto mudou.")
