"""Inventário das imagens do projeto (não apaga nada).

Gera backend/src/Fruvi.Api/Catalog/images-manifest.json, que o servidor usa como acervo base:
chave, tamanho, resolução, hash do conteúdo e hash visual. Rodar depois de mexer em assets/.
"""
import base64, hashlib, io, json, pathlib
from PIL import Image

root = pathlib.Path(__file__).resolve().parent.parent
embedded = json.loads((root / "assets/images.json").read_text(encoding="utf-8-sig"))
files = json.loads((root / "assets/fotos.json").read_text(encoding="utf-8-sig"))

def dhash(img):
    g = img.convert("L").resize((9, 8), Image.LANCZOS)
    px = g.load()
    bits = 0
    for y in range(8):
        for x in range(8):
            bits = (bits << 1) | (px[x, y] > px[x + 1, y])
    return f"{bits:016x}"

def read(data):
    img = Image.open(io.BytesIO(data))
    img.load()
    return img

out = []
for key in sorted(set(embedded) | set(files)):
    if key in files:
        small = root / "assets" / files[key]
        big = small.with_name(small.name.replace(".webp", ".hd.webp"))
        source = big if big.exists() else small
        data, kind, path = source.read_bytes(), "file", files[key]
    else:
        data, kind, path = base64.b64decode(embedded[key].split(",", 1)[1]), "embedded", ""
    try:
        img = read(data)
    except Exception as error:  # foto quebrada aparece no inventário
        out.append({"key": key, "kind": kind, "path": path, "broken": str(error)[:80], "width": 0, "height": 0, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest(), "dhash": ""})
        continue
    out.append({"key": key, "kind": kind, "path": path, "width": img.width, "height": img.height, "bytes": len(data),
                "sha256": hashlib.sha256(data).hexdigest(), "dhash": dhash(img)})

target = root / "backend/src/Fruvi.Api/Catalog/images-manifest.json"
target.write_text(json.dumps(out, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
print(len(out), "imagens;", sum(1 for x in out if x["kind"] == "file"), "em arquivo;", sum(1 for x in out if x.get("broken")), "quebradas")
