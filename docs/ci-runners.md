# Self-hosted CI runners

The CI verification matrix starts 20 jobs per run. With several PRs open and
the merge queue running, those jobs wait 40 to 100 minutes for GitHub-hosted
runners. The tests themselves take about 45 minutes. One dedicated host running
ephemeral VMs adds capacity without changing what the jobs verify.

## What runs where

`ci.yml` sends **only the `verification` matrix** to self-hosted runners, and
only when the repository variable `CI_SELF_HOSTED` is `true` and the event is
trusted:

| Event | Runner |
| --- | --- |
| `push` to master, `merge_group`, `workflow_dispatch` | self-hosted |
| `pull_request` from a branch of this repository | self-hosted |
| `pull_request` from a fork | GitHub-hosted, always |
| impact selection, aggregate check, publish, every other workflow | GitHub-hosted, always |

Publishing stays on GitHub-hosted runners, so release attestations still come
from GitHub's own build environment. Setting `CI_SELF_HOSTED` to anything other
than `true`, or deleting it, sends everything back to GitHub-hosted runners.

## Isolation

GitHub recommends self-hosted runners only for private repositories, because a
fork's pull request can run arbitrary code on the runner. This setup avoids
that risk in three ways:

1. **Fork PRs never reach it.** The `runs-on` expression routes them to
   GitHub-hosted runners. Only people with write access can push a branch here.
2. **One job, one VM.** Each slot mints a single-use JIT registration, boots a
   fresh Incus VM from a golden image, runs exactly one job, and deletes the VM.
   Nothing persists between jobs: no workspace, no caches, no credentials.
3. **The token stays on the host.** The fine-grained token that mints
   registrations lives in `/etc/leanetrm-ci/github-token` (mode 0600). The VM
   receives only its one-job configuration.

Remaining risks you are accepting:

- Anyone with write access, including automation that pushes branches, can run
  code on the host's VMs. A VM escape would expose the host.
- A merge-queue run includes PR code that has been reviewed but not yet merged.
- The VMs have outbound internet access, as hosted runners do. Block private
  ranges (below) so a job cannot reach the host or your other machines.

The host can be a rented server or one you already own. On a home or office
network, isolate it (below) before enabling `CI_SELF_HOSTED`.

### On a home or office network

- Put the host on its own VLAN or the router's guest network, so it cannot
  reach your other machines even if the host itself is compromised. The
  egress ACL in setup step 2 blocks the VMs from private ranges; the VLAN
  protects the network from the host.
- Allow no inbound connections from the internet. Runners only connect out to
  GitHub, and SSH stays on the isolated network.
- Prefer a host with nothing else on it. If it must also serve other things,
  such as a private Git server, treat the VMs as hostile to them: the egress
  ACL must also reject the host's own public addresses (setup step 2), the host
  firewall must drop traffic from the VM bridge to the host except DNS and
  DHCP, and those services must not listen on the bridge. A hypervisor escape
  would still reach them, so move them to another machine when you can.

  ```sh
  # Host firewall: VMs may reach the host only for DNS and DHCP.
  nft add table inet ci-guard
  nft add chain inet ci-guard input '{ type filter hook input priority -10; }'
  nft add rule inet ci-guard input iifname incusbr0 udp dport '{ 53, 67, 547 }' accept
  nft add rule inet ci-guard input iifname incusbr0 meta l4proto icmpv6 accept
  nft add rule inet ci-guard input iifname incusbr0 tcp dport 53 accept
  nft add rule inet ci-guard input iifname incusbr0 drop
  ```
  Persist it in `/etc/nftables.conf`.
- Every job downloads the .NET SDK, Node, packages and caches, roughly 1 to
  2 GB each time. Check that the connection's upload and download caps allow it.

## Sizing and cost

A hosted public-repository runner has 4 vCPUs and 16 GB, and each slot matches
that. Leave 4 threads and 8 GB for the host:

slots = the smaller of (threads − 4) ÷ 4 and (memory in GB − 8) ÷ 16, rounded down.

| Host | Slots |
| --- | --- |
| 8 threads, 32 GB | 1 |
| 16 threads, 64 GB | 3 |
| 32 threads, 128 GB | 7 |

On slower cores, give each slot 6 threads (`RUNNER_CPUS=6` in the unit's
environment) and count 6 instead of 4 per slot in the rule above. Leave more
for the host when it also serves other work.

The host needs hardware virtualization (KVM) for Incus VMs, about 40 GB of
fast disk per slot and Ubuntu 24.04. A rented 32-thread / 128 GB dedicated
server costs about €260 a month plus a one-time setup fee at European prices
in December 2026; a host you already own costs only power and bandwidth.
Each slot takes about a twentieth of one full run, on top of GitHub's hosted
concurrency, which shortens the hosted queue too. GitHub does not charge for
self-hosted runner minutes on public repositories.

## Setup (repository admin)

1. On an Ubuntu host with KVM (`systemd-detect-virt` prints `none` and
   `/dev/kvm` exists), install Incus: `apt install incus` on 24.04, or from
   the [Zabbly stable repository](https://github.com/zabbly/incus) on 22.04.
   Then run `incus admin init --auto`. The CI VMs run Ubuntu 24.04 from their
   own image whatever the host release.
2. Block VM access to private networks:
   ```sh
   incus network acl create ci-egress
   for net in 10.0.0.0/8 172.16.0.0/12 192.168.0.0/16 169.254.0.0/16; do
     incus network acl rule add ci-egress egress action=reject destination=$net
   done
   # On a shared host, also reject each of its own public addresses:
   # incus network acl rule add ci-egress egress action=reject destination=<host IP>/32
   incus network acl rule add ci-egress egress action=allow
   incus network set incusbr0 security.acls=ci-egress
   ```
   Incus keeps DNS and DHCP to the bridge itself working. Check it after step 4:
   `incus launch leanetrm-ci-runner probe --vm --ephemeral`, then
   `incus exec probe -- getent hosts github.com` must resolve and
   `incus exec probe -- curl -m 5 http://<host LAN or public IP>` must fail.
3. Create a fine-grained token for `trustygenius/leanetrm` only, with
   **Administration: Read and write**. Nothing else. Save it as
   `/etc/leanetrm-ci/github-token`, owned by root, mode 0600.
4. Copy `tools/ci/runner/` to `/opt/leanetrm-ci/`, then build the image:
   `RUNNER_VERSION=<latest actions/runner release> /opt/leanetrm-ci/build-image.sh`.
5. Install and start the slots:
   ```sh
   cp /opt/leanetrm-ci/leanetrm-ci-runner@.service /etc/systemd/system/
   systemctl daemon-reload
   systemctl enable --now leanetrm-ci-runner@{1..N}   # N = slots
   ```
6. In repository settings, under Actions → General, set fork pull request
   workflows to **Require approval for all external contributors**.
7. Set the repository variable `CI_SELF_HOSTED` to `true`.

Rebuild the image monthly, or when Chrome or the runner needs an update, with
step 4. Running slots pick up the new image on their next job.

## Turning it off

Set `CI_SELF_HOSTED` to `false`. Jobs already queued for self-hosted labels
finish on the host. New ones go to GitHub-hosted runners. Then run
`systemctl disable --now leanetrm-ci-runner@{1..N}`.
