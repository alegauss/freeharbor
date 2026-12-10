# Decisions

## Block A — The Windows engine (Docker without Docker Desktop)

- ✅ **DD364** **Containers cannot use the NVIDIA GPU: gpus all and nvidia device requests are refused, though the distro has /dev/dxg** — --gpus all and driver: nvidia are enabled by a nvidia-cdi-hook stand-in on dockerd's PATH, not by the NVIDIA Container Toolkit, which is glibc and does not run on Alpine.
- ✅ **DD365** **The engine disk lives under %LOCALAPPDATA% on C: and cannot be moved when that drive fills up** — The engine disk's location is read from WSL's BasePath and never stored by FreeHarbor, so no setting can disagree with WSL.
- ✅ **DD370** **A device FreeHarbor has no provider for cannot reach a container, and nothing shows which devices the engine exposes** — User specs travel inside the launch command as base64, not as /mnt/c paths, because the Store copy's LocalAppData is virtualised away from WSL.

## Block B — The daemon client (talk to the engine)

## Block C — The window (claude-tray's elements)

## Block D — Container operations (what a user came to do)

- ✅ **DD369** **A running compose project cannot be exported as one file that another machine opens and starts** — The bundle writes compose's uninterpolated config so .env values stay out, with mounts from the resolved read; uninterpolated bind sources read as volumes.

## Block E — Images, volumes and networks

- ✅ **DD367** **The Images page prunes only dangling images, so every tagged image no container uses needs its own delete** — Unused images have their own method and button, never the dangling prune minus its filter; the daemon counts stopped containers as users (moby's containerd store).
- ✅ **DD373** **Every Images refresh replaces every row, so selected images lose their selection on any engine event** — Rows get value-equal list members from a ValueList type, not a hand-written Equals per row, which the next added member would fall out of.

## Block F — Installer and distribution (free, Apache 2.0)

- ✅ **DD283** **Nobody knows whether winget's validation VM can install it, since the preflight exits 7 without WSL2** — A winget PR asks for manual validation instead of the installer skipping its preflight, because a silent install on a machine without WSL2 must still refuse.

## Block G — The agent surface (an agent operates this, and pays in tokens)

## Block H — The public surface (the site a reader and an agent both read)

- ✅ **DD291** **The README and the site open on the licence, which Rancher and Podman also offer, not on installing without admin** — The pages lead on the coding agent, not the licence or the per-user install, because Rancher Desktop and Podman Desktop offer both of those.

## Block I — The site on the design system
