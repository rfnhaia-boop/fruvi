#!/usr/bin/env bash
# Backup cifrado do banco e das fotos, com cópia para fora do servidor. Só lê a produção.
#   BACKUP_PASSFILE  arquivo com a frase secreta (obrigatório; guarde uma cópia FORA do servidor)
#   BACKUP_REMOTO    destino externo do rclone (ex.: "cofre:fruvi") ou pasta montada fora do servidor
#   BACKUP_DIR (/opt/backups/externo) · DB_CONTAINER (fruvi-db) · MEDIA_VOLUME (fruvi_fruvi_media) · MANTER_DIAS (14)
set -euo pipefail
export MSYS_NO_PATHCONV=1
: "${BACKUP_PASSFILE:?defina BACKUP_PASSFILE}"
[ -s "$BACKUP_PASSFILE" ] || { echo "frase secreta vazia: $BACKUP_PASSFILE" >&2; exit 1; }
DIR=${BACKUP_DIR:-/opt/backups/externo}
DB=${DB_CONTAINER:-fruvi-db}
VOL=${MEDIA_VOLUME:-fruvi_fruvi_media}
docker volume inspect "$VOL" >/dev/null   # nome errado criaria um volume vazio e um backup sem fotos
umask 077
mkdir -p "$DIR"
NOME="fruvi-$(date -u +%Y%m%d-%H%M%S)"

cifrar() { openssl enc -aes-256-cbc -pbkdf2 -iter 200000 -salt -pass "file:$BACKUP_PASSFILE" -out "$1"; }
docker exec "$DB" sh -c 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc' | cifrar "$DIR/$NOME.db.enc"
docker run --rm -v "$VOL:/m:ro" postgres:16-alpine tar -C /m -czf - . | cifrar "$DIR/$NOME.midia.enc"
(cd "$DIR" && sha256sum "$NOME.db.enc" "$NOME.midia.enc" > "$NOME.sha256")

if [ -z "${BACKUP_REMOTO:-}" ]; then
  echo "AVISO: BACKUP_REMOTO vazio, a cópia ficou só neste servidor ($DIR/$NOME)" >&2
  exit 2
fi
if [ -d "$BACKUP_REMOTO" ]; then cp "$DIR/$NOME".* "$BACKUP_REMOTO/"
else rclone copy "$DIR" "$BACKUP_REMOTO" --include "$NOME.*"; fi
find "$DIR" -name 'fruvi-*' -type f -mtime "+${MANTER_DIAS:-14}" -delete
echo "ok $NOME"
