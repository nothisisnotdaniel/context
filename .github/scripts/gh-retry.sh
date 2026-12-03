#!/bin/sh
# Runs gh with the given arguments, up to 3 times, so one failed GitHub API call does not fail a release.
# Usage: sh gh-retry.sh <gh arguments...>
# Only for calls that are safe to repeat (the uploads, which use --clobber, and the publish step's read).
# gh's own stderr stays visible; each failed try adds "gh <subcommand> failed (try <n> of 3); retrying".
# Stdout holds only the output of the try that succeeded. Between tries it waits GH_RETRY_WAIT seconds
# (default 20; all digits, or the script refuses it). After 3 failed tries it prints
# "gh <subcommand> failed after 3 tries" and exits 1. No argument, or a bad GH_RETRY_WAIT, exits 2
# without running gh. The arguments are passed to gh as they are, never evaluated.
set -eu
# ASCII-only bracket ranges in the digit check, whatever the runner locale.
LC_ALL=C
export LC_ALL

tries=3
wait_s="${GH_RETRY_WAIT-20}"

if [ "$#" -eq 0 ]; then
  echo "usage: sh gh-retry.sh <gh arguments...>" >&2
  exit 2
fi
case "$wait_s" in
  '' | *[!0-9]*)
    printf "GH_RETRY_WAIT '%s' is not a whole number of seconds\n" "$wait_s" >&2
    exit 2
    ;;
esac

try=1
while :; do
  # The trailing x keeps trailing newlines of gh's output; a failed try's output is dropped.
  if out="$(gh "$@" && printf x)"; then
    printf '%s' "${out%x}"
    exit 0
  fi
  if [ "$try" -ge "$tries" ]; then
    printf 'gh %s failed after %s tries\n' "$1" "$tries" >&2
    exit 1
  fi
  printf 'gh %s failed (try %s of %s); retrying\n' "$1" "$try" "$tries" >&2
  sleep "$wait_s"
  try=$((try + 1))
done
