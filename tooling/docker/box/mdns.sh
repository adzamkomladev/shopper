#!/bin/sh
set -eu
# Restrict announcements to the LAN, not Docker's bridges.
lan=${SHOPPER_INTERFACE:-$(ip -4 route show default | awk 'NR==1 {print $5}')}
if [ -z "$lan" ]; then
  lan=$(ip -o -4 addr show scope global | awk '$2 !~ /^(docker|br-|veth)/ {print $2; exit}')
fi
test -n "$lan"
cat >/etc/avahi/avahi-daemon.conf <<EOF
[server]
host-name=shopper
allow-interfaces=$lan
enable-dbus=no
use-ipv6=no
[publish]
publish-workstation=no
EOF
exec avahi-daemon --no-chroot
