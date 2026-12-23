# Updating

## From the web UI

When a newer release is available, an <span class="chip chip--warn">UPDATE</span> badge appears in the header.

1. Click the badge, or open **Settings → Software Update**.
2. Click **Update**.

![The Software Update page, with an update available](assets/settings-update.png){ .screenshot }

OpenScanner downloads the release, verifies its SHA-256 checksum, swaps it in and restarts. The page reconnects by itself, usually within a minute.

An update that changes the patch for the digital voice library (mbelib) also rebuilds that library on your device, which takes a little longer. If that fails, the rest of the update still goes ahead and the next one tries again.

You can open **Settings → Software Update** at any time and check for a release on demand; OpenScanner also checks every 30 minutes.

## Stable and beta

**Software Update** has a **Stable / Beta** switch.

- **Stable** (the default) installs releases once they have been tried on beta and approved.
- **Beta** installs each new release as soon as it is built, before it reaches stable.

Switching to beta offers the newest beta right away. Switching back to stable never downgrades: a device on a beta that is newer than the latest stable release stays on it and moves to the next stable release when one comes out. The installer below always installs the latest stable release.

!!! success "Failed updates roll back"
    If the new version does not start cleanly, the previous version is restored automatically. Your recordings, database and settings are never part of the swap.

## From the command line

Re-running the installer moves the device to the latest release and repairs the install:

```bash
curl -fsSL https://github.com/briannippert/OpenScanner/releases/latest/download/install.sh | sudo bash
```

To install a specific release, including going back to an older one:

```bash
curl -fsSL https://github.com/briannippert/OpenScanner/releases/latest/download/install.sh | sudo bash -s -- --version v0.1.300
```

## Upgrading from a git-clone install

Older versions of OpenScanner were built on the device from a git clone. Those installs move to the release layout on their own:

- Click **Update** in the web UI, **or**
- re-run `./scripts/install_service.sh` in the old checkout.

This first upgrade takes longer than usual. Your database, recordings, certificate, Whisper models and PowerDMS setting are moved to `/opt/openscanner`. Afterwards the old checkout is no longer used and can be deleted.

If the migration fails, the old install is put back as it was.
