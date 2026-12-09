#!/bin/sh
# Unit properties come from /opt/stub/units. A unit without a file is shown the way systemctl shows a missing unit.
if [ "$1" = "show" ]; then
  shift
  first=1
  for arg in "$@"; do
    case "$arg" in -*) continue ;; esac
    [ "$first" = 1 ] || echo
    first=0
    if [ -f "/opt/stub/units/$arg" ]; then
      cat "/opt/stub/units/$arg"
    else
      printf 'Id=%s\nActiveState=inactive\nSubState=dead\n' "$arg"
    fi
  done
  exit 0
fi
if [ "$1" = "restart" ] || [ "$1" = "stop" ] || [ "$1" = "start" ]; then
  echo "systemctl $*"
  exit 0
fi
echo "systemctl stub: unsupported command $*" >&2
exit 1
