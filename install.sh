#!/bin/bash
# SPDX-License-Identifier: GPL-2.0-only
set -euo pipefail

if (( EUID != 0 )); then
    echo "Run make as your user, then run sudo ./install.sh." >&2
    exit 1
fi

cd -- "$(dirname -- "$0")"
dmi=/sys/class/dmi/id
if [[ $(cat "$dmi/sys_vendor") != "ASUSTeK COMPUTER INC." ||
      $(cat "$dmi/board_name") != X571LI ||
      $(cat "$dmi/bios_version") != X571LI.311 ]]; then
    echo "This installer supports the ASUS X571LI with BIOS X571LI.311." >&2
    exit 1
fi

kernel=$(uname -r)
modules=(x571li_fan.ko x571li_boost.ko)
for module in "${modules[@]}"; do
    vermagic=$(modinfo -F vermagic "./$module")
    if [[ ${vermagic%% *} != "$kernel" ]]; then
        echo "Rebuild both modules for $kernel with make clean && make." >&2
        exit 1
    fi
done

stage=$(mktemp -d)
trap 'rm -r -- "$stage"' EXIT
cp -- "${modules[@]}" "$stage/"
secure_boot=$(LC_ALL=C mokutil --sb-state 2>/dev/null || true)
enrollment_needed=false
if [[ $secure_boot == *"SecureBoot enabled"* ]]; then
    key_dir=/var/lib/x571li-fan
    install -d -m 0700 "$key_dir"
    if [[ ! -e "$key_dir/module.key" && ! -e "$key_dir/module.der" ]]; then
        (
            umask 077
            openssl req -new -x509 -newkey rsa:3072 -noenc -sha256 -days 3650 \
                -subj "/CN=ASUS X571LI fan driver/" \
                -addext "basicConstraints=critical,CA:FALSE" \
                -addext "keyUsage=critical,digitalSignature" \
                -addext "extendedKeyUsage=codeSigning,1.3.6.1.4.1.2312.16.1.2" \
                -keyout "$stage/module.key" -outform DER -out "$stage/module.der"
        )
        install -m 0600 "$stage/module.key" "$stage/module.der" "$key_dir/"
    fi
    for module in "${modules[@]}"; do
        "/lib/modules/$kernel/build/scripts/sign-file" sha256 \
            "$key_dir/module.key" "$key_dir/module.der" "$stage/$module"
    done
    fingerprint=$(openssl x509 -inform DER -in "$key_dir/module.der" -noout -sha1 -fingerprint)
    fingerprint=${fingerprint#*=}
    enrolled=$(LC_ALL=C mokutil --list-enrolled)
    [[ ${enrolled,,} == *"${fingerprint,,}"* ]] || enrollment_needed=true
fi

module_dir="/lib/modules/$kernel/updates"
install -d -m 0755 "$module_dir"
for module in "${modules[@]}"; do
    install -m 0644 "$stage/$module" "$module_dir/$module"
done
depmod "$kernel"

install -D -m 0755 x571fan /usr/local/bin/x571fan
install -D -m 0755 x571fan-gui /usr/local/bin/x571fan-gui
install -D -m 0644 translations.json /usr/local/share/x571fan/translations.json
install -D -m 0755 x571fan-mode /usr/local/libexec/x571fan-mode
install -D -m 0644 com.asusx571.FanControl.desktop /usr/local/share/applications/com.asusx571.FanControl.desktop
install -D -m 0644 com.asusx571.FanControl.policy /usr/share/polkit-1/actions/com.asusx571.FanControl.policy
install -D -m 0644 x571li-fan.service /etc/systemd/system/x571li-fan.service
systemctl daemon-reload
systemctl enable x571li-fan.service

if [[ $enrollment_needed == true ]]; then
    echo "Enroll the signing key with sudo mokutil --import /var/lib/x571li-fan/module.der, then reboot."
else
    systemctl start x571li-fan.service
    echo "Fan Control is installed. If you upgraded a running driver, reboot to load the new build."
fi
