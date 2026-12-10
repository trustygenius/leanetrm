# The staged job image (D581): the image of the `openetrm-staged` runner label
# plus what the public CI runner image also provides: the current stable
# Chrome (older releases open a built-in extension page that the hosted browser
# fence refuses, as it should), the en_US.UTF-8 locale that database checks
# initialize clusters with, and the Docker CLI with its
# Buildx and Compose plugins, which build the release image, render the
# deployment configuration and run the PostgreSQL upgrade check. An OpenSSH
# client delivers the release bundle. BASE names the label's image; there is no
# default. Jobs run as the label image's check user, `developer`, unless the
# workflow says otherwise. See docs/staged-release.md.
#
#   docker build --build-arg BASE=<label image> -f .gitea/staged.Dockerfile \
#     -t openetrm-staged:<date> .gitea
ARG BASE
FROM docker:27.1.2-cli@sha256:c8af17c2e98d13ce5c18d9d31d6e8df47c76d1ba504d2f1782980bb8673af4cb AS docker
FROM ${BASE}
USER root
RUN apt-get update && \
    apt-get install --no-install-recommends -y google-chrome-stable locales openssh-client && \
    rm -rf /var/lib/apt/lists/* && \
    locale-gen en_US.UTF-8
COPY --from=docker /usr/local/bin/docker /usr/local/bin/docker
COPY --from=docker /usr/local/libexec/docker/cli-plugins/docker-buildx /usr/local/libexec/docker/cli-plugins/docker-buildx
COPY --from=docker /usr/local/libexec/docker/cli-plugins/docker-compose /usr/local/libexec/docker/cli-plugins/docker-compose
USER developer
