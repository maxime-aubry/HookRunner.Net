#!/usr/bin/env bash
# Run Linux validation inside an isolated delegated cgroup v2 subtree.
set -euo pipefail

delegated_root="/sys/fs/cgroup/hookrunner-validation-$$-$RANDOM"
original_group=$(awk -F: '$1 == "0" { print $3 }' /proc/self/cgroup)
original_directory="/sys/fs/cgroup$original_group"
if [[ ! -d "$original_directory" || ! -f /sys/fs/cgroup/cgroup.controllers ]]; then
    printf 'Linux validation requires a mounted cgroup v2 hierarchy.\n' >&2
    exit 1
fi

sudo -n mkdir -- "$delegated_root"
cleanup() {
    # Return this launcher to its original group before stopping only its validation subtree.
    sudo -n sh -c 'printf "%s" "$1" > "$2/cgroup.procs"' sh "$$" "$original_directory"
    if [[ "$(dirname -- "$delegated_root")" != /sys/fs/cgroup || "$(basename -- "$delegated_root")" != hookrunner-validation-"$$"-* ]]; then
        printf 'Unexpected cgroup cleanup target.\n' >&2
        return 1
    fi
    sudo -n sh -c 'printf 1 > "$1/cgroup.kill"' sh "$delegated_root"
    for ((attempt = 0; attempt < 100; attempt++)); do
        if grep -q '^populated 0$' "$delegated_root/cgroup.events"; then
            break
        fi
        sleep 0.05
    done
    sudo -n find "$delegated_root" -depth -type d -exec rmdir -- '{}' \;
}
trap cleanup EXIT
sudo -n chown "$(id -u):$(id -g)" "$delegated_root" "$delegated_root/cgroup.procs" \
    "$delegated_root/cgroup.threads" "$delegated_root/cgroup.subtree_control"
sudo -n sh -c 'printf "%s" "$1" > "$2/cgroup.procs"' sh "$$" "$delegated_root"
export HOOKRUNNER_CGROUP_ROOT="$delegated_root"
"$@"
