#!/usr/bin/env bash
# The verdict over all jobs. NEEDS is the workflow's toJSON(needs). A job may be skipped only when the change does not
# need it.
set -euo pipefail

result() { jq -r --arg job "$1" '.[$job].result' <<<"$NEEDS"; }
wanted() { jq -r --arg job "$1" '.changes.outputs[$job]' <<<"$NEEDS"; }

bad=0
if [ "$(result changes)" != success ]; then
  echo "::error::changes: $(result changes)"
  exit 1
fi
for job in identity-go identity-csharp identity-swift client-swift agent hub testbed-vet; do
  r="$(result "$job")" w="$(wanted "$job")"
  echo "$job: $r (needed: $w)"
  case "$r/$w" in
    success/*) ;;
    skipped/false) ;;
    skipped/true)
      echo "::error::$job was skipped but this change needs it"
      bad=1 ;;
    *)
      echo "::error::$job: $r"
      bad=1 ;;
  esac
done
exit "$bad"
