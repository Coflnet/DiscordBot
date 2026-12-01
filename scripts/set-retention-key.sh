#!/usr/bin/env bash
# Creates the message retention encryption key in OpenBao. The ansible script
# generates the value (32 random bytes, base64) and never prints it. It keeps
# the other keys of the bot and refuses to run if the key already exists.
#
#   scripts/set-retention-key.sh             only checks local files, prints the plan
#   scripts/set-retention-key.sh --execute   creates the key
#
# Further options go to set-openbao-kv-key.sh (see its --help).

set -euo pipefail

readonly BOT_REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
readonly ANSIBLE_REPO="${ANSIBLE_REPO:-${BOT_REPO}/../ansible}"
readonly SETTER="${ANSIBLE_REPO}/scripts/set-openbao-kv-key.sh"

if [[ ! -x "${SETTER}" ]]; then
  echo "Not found or not executable: ${SETTER} (set ANSIBLE_REPO to the ansible checkout)" >&2
  exit 1
fi

# Key, path and the random value are fixed: this key must not be shared with another service.
for arg in "$@"; do
  case "${arg}" in
    --key|--target|--purpose|--value-from-env) echo "${arg} is fixed by this script" >&2; exit 1 ;;
  esac
done

exec "${SETTER}" \
  --key MESSAGE_RETENTION__ENCRYPTION_KEY \
  --target kv/discord/discord-discord-discord-bot \
  --purpose discord-retention-key \
  "$@"
