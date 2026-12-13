#!/usr/bin/env bash
# Build the golden Incus VM image that each ephemeral CI runner boots from.
# Run as root on the runner host after `incus admin init --auto`.
set -euo pipefail

IMAGE_ALIAS=${IMAGE_ALIAS:-leanetrm-ci-runner}
# Pin the GitHub Actions runner. The SHA-256 is read from the release asset's
# GitHub-published digest and checked again inside the VM.
RUNNER_VERSION=${RUNNER_VERSION:?set RUNNER_VERSION, e.g. 2.330.0}
asset="actions-runner-linux-x64-${RUNNER_VERSION}.tar.gz"
url="https://github.com/actions/runner/releases/download/v${RUNNER_VERSION}/${asset}"
sha=$(curl -fsSL "https://api.github.com/repos/actions/runner/releases/tags/v${RUNNER_VERSION}" |
  python3 -c "import json,sys;a=[x for x in json.load(sys.stdin)['assets'] if x['name']=='$asset'];print(a[0]['digest'].split(':',1)[1])")
test ${#sha} -eq 64

builder=leanetrm-ci-builder
incus delete --force "$builder" 2>/dev/null || true
incus launch images:ubuntu/24.04/cloud "$builder" --vm -c limits.cpu=4 -c limits.memory=8GiB
until incus exec "$builder" -- cloud-init status --wait >/dev/null 2>&1; do sleep 5; done

incus exec "$builder" --env RUNNER_URL="$url" --env RUNNER_SHA="$sha" -- bash -euo pipefail -c '
export DEBIAN_FRONTEND=noninteractive
apt-get update
# What the CI jobs expect from the hosted ubuntu-24.04 image: git, Python, sudo,
# curl, zstd for actions/cache, ICU and tzdata for .NET and PostgreSQL, Chrome.
apt-get install -y --no-install-recommends ca-certificates curl git git-lfs jq python3 sudo \
  tzdata libicu74 unzip xz-utils zstd gnupg dbus-user-session fonts-liberation
install -d -m 0755 /etc/apt/keyrings
curl -fsSL https://dl.google.com/linux/linux_signing_key.pub | gpg --dearmor -o /etc/apt/keyrings/google.gpg
echo "deb [arch=amd64 signed-by=/etc/apt/keyrings/google.gpg] https://dl.google.com/linux/chrome/deb/ stable main" \
  > /etc/apt/sources.list.d/google-chrome.list
apt-get update
apt-get install -y --no-install-recommends google-chrome-stable
useradd -m -s /bin/bash runner
echo "runner ALL=(ALL) NOPASSWD:ALL" > /etc/sudoers.d/runner
chmod 0440 /etc/sudoers.d/runner
install -d -o runner -g runner /home/runner/actions-runner
cd /home/runner/actions-runner
curl -fsSL -o runner.tar.gz "$RUNNER_URL"
echo "$RUNNER_SHA  runner.tar.gz" | sha256sum -c -
sudo -u runner tar xzf runner.tar.gz
rm runner.tar.gz
./bin/installdependencies.sh
apt-get clean
cloud-init clean --logs
'
incus stop "$builder"
incus image delete "$IMAGE_ALIAS" 2>/dev/null || true
incus publish "$builder" --alias "$IMAGE_ALIAS"
incus delete "$builder"
echo "Published $IMAGE_ALIAS with runner $RUNNER_VERSION ($sha)"
