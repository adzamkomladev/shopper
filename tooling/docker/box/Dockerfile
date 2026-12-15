FROM docker:29-cli AS cli
FROM ubuntu:24.04
ARG PGDG_FINGERPRINT
RUN apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends \
      ca-certificates curl gnupg age rclone caddy && \
    curl -fsSL https://www.postgresql.org/media/keys/ACCC4CF8.asc -o /tmp/pgdg.asc && \
    gpg --show-keys --with-colons /tmp/pgdg.asc | awk -F: '/^fpr:/ {print $10; exit}' | grep -qx "$PGDG_FINGERPRINT" && \
    gpg --dearmor </tmp/pgdg.asc >/usr/share/keyrings/pgdg.gpg && \
    echo "deb [signed-by=/usr/share/keyrings/pgdg.gpg] https://apt.postgresql.org/pub/repos/apt noble-pgdg main" >/etc/apt/sources.list.d/pgdg.list && \
    apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends postgresql-client-18 && \
    rm -rf /var/lib/apt/lists/*
RUN apt-get update -qq && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends avahi-daemon iproute2 && rm -rf /var/lib/apt/lists/*
COPY --from=cli /usr/local/bin/docker /usr/local/bin/docker
COPY --from=cli /usr/local/libexec/docker/cli-plugins/docker-compose /usr/local/libexec/docker/cli-plugins/docker-compose
RUN useradd --system --home-dir /var/lib/shopper --shell /usr/sbin/nologin shopper && \
    install -d -o shopper -g shopper /var/lib/shopper /var/lib/shopper/tmp /var/lib/shopper/updates /var/lib/shopper/licence /data
COPY slot/ /opt/shopper/current/
COPY Caddyfile /etc/caddy/Caddyfile
COPY prepare.sh mdns.sh /opt/shopper/
ENV PATH="/opt/shopper/current:${PATH}"
USER shopper
WORKDIR /var/lib/shopper
CMD ["shopper-box"]
