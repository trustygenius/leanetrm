#!/usr/bin/env bash
# One runner slot: forever, mint a single-use (JIT) registration, boot a fresh
# VM from the golden image, run exactly one job, then destroy the VM.
# The GitHub token stays on the host; the VM only ever sees its one-job config.
set -uo pipefail

SLOT=${1:?slot number}
: "${GITHUB_REPOSITORY:?}" "${GITHUB_TOKEN_FILE:?}"
IMAGE_ALIAS=${IMAGE_ALIAS:-leanetrm-ci-runner}
LABEL=${RUNNER_LABEL:-leanetrm-ci}
CPUS=${RUNNER_CPUS:-4}
MEMORY=${RUNNER_MEMORY:-16GiB}
DISK=${RUNNER_DISK:-40GiB}
MAX_JOB_SECONDS=${MAX_JOB_SECONDS:-7200}

while true; do
  name="ci-${SLOT}-$(date +%s)"
  config=$(curl -fsS -X POST \
      -H "Authorization: Bearer $(cat "$GITHUB_TOKEN_FILE")" \
      -H "Accept: application/vnd.github+json" \
      "https://api.github.com/repos/${GITHUB_REPOSITORY}/actions/runners/generate-jitconfig" \
      -d "{\"name\":\"${name}\",\"runner_group_id\":1,\"labels\":[\"self-hosted\",\"linux\",\"x64\",\"${LABEL}\"],\"work_folder\":\"_work\"}" |
    python3 -c 'import json,sys;print(json.load(sys.stdin)["encoded_jit_config"])') || { sleep 30; continue; }
  if ! incus launch "$IMAGE_ALIAS" "$name" --vm --ephemeral \
      -c limits.cpu="$CPUS" -c limits.memory="$MEMORY" -d root,size="$DISK"; then
    sleep 30; continue
  fi
  for _ in $(seq 90); do incus exec "$name" -- true 2>/dev/null && break; sleep 2; done
  if ! incus exec "$name" -- true 2>/dev/null; then
    incus delete --force "$name" 2>/dev/null || true; sleep 30; continue
  fi
  # The VM powers off after its one job; --ephemeral then deletes it.
  timeout "$MAX_JOB_SECONDS" incus exec "$name" --env JIT="$config" -- \
    bash -c 'cd /home/runner/actions-runner && sudo -u runner ./run.sh --jitconfig "$JIT"; poweroff' || true
  incus delete --force "$name" 2>/dev/null || true
done
