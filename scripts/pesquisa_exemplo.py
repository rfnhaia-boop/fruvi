"""Monta um resultado fictício para o pedido de pesquisa informado: 15 produtos, 10 encontrados, 2 não encontrados, 1 bloqueado e 2 em dúvida.
Lojas, preços e endereços são inventados para teste (domínio .example não existe). Nunca usar como preço real.
Uso: python scripts/pesquisa_exemplo.py pedido.json resultado.json"""
import datetime, json, sys

STORES = [("Mercado Alfa", "mercadoalfa.example", "store_site"), ("Mercado Beta", "mercadobeta.example", "public_catalog"), ("Mercado Gama", "mercadogama.example", "flyer")]


def finding(item, store, price, day, **more):
    name, host, source = store
    weight = item["saleUnit"].lower().replace(" ", "")
    unit, qty, pack = "un", 1, "loose"
    if weight.endswith("kg") or "kg" in weight:
        unit = "kg"
    elif weight.startswith("bandeja"):
        digits = "".join(c for c in weight if c.isdigit())
        unit, qty, pack = ("g", int(digits), "tray") if digits else ("un", 1, "tray")
    elif weight.endswith("g") and weight[:-1].isdigit():
        unit, qty, pack = "g", int(weight[:-1]), "pack"
    slug = "-".join(item["name"].lower().split())
    return {"establishment": name, "region": "Jundiaí/SP", "productName": f'{item["name"]} {item["saleUnit"]}', "variety": item.get("variety", ""), "classification": item.get("classification", "conventional"),
            "unit": unit, "quantity": qty, "packaging": pack, "wholesale": False, "normalPrice": f"{price:.2f}", "promoPrice": None, "conditionType": "none", "promoCondition": "",
            "collectedOn": day, "validUntil": None, "sourceUrl": f"https://{host}/produto/{slug}", "sourceType": source, "evidence": "preço fictício de teste exibido na página do produto", "confidence": "high", **more}


def build(request, result_id="rs_exemplo-ficticio-1", base=None):
    """base: preço de partida por itemId, só para o teste ficar na mesma ordem de grandeza."""
    day = (datetime.datetime.utcnow() - datetime.timedelta(hours=3)).date().isoformat()
    items = []
    for n, item in enumerate(request["items"][:15]):
        price = (base or {}).get(item["itemId"], 7.5 + n * 0.4)
        a, b, c = (finding(item, s, round(price * k, 2), day) for s, k in zip(STORES, (1.12, 1.18, 1.25)))
        if n < 10:
            found = [a, b, c]
            if n == 1:   # clube: o preço normal fica separado
                c.update(promoPrice=f"{price * 0.9:.2f}", conditionType="club", promoCondition="só para clube")
            if n == 2:   # abaixo da metade das outras lojas
                c["normalPrice"] = f"{price * 0.35:.2f}"
            if n == 3:   # vírgula no lugar do ponto: precisa de correção
                c["normalPrice"] = f"{price:.2f}".replace(".", ",")
            items.append({"itemId": item["itemId"], "status": "found", "findings": found})
        elif n < 12:
            items.append({"itemId": item["itemId"], "status": "not_found", "reason": "nenhuma loja da região mostra preço aberto", "findings": []})
        elif n == 12:
            items.append({"itemId": item["itemId"], "status": "blocked", "reason": "o site pede cadastro para mostrar preço", "findings": []})
        else:
            items.append({"itemId": item["itemId"], "status": "ambiguous", "reason": "o anúncio não deixa clara a variedade", "findings": [a]})
    return {"schema": "fruvi.research.result/1", "requestId": request["requestId"], "resultId": result_id, "completedAt": datetime.datetime.utcnow().strftime("%Y-%m-%dT%H:%M:%SZ"),
            "origin": "exemplo fictício", "items": items}


if __name__ == "__main__":
    with open(sys.argv[1], encoding="utf-8") as f:
        request = json.load(f)
    with open(sys.argv[2], "w", encoding="utf-8", newline="\n") as f:
        json.dump(build(request), f, ensure_ascii=False, indent=2)
