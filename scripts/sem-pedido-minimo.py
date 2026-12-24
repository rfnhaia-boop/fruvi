"""Zera o pedido mínimo num servidor de teste, para roteiros que fazem pedidos pequenos. Só local.
Uso: python scripts/sem-pedido-minimo.py http://localhost:5181"""
import json, sys, urllib.request

base = sys.argv[1].rstrip("/")
if "//localhost" not in base and "//127.0.0.1" not in base: sys.exit("Só em servidor local.")

def api(method, path, body, token=None):
    headers = {"Content-Type": "application/json", **({"Authorization": f"Bearer {token}"} if token else {})}
    request = urllib.request.Request(base + path, method=method, data=json.dumps(body).encode(), headers=headers)
    return json.loads(urllib.request.urlopen(request, timeout=30).read())

token = api("POST", "/api/auth/login", {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]
api("PUT", "/api/config", {"minOrderValue": 0}, token)
print("pedido mínimo zerado para os testes")
