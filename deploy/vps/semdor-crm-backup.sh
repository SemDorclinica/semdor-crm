#!/bin/sh
# Backup diário do CRM (chamado pelo semdor-crm-backup.timer). Cria a cópia num destino
# NOVO com a data, confere, e guarda as 14 mais recentes. O CRM pode estar ligado.
# Copiar para FORA da VPS continua sendo tarefa à parte (docs/crm-vps-producao.md §8):
# este script não sabe se a pasta está em outro disco.
set -eu
DESTINO=/var/backups/semdor-crm
mkdir -p "$DESTINO"
PASTA="$DESTINO/crm-$(date +%Y%m%d-%H%M)"
python3 /opt/semdor-crm/crm-backup.py create --data-dir /var/lib/semdor-crm/data --destination "$PASTA"
python3 /opt/semdor-crm/crm-backup.py verify --backup "$PASTA"
ls -1d "$DESTINO"/crm-* | sort | head -n -14 | xargs -r rm -rf
