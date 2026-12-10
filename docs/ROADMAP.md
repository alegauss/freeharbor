# Roadmap (active backlog)

## Priority

## Block A — The Windows engine (Docker without Docker Desktop)

- 📋 **DD364** (deps: —) **Containers cannot use the NVIDIA GPU: gpus all and nvidia device requests are refused, though the distro has /dev/dxg** — A local model (embeddings, inference) runs on CPU many times slower, and a compose asking for the GPU leaves its service down. → §DD364
- 📋 **DD365** (deps: —) **The engine disk lives under %LOCALAPPDATA% on C: and cannot be moved when that drive fills up** — Images and volumes grow to tens of gigabytes, and a full C: stops the engine and Windows alike while D: sits empty. → §DD365
- 📋 **DD370** (deps: DD364) **A device FreeHarbor has no provider for cannot reach a container, and nothing shows which devices the engine exposes** — Device vendors move faster than this project, so a user holding a CDI spec for their device should not wait for a release to use it. → §DD370
- 💭 **DD371** (deps: DD364) **Intel and AMD GPUs reach WSL through /dev/dxg too, but no provider exposes them to containers** — The same laptop that has no NVIDIA card often has an Intel or AMD GPU that Mesa d3d12 or DirectML could use for inference and video work. → §DD371
- 📋 **DD372** (deps: DD370) **Using a CDI device means hand-writing a YAML spec and a compose request, with no way to see or test it in the window** — The person who wants a GPU in Ollama knows the card, not CDI, and should get from detection to a working compose without reading a spec format. → §DD372

## Block B — The daemon client (talk to the engine)

## Block C — The window (claude-tray's elements)

## Block D — Container operations (what a user came to do)

- 📋 **DD369** (deps: DD368) **A running compose project cannot be exported as one file that another machine opens and starts** — Shipping a custom build to a client means gathering compose files, env and every built image by hand, and one missed piece breaks the up. → §DD369

## Block E — Images, volumes and networks

- 📋 **DD367** (deps: —) **The Images page prunes only dangling images, so every tagged image no container uses needs its own delete** — Old pulls and rebuilt tags are most of a full disk, and clearing them one row at a time is why people reach for a terminal instead. → §DD367
- 📋 **DD368** (deps: —) **An image cannot be saved to a file or loaded from one in the window, only with docker save and docker load in a terminal** — Handing a custom build to a client or to an offline machine is a file transfer, and the window that lists the image should write it. → §DD368

## Block F — Installer and distribution (free, Apache 2.0)

- 📋 **DD290** (deps: winget-pkgs moderator approval) **winget install alegauss.FreeHarbor finds nothing while the first winget-pkgs pull request waits for moderators** — The terminal is where a developer looks for a Docker replacement, and the README cannot name the command until the package is live. → §DD290
- 📋 **DD292** (deps: DD312 ✅, DD313 ✅, DD314 ✅, DD316 ✅, DD317 ✅, DD362 ⏸) **Every first download meets a SmartScreen warning, because the installer is not signed** — claude-tray reached the Store (T412), so what is left is the listing and the submission once the package installs and works without admin. → §DD292
- 📋 **DD366** (deps: DD365) **Neither the installer nor the Store copy's Setup page asks where the engine disk goes, so it always lands on C:** — A user who already knows C: is small has to install, then move gigabytes they could have placed right the first time. → §DD366

## Block G — The agent surface (an agent operates this, and pays in tokens)

## Block H — The public surface (the site a reader and an agent both read)

## Block I — The site on the design system

## Non-goals

- **Feature parity with Docker Desktop** Kubernetes, the extensions marketplace and Dev
  Environments are most of that product and none of them is why anyone leaves it; the
  scope here is install, see, start, stop.
- **A fork of the engine** This drives upstream Moby unmodified. A fork would make every
  Docker answer on the internet subtly wrong for this tool's users, which is a worse tax
  than any licence.
- **macOS and Linux** The problem being solved is Windows-specific: Docker Desktop's
  terms plus WSL2 plumbing. Linux needs no GUI to install an engine, and macOS already
  has free alternatives.
- **Telemetry, accounts or a sign-in** Nothing here phones home and there is nothing to
  log into. A tool adopted to escape a licence check must not ship a different reason to
  be blocked by a corporate proxy.
- **A resident background service** The complaint this project answers is a desktop app
  holding gigabytes at every boot. Both the app and the engine run when asked, and
  autostart stays a setting the user turns on.
- **A model, prompts or API keys** FreeHarbor is the substrate an external agent drives,
  never a place intelligence lives: the caller already has a model, and hosting one
  would end the free, offline, no-account tool this is.
- **A second Docker CLI** The agent surface answers the joins the Engine API cannot
  make; what docker already answers well is not re-wrapped, so there is no build, no
  push and no registry credentials here.
- **Renumbering the DD task prefix** The rename stops at the product. Every id appears
  in a dependency, a section anchor, a shipped ledger entry and a pushed commit message,
  so a two-letter prefix change rewrites all of it to say exactly the same thing.
