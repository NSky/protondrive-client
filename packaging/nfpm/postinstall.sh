#!/bin/sh
# Runs after the .deb or .rpm is installed or upgraded. Only prints; changes nothing.
# Background sync services that are already running restart on the new version by themselves.

case "${1:-}" in
    configure)
        # Debian: $2 is the version being upgraded from; it is empty on a first install.
        [ -z "${2:-}" ] || exit 0
        ;;
    1) ;;          # RPM: first install
    *) exit 0 ;;   # RPM upgrade (2) or anything else
esac

cat <<'MSG'
protondrive is unofficial and not affiliated with Proton AG. It is provided as is, without warranty.
Keep backups of anything important.

Each user sets it up as themselves (not with sudo):
  protondrive login
  protondrive sync add ~/Proton /Some/Remote/Folder
  protondrive service enable     # background sync, also after logging out

Documentation: /usr/share/doc/protondrive/README.md
MSG
exit 0
