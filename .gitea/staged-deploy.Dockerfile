# The staged deployment job's image (D581): the staged check image's pinned
# toolchain plus the Docker CLI and its Compose plugin, to build the release
# image and render the deployment configuration, and an OpenSSH client, to
# deliver the bundle. BASE names the image of the `openetrm-staged`
# runner label; there is no default. See docs/staged-release.md.
#
#   docker build --build-arg BASE=<check image> -f .gitea/staged-deploy.Dockerfile \
#     -t openetrm-staged-deploy:<date> .gitea
ARG BASE
FROM docker:27.1.2-cli@sha256:c8af17c2e98d13ce5c18d9d31d6e8df47c76d1ba504d2f1782980bb8673af4cb AS docker
FROM ${BASE}
USER root
RUN apt-get update && \
    apt-get install --no-install-recommends -y openssh-client && \
    rm -rf /var/lib/apt/lists/*
COPY --from=docker /usr/local/bin/docker /usr/local/bin/docker
COPY --from=docker /usr/local/libexec/docker/cli-plugins/docker-buildx /usr/local/libexec/docker/cli-plugins/docker-buildx
COPY --from=docker /usr/local/libexec/docker/cli-plugins/docker-compose /usr/local/libexec/docker/cli-plugins/docker-compose
