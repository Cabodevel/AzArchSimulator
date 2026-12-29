#!/usr/bin/env bash
# Compila los proyectos que escribe IacTests con IAC_OUT. Uso: compile.sh CARPETA
# Bicep no puede dar ni avisos. Terraform debe validar y estar bien formateado.
set -uo pipefail
cd "$1"
export TF_PLUGIN_CACHE_DIR="${TF_PLUGIN_CACHE_DIR:-$PWD/.plugins}" TF_PLUGIN_CACHE_MAY_BREAK_DEPENDENCY_LOCK_FILE=true
mkdir -p "$TF_PLUGIN_CACHE_DIR"

check() {
  local log="$1/compilar.log"
  case "$1" in
    bicep-*) bicep build "$1/main.bicep" --outfile "$1/main.json" >"$log" 2>&1 && [ ! -s "$log" ] ;;
    # Sus valores no existen en Azure y el proveedor los rechaza: aquí importa que la sintaxis aguante.
    terraform-hostil*) terraform -chdir="$1" fmt -check >"$log" 2>&1 ;;
    *) terraform -chdir="$1" fmt -check >"$log" 2>&1 \
         && terraform -chdir="$1" init -backend=false -input=false -no-color >"$log" 2>&1 \
         && terraform -chdir="$1" validate -no-color >"$log" 2>&1 && ! grep -q Warning "$log" ;;
  esac && echo "OK    $1" || { echo "FALLA $1"; cat "$log"; return 1; }
}
export -f check

# El primero descarga el proveedor; los demás, a la vez, lo toman de la caché.
check terraform-vacio || exit 1
printf '%s\n' bicep-* terraform-* | grep -vx terraform-vacio | xargs -P 4 -I{} bash -c 'check {}'
