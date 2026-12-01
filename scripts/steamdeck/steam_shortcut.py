#!/usr/bin/env python3
"""Add (or update) a non-Steam game shortcut and give it a controller layout.

    steam_shortcut.py --name OpenScanner --exe /path/to/deck-launch.sh \
        [--layout controller_neptune_gamepad+mouse.vdf] [--account <id>] [--dry-run]

Steam keeps shortcuts in userdata/<account>/config/shortcuts.vdf (binary VDF). It
keeps per-game controller layouts in "Steam Controller Configs/<account>/config/
configset_controller_neptune.vdf" (text VDF), keyed by appid or, for non-Steam
games, by the lowercased shortcut name. Steam rewrites both files from memory when
it exits, so it must not be running while this edits them. The caller handles that.

Both files are backed up (*.openscanner-bak) before the first change. Re-running
updates the existing entry instead of adding a second one.
"""
import argparse
import binascii
import os
import re
import shutil
import sys

STEAM = os.path.expanduser("~/.steam/steam")


# ---- binary VDF -----------------------------------------------------------------
# Each entry is a type byte, a NUL-terminated key, then a value:
# 0x00 = nested map (ends with 0x08), 0x01 = NUL-terminated string, 0x02 = int32 LE.

def _read_map(b, i):
    out = {}
    while True:
        t = b[i]
        i += 1
        if t == 0x08:
            return out, i
        j = b.index(b"\x00", i)
        key = b[i:j].decode("utf-8")
        i = j + 1
        if t == 0x00:
            out[key], i = _read_map(b, i)
        elif t == 0x01:
            j = b.index(b"\x00", i)
            out[key] = b[i:j].decode("utf-8")
            i = j + 1
        elif t == 0x02:
            out[key] = int.from_bytes(b[i:i + 4], "little", signed=True)
            i += 4
        else:
            raise ValueError(f"unsupported VDF type 0x{t:02x} at byte {i - 1}")


def read_vdf(path):
    if not os.path.exists(path) or os.path.getsize(path) == 0:
        return {"shortcuts": {}}
    b = open(path, "rb").read()
    data, _ = _read_map(b + b"\x08", 0)  # the root has no closing byte of its own
    return data


def _write_map(d):
    out = bytearray()
    for key, v in d.items():
        k = key.encode("utf-8") + b"\x00"
        if isinstance(v, dict):
            out += b"\x00" + k + _write_map(v) + b"\x08"
        elif isinstance(v, int):
            out += b"\x02" + k + (v & 0xFFFFFFFF).to_bytes(4, "little")
        else:
            out += b"\x01" + k + str(v).encode("utf-8") + b"\x00"
    return bytes(out)


def write_vdf(path, data):
    tmp = path + ".tmp"
    with open(tmp, "wb") as f:
        f.write(_write_map(data) + b"\x08")
    os.replace(tmp, path)


# ---- helpers ------------------------------------------------------------------------

def shortcut_appid(exe, name):
    """The id Steam gives a non-Steam shortcut (as stored: signed int32)."""
    unsigned = (binascii.crc32((exe + name).encode("utf-8")) & 0xFFFFFFFF) | 0x80000000
    return unsigned - (1 << 32)


def pick_account():
    """The Steam account used most recently on this device."""
    base = os.path.join(STEAM, "userdata")
    best, best_t = None, -1.0
    for acct in os.listdir(base) if os.path.isdir(base) else []:
        if not acct.isdigit() or acct == "0":
            continue
        cfg = os.path.join(base, acct, "config", "localconfig.vdf")
        t = os.path.getmtime(cfg) if os.path.exists(cfg) else -1.0
        if t > best_t:
            best, best_t = acct, t
    return best


def backup(path):
    bak = path + ".openscanner-bak"
    if os.path.exists(path) and not os.path.exists(bak):
        shutil.copy2(path, bak)


