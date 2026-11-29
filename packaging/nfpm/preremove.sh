#!/bin/sh
# Runs before the .deb or .rpm is removed. Only prints; changes nothing, and never fails the removal.

case "${1:-}" in
    remove|0) ;;   # Debian "remove", RPM 0: the package is going away (not an upgrade)
    *) exit 0 ;;
esac

cat <<'MSG'
Users who enabled background sync should run 'protondrive service disable' first.
Settings and sync state in users' home folders (~/.config/protondrive, ~/.local/state/protondrive)
are not removed.
MSG
exit 0
