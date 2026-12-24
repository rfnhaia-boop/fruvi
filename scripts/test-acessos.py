"""Fase 04F: varre TODAS as rotas do sistema e confere quem consegue entrar em cada uma.
Uso: python scripts/test-acessos.py http://localhost:5191   (servidor local em Development, banco descartável)
A lista de rotas vem do próprio servidor: rota nova sem proteção aparece aqui sozinha."""
import json, re, sys, uuid, urllib.request, urllib.error, concurrent.futures as cf

BASE = sys.argv[1]
if not BASE.startswith(("http://localhost", "http://127.0.0.1")): sys.exit("Só em servidor local.")

def api(method, path, token=None, body=None, ip="10.0.0.1"):
    req = urllib.request.Request(BASE + path, method=method, data=json.dumps(body).encode() if body is not None else None, headers={"Content-Type": "application/json", "X-Forwarded-For": ip})
    if token: req.add_header("Authorization", "Bearer " + token)
    try:
        with urllib.request.urlopen(req, timeout=40) as r: raw, code = r.read(), r.status
    except urllib.error.HTTPError as e: raw, code = e.read(), e.code
    try: return code, json.loads(raw)
    except ValueError: return code, None

ABERTAS = [r"^/health$", r"^/$", r"^/api/auth/(providers|google|register|login|forgot-password|reset-password)$", r"^/api/products$", r"^/api/media(/\{key\})?$",
           r"^/api/campaigns$", r"^/api/coupons(/evaluate)?$", r"^/api/delivery/(availability|coverage|slots|zones)$", r"^/api/state/bootstrap$", r"^/api/push/key$",
           r"^/api/algorithms/(bulk-tier|events|price-cart|recommend|replenishment)$", r"^/api/events", r"^/api/geo/", r"^/api/payments/webhook", r"^/api/pay/return", r"^/api/webhooks/",
           r"^/api/team/(decide|review|google|request)$"]  # aprovação por link de uso único: o próprio código do link é a chave
CLIENTE = [r"^/api/auth/(me|renew|change-password|logout-all)$", r"^/api/(profile|favorites|orders|push|conversations|fornecedor|team/request|payments|account|me)\b", r"^/api/staff/me$", r"^/api/team/access$", r"^/api/delivery/reverse$"]
SEGREDO = re.compile(r"^(.*unitcost.*|cost|boxcost|markup.*|supplier.*|margin.*|contribution.*|protectedfloor|passwordhash|tokenversion|feeamount|netamount|.*secret.*)$", re.I)

def campos(n):
    if isinstance(n, dict):
        for k, v in n.items():
            if v not in (None, "", 0, 0.0, [], {}): yield k
            yield from campos(v)
    elif isinstance(n, list):
        for v in n: yield from campos(v)

doc = api("GET", "/swagger/v1/swagger.json")[1]
rotas = sorted((m.upper(), p) for p, ms in doc["paths"].items() for m in ms)
_, reg = api("POST", "/api/auth/register", body={"name": "Curioso", "email": f"cur-{uuid.uuid4().hex[:8]}@exemplo.test", "password": "Teste12345"})
cliente = reg["token"]
erros, vaz, livres, do_cliente = [], [], [], []

def testa(par):
    m, p = par
    url = re.sub(r"\{[^}]*\}", "1", p); corpo = None if m in ("GET", "DELETE") else {}
    out = []
    for quem, tok in (("visitante", None), ("cliente", cliente)):
        if quem == "cliente" and re.search(r"logout-all|change-password", p): continue
        code, data = api(m, url, tok, corpo, f"10.{'1' if tok else '2'}.{abs(hash(p)) % 250}.{abs(hash(m)) % 250}")
        out.append((quem, m, p, code, sorted({k for k in campos(data) if SEGREDO.match(k)})))
    return out

with cf.ThreadPoolExecutor(8) as pool:
    for linhas in pool.map(testa, rotas):
        for quem, m, p, code, seg in linhas:
            entrou = code not in (401, 403)
            aberta = any(re.search(r, p) for r in ABERTAS)
            if code == 429: erros.append(f"{quem} {m} {p}: limite de chamadas, não testado")
            elif code >= 500: erros.append(f"{quem} {m} {p}: erro {code}")
            elif entrou and quem == "visitante" and not aberta: erros.append(f"visitante entrou em {m} {p} ({code})")
            elif entrou and quem == "cliente" and not aberta and not any(re.search(r, p) for r in CLIENTE): erros.append(f"cliente entrou em {m} {p} ({code})")
            elif entrou: (livres if quem == "visitante" else do_cliente).append(f"{m} {p} {code}")
            if entrou and seg: vaz.append(f"{quem} {m} {p}: {seg}")
for t, l in (("Abertas a visitante", livres), ("Abertas a cliente", do_cliente), ("Campos internos na resposta", vaz), ("PROBLEMAS", erros)):
    print(f"\n{t}: {len(l)}"); [print("  " + x) for x in l]
print(f"\n{len(rotas) * 2 - 2 - len(erros)}/{len(rotas) * 2 - 2} combinações de rota e pessoa corretas; {len(vaz)} respostas com campo interno")
sys.exit(1 if erros or vaz else 0)
