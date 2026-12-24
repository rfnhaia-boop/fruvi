"""Fase 04G: inventário do catálogo, separando o que o sistema resolve do que depende de uma pessoa. Só lê; não muda nada e não escreve custo nem nome de fornecedor.
Uso: python -X utf8 scripts/inventario-catalogo.py http://127.0.0.1:5191 saida.csv [cópia-da-loja-publicada.json]"""
import collections, csv, json, sys, urllib.request
BASE, SAIDA = sys.argv[1].rstrip("/"), sys.argv[2]; assert BASE.split("//")[1].split(":")[0] in ("localhost", "127.0.0.1"), "somente servidor local"
def api(m, p, t=None, b=None):
    r = urllib.request.Request(BASE + p, method=m, data=json.dumps(b).encode() if b else None, headers={"Content-Type": "application/json", **({"Authorization": "Bearer " + t} if t else {})})
    with urllib.request.urlopen(r, timeout=60) as x: return json.loads(x.read())
adm = api("POST", "/api/auth/login", None, {"email": "rafael@fruvi.com.br", "password": "fruvi123"})["token"]
rows = api("GET", "/api/catalog/products", adm); no_ar = {p["id"]: p for p in json.load(open(sys.argv[3], encoding="utf8"))} if len(sys.argv) > 3 else None
fotos = collections.Counter(r["imageKey"] for r in rows if r.get("imageKey"))
def pend(r):
    falta = {p["key"] for p in r["pending"]}; auto, gus, raf = [], [], []
    # custo e fornecedor entram sozinhos quando a tabela do fornecedor é aplicada
    if not r.get("cost"): auto.append("custo (vem da tabela do fornecedor)")
    if "supplier" in falta: auto.append("fornecedor (vem do vínculo com a tabela)")
    if r["imageStatus"] != "approved": gus.append("aprovar ou trocar a foto")
    if r["sharedImage"]: gus.append("decidir se a foto dividida serve")
    if "presentation" in falta: raf.append("dizer como chega ao cliente")
    if r["state"] == "paused": raf.append("voltar a vender ou arquivar")
    return auto, gus, raf
c, linhas = collections.Counter(), []
for r in sorted(rows, key=lambda r: r["name"]):
    auto, gus, raf = pend(r); falta = {p["key"] for p in r["pending"]}
    c["total"] += 1; c["situação: " + r["stateLabel"]] += 1; c["sem apresentação"] += "presentation" in falta; c["sem custo"] += not r.get("cost"); c["sem fornecedor"] += "supplier" in falta
    c["sem foto aprovada"] += r["imageStatus"] != "approved"; c["usam foto dividida"] += r["sharedImage"]; c["pendência automática"] += bool(auto); c["decisão do Gustavo"] += bool(gus); c["decisão do Rafael"] += bool(raf)
    linhas.append([r["id"], r["name"], r["category"], r["unit"], r["stateLabel"], {"approved": "aprovada", "missing": "sem foto"}.get(r["imageStatus"], "sem aprovação"), f"dividida com {fotos[r['imageKey']] - 1}" if r["sharedImage"] else "própria",
        "falta" if "presentation" in falta else "ok", "ok" if r.get("cost") else "falta", "falta" if "supplier" in falta else "ok", "" if no_ar is None else "sim" if r["id"] in no_ar else "não", " + ".join(auto), " + ".join(gus), " + ".join(raf)])
c["fotos usadas em mais de um produto"] = sum(n > 1 for n in fotos.values())
with open(SAIDA, "w", newline="", encoding="utf-8-sig") as f: w = csv.writer(f, delimiter=";"); w.writerow("codigo produto categoria unidade situacao foto foto_dividida apresentacao custo fornecedor na_loja_publicada_14_12 pendencia_automatica decisao_gustavo decisao_rafael".split()); w.writerows(linhas)
for k, v in sorted(c.items(), key=lambda x: (x[0] != "total", x[0])): print(f"{v:4}  {k}")
if no_ar is not None: ids = {r["id"] for r in rows}; print(f"loja publicada (cópia de 14/12): {len(no_ar)} produtos; só lá: {sorted(set(no_ar) - ids)}; só aqui: {sorted(ids - set(no_ar))}")
