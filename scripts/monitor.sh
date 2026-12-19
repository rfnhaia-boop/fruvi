#!/usr/bin/env bash
# Vigia a loja a partir do próprio servidor (cron a cada 5 minutos). Só lê.
#   */5 * * * * ALERTA_CMD='/opt/scripts/avisar.sh' /opt/fruvi/scripts/monitor.sh
# ALERTA_CMD recebe a mensagem como argumento; sem ele, só registra no log do sistema.
set -uo pipefail
URL=${URL:-http://127.0.0.1:5080/health}
CONTAINER=${CONTAINER:-fruvi-api}
BACKUP_DIR=${BACKUP_DIR:-/opt/backups/externo}
problemas=()
curl -fsS -m 10 "$URL" 2>/dev/null | grep -q '"healthy"' || problemas+=("a API não responde saudável")
erros=$(docker logs --since 5m "$CONTAINER" 2>&1 | grep -cE '^(fail|crit):' || true)
[ "${erros:-0}" -lt 5 ] || problemas+=("$erros erros nos últimos 5 minutos")
disco=$(df --output=pcent / | tail -1 | tr -dc 0-9)
[ "$disco" -lt 85 ] || problemas+=("disco em ${disco}%")
if [ -d "$BACKUP_DIR" ] && [ -z "$(find "$BACKUP_DIR" -name '*.db.enc' -mtime -2 2>/dev/null)" ]; then
  problemas+=("sem backup cifrado nas últimas 48 horas")
fi
[ ${#problemas[@]} -eq 0 ] && exit 0
msg="Fruvi: $(IFS=';'; echo "${problemas[*]}")"
logger -t fruvi-monitor "$msg" 2>/dev/null || echo "$msg" >&2
[ -z "${ALERTA_CMD:-}" ] || "$ALERTA_CMD" "$msg"
exit 1
