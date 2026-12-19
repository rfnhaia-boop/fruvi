#!/usr/bin/env bash
# Prova que um backup volta: restaura num banco e numa pasta descartáveis, sem tocar na produção.
#   uso: BACKUP_PASSFILE=... restaurar-teste.sh /caminho/fruvi-AAAAMMDD-HHMMSS
set -euo pipefail
export MSYS_NO_PATHCONV=1
: "${BACKUP_PASSFILE:?defina BACKUP_PASSFILE}"
BASE=${1:?informe o caminho do backup sem a extensão}
(cd "$(dirname "$BASE")" && sha256sum -c "$(basename "$BASE").sha256")
ID="fruvi-restauracao-$$"
limpar() { docker rm -f "$ID" >/dev/null 2>&1 || true; docker volume rm "$ID" >/dev/null 2>&1 || true; }
trap limpar EXIT
abrir() { openssl enc -d -aes-256-cbc -pbkdf2 -iter 200000 -pass "file:$BACKUP_PASSFILE" -in "$1"; }

# sem rede: o banco de teste não conversa com nada
docker run -d --name "$ID" --network none -e POSTGRES_PASSWORD=descartavel -e POSTGRES_DB=restauracao postgres:16-alpine >/dev/null
for _ in $(seq 60); do docker exec "$ID" pg_isready -h 127.0.0.1 -U postgres -d restauracao >/dev/null 2>&1 && break; sleep 1; done
abrir "$BASE.db.enc" | docker exec -i "$ID" pg_restore -U postgres -d restauracao --no-owner --no-privileges --exit-on-error
echo "linhas por tabela:"
docker exec "$ID" psql -U postgres -d restauracao -At -c "select table_name||' '||(xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I', table_name), false, true, '')))[1]::text from information_schema.tables where table_schema='public' order by 1"

docker volume create "$ID" >/dev/null
abrir "$BASE.midia.enc" | docker run --rm -i -v "$ID:/m" postgres:16-alpine tar -C /m -xzf -
echo "fotos restauradas: $(docker run --rm -v "$ID:/m:ro" postgres:16-alpine sh -c 'find /m -type f | wc -l')"
echo "RESTAURACAO OK"