def add_shortcut(account, name, exe, dry_run):
    path = os.path.join(STEAM, "userdata", account, "config", "shortcuts.vdf")
    data = read_vdf(path)
    shortcuts = data.setdefault("shortcuts", {})
    quoted_exe = f'"{exe}"'
    fields = {
        "appid": shortcut_appid(quoted_exe, name),
        "appname": name,
        "exe": quoted_exe,
        "StartDir": f'"{os.path.dirname(exe)}/"',
        "icon": "",
        "ShortcutPath": "",
        "LaunchOptions": "",
        "IsHidden": 0,
        "AllowDesktopConfig": 1,
        "AllowOverlay": 1,
        "OpenVR": 0,
        "Devkit": 0,
        "DevkitGameID": "",
        "DevkitOverrideAppID": 0,
        "LastPlayTime": 0,
        "FlatpakAppID": "",
        "tags": {},
    }

    def norm(k):
        return k.lower()

    existing = None
    for key, sc in shortcuts.items():
        lower = {norm(k): v for k, v in sc.items()}
        if lower.get("appname") == name or lower.get("exe") == quoted_exe:
            existing = key
            break

    if existing is not None:
        sc = shortcuts[existing]
        # Keep Steam's own fields (play time, tags...); refresh the ones that matter,
        # reusing whatever key casing Steam wrote (older versions used "AppName"/"Exe").
        for k in ("appid", "appname", "exe", "StartDir", "IsHidden"):
            match = next((ek for ek in sc if norm(ek) == norm(k)), k)
            sc[match] = fields[k]
        action = "Updated"
    else:
        next_key = str(max((int(k) for k in shortcuts if k.isdigit()), default=-1) + 1)
        shortcuts[next_key] = fields
        action = "Added"

    if not dry_run:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        backup(path)
        write_vdf(path, data)
    return action, fields["appid"] & 0xFFFFFFFF


def set_layout(account, name, layout, dry_run):
    path = os.path.join(STEAM, "steamapps", "common", "Steam Controller Configs",
                        account, "config", "configset_controller_neptune.vdf")
    key = name.lower()
    entry = f'\t"{key}"\n\t{{\n\t\t"template"\t\t"{layout}"\n\t}}\n'
    text = open(path, encoding="utf-8").read() if os.path.exists(path) else '"controller_config"\n{\n}\n'
    # Replace an existing block for this game, else insert before the final brace.
    block = re.compile(r'\t"' + re.escape(key) + r'"\n\t\{\n(?:\t\t[^\n]*\n)*?\t\}\n')
    if block.search(text):
        text = block.sub(lambda _m: entry, text, count=1)
    else:
        end = text.rstrip().rfind("}")
        if end < 0:
            raise ValueError(f"unexpected format in {path}")
        text = text[:end] + entry + text[end:]
    if not dry_run:
        os.makedirs(os.path.dirname(path), exist_ok=True)
        backup(path)
        with open(path + ".tmp", "w", encoding="utf-8") as f:
            f.write(text)
        os.replace(path + ".tmp", path)


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--name", required=True)
    ap.add_argument("--exe", required=True)
    ap.add_argument("--layout", default="controller_neptune_gamepad+mouse.vdf",
                    help="Steam controller template file (default: Gamepad with Mouse Trackpad)")
    ap.add_argument("--account", help="Steam account id (default: the most recently used)")
    ap.add_argument("--dry-run", action="store_true")
    a = ap.parse_args()

    account = a.account or pick_account()
    if not account:
        sys.exit("No Steam user found under ~/.steam/steam/userdata. Log in to Steam once first.")
    exe = os.path.abspath(a.exe)
    action, appid = add_shortcut(account, a.name, exe, a.dry_run)
    set_layout(account, a.name, a.layout, a.dry_run)
    print(f"{action} Steam shortcut '{a.name}' (account {account}, app id {appid}) "
          f"with controller layout {a.layout}{' [dry run]' if a.dry_run else ''}")


if __name__ == "__main__":
    main()
