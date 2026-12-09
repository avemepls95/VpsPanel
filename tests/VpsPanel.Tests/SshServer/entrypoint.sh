#!/bin/sh
set -e
# Host keys are generated on start, so each container has its own fingerprint.
ssh-keygen -A >/dev/null
mkdir -p /root/.ssh
chmod 700 /root/.ssh
printf '%s\n' "$AUTHORIZED_KEY" > /root/.ssh/authorized_keys
chmod 600 /root/.ssh/authorized_keys
if [ "$STUBS" = "1" ]; then
  ln -sf /opt/stub/docker /usr/local/bin/docker
  mkdir -p /srv/demo
  ln -sf /opt/stub/systemctl /usr/local/bin/systemctl
  # Only regular service files show up in the panel: the alias, the template and the snap unit are skipped.
  mkdir -p /etc/systemd/system
  touch /etc/systemd/system/watcher.service /etc/systemd/system/agent.service /etc/systemd/system/worker@.service \
    /etc/systemd/system/snap.lxd.daemon.service
  ln -sf /etc/systemd/system/watcher.service /etc/systemd/system/watcher-alias.service
  mkdir -p /usr/lib/systemd/system
  touch /usr/lib/systemd/system/pkg.service
fi
exec /usr/sbin/sshd -D -e
