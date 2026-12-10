# Improvements

## Block A — The Windows engine (Docker without Docker Desktop)

### §DD303 Testcontainers detection misses with an accepted API version

Met in Turing (viglet/turing 2026.3, its T1108), carried over from DD289's design when
it shipped. With `DOCKER_API_VERSION=1.44` set, so the API floor was no longer the
cause, Testcontainers' Docker detection still failed on about one run in two, then
succeeded consistently once the version came from a `docker-java.properties` file
instead.

Not understood yet, and two readings fit. One is client-side: docker-java may read the
environment variable at a different point from the properties file, or not on every
path. The other is this engine: DD142 named bursts where every client fails together,
and the host journal on this machine shows the relay "stopped accepting" episodes that
DD142 counts. A detection probe that lands inside such a burst reads Docker as absent.

What to do first: reproduce with the properties file removed, and set the run's
timestamps against the host journal (`%LOCALAPPDATA%\FreeHarbor\engine.log`). Failures
that line up with refused pipe instances are FreeHarbor's and belong with DD142's
mechanism; failures on a quiet journal are docker-java's and go back to Turing as a
client note. DD321 is a full-run test failure on the same pipe, a second connection not
made in 30 seconds, whose cause is still open; if its message shows the relay stopped
accepting, it is this engine-side reading reproduced.

### §DD346 A flaky live compose test that says nothing

Seen on 11 November 2026 while DD345 ran the full suite:
`RelayExitCodeTests.A_compose_run_on_a_service_that_succeeds_is_reported_as_a_success`
failed once (1 of 1835), then passed three times when its class ran alone, with nothing
changed between the runs. It is a live-engine test: it serves the relay
(`LiveEngine.Served`) and runs `docker compose -p <name> run --rm -T probe` through it,
so its outcome depends on this machine's engine and on whatever else the suite has the
engine doing at the same moment.

The filtered output kept only the verdict, so the exit code and what compose printed are
not known yet. Start there: run the full suite with the class's `ran` output written to
the assertion message (`Assert.Equal(0, ran.ExitCode)` names neither stdout nor stderr),
and repeat until it fails again. The likely candidates are the ones DD305 and DD321
found for their own flakes: a resource another live test holds (the image pull, the
project network, the pipe's second connection) or a timeout that only bites under load.

Done when:

- A failure of this test names compose's own words, and the cause it names is fixed or
  the test waits for what it needs instead of racing it.

### §DD354 What a host that is done leaves behind

Measured on 16 November with WSL stuck: the host started at 07:02:28 wrote "this host is
done" at 07:04:01, but process 27008 was still running half an hour later. Under it were
a `wsl -d freeharbor … dockerd` launcher, a `wsl -d freeharbor … socat` relay channel,
and a `wsl --list --running --quiet` probe, each with the second wsl.exe the WindowsApps
alias spawns. The tray had its own hung `wsl --list --running --quiet` too. Every start
attempt on a stuck WSL adds another set, and they hold handles into a service that is
already short of them.

Two things to establish and fix. First, why the host process does not exit once it has
said it is done: a foreground wait on a child, or a relay dispose waiting on a channel
that never closes. Second, that a wsl.exe whose budget ran out is killed with its whole
tree (Process.Kill(entireProcessTree: true)), so the alias's child goes with it.

The relay's per-connection socat channel is a separate question, raised by the
WSAENOBUFS (0x80072747) that preceded the hang on 15 November; that is not this task,
but a count of what is left alive here is the evidence that question needs.

### §DD364 NVIDIA GPU for containers, through CDI device providers

Found running Ollama in compose on an RTX 4060 (driver 610.74), Moby 29.9.3, Alpine 3.24
distro. gpus: all fails with "failed to discover GPU vendor from CDI: no known GPU
vendor found"; driver: nvidia fails with "could not select device driver nvidia". The
distro already has /dev/dxg and /usr/lib/wsl/lib (libcuda, libnvidia-ml); docker info
shows only runc and empty CDI dirs. The hardware is reachable; the wiring is missing.

The seam is CDI, not the NVIDIA toolkit. CDI is Moby's vendor-neutral device description
(device nodes, mounts, env, hooks), on by default since Moby 28, and the error above
shows gpus: all already resolving through it. The toolkit is glibc, does not run on
Alpine, and its CDI hooks would run it on the host. So FreeHarbor gets a DeviceProvider
interface: each provider detects its hardware and returns a spec, and engine start
writes them to /var/run/cdi before dockerd. Nothing is forked; a new vendor is one
provider (DD371), and DD370 opens the door to user specs.

The NVIDIA provider: detect on Windows (display adapter, plus libcuda.so.1 under
/usr/lib/wsl/lib), emit nvidia.com/gpu=all with /dev/dxg, read-only mounts of
/usr/lib/wsl/lib and the nv folder under /usr/lib/wsl/drivers, and LD_LIBRARY_PATH, as
nvidia-ctk cdi generate --mode=wsl does minus its ldcache hook.

Verify first whether Moby 29 maps driver: nvidia to CDI; if not, docs give the CDI
compose spelling. read health reports GPU present/exposed. Done when ollama/ollama with
gpus: all names the card in its log.

### §DD365 Moving the engine disk to another drive

EnginePaths.Distribution is Root\distro, a constant under %LOCALAPPDATA%, and
DiskCompaction.VirtualDiskPath derives ext4.vhdx from it. Moving the disk therefore has
two halves: the move itself, and making every reader ask WSL where the disk is instead
of computing it.

The move: stop the engine, then wsl --manage freeharbor --move <target>, which WSL
offers from 2.3 and which keeps the registration. Where the installed WSL lacks it, the
fallback is wsl --export --vhd, unregister, wsl --import-in-place at the target, keeping
the old disk until the new registration starts the engine. Before either, refuse a
target without room for the disk plus a margin, a removable or network drive, and a
folder inside the current one.

The location is then read from the distribution's BasePath in the Lxss registry key, the
same key DistributionRegistered already reads, so compaction, the disk size readout and
uninstall follow the disk wherever it went. A persisted setting would be a second source
that can disagree with WSL.

Surface: Settings gets an Engine disk row showing the path and size, with a Move button
that opens a folder picker and shows progress; the engine is down for the duration and
the row says so. The Store copy needs the same check DD316 made: the target must be a
path WSL can reach outside the package's virtualised AppData.

Done when: a disk moved from C: to D: starts, keeps every image, volume and container,
and compaction acts on the moved file.

### §DD370 User CDI specs

DD364 builds the seam: device providers that return CDI specs, written to /var/run/cdi
at engine start. This task opens it to specs FreeHarbor did not write, which is what
makes the GPU work scale past the vendors this project ships providers for.

A folder on the Windows side, %LOCALAPPDATA%\FreeHarbor\cdi (or beside the engine disk
once DD365 lets it move), takes .json and .yaml CDI specs. Engine start validates each
one (parses, cdiVersion supported, every device node and mount path exists in the
distro) and copies the valid ones to /etc/cdi. An invalid spec is skipped and named with
its reason, never a failed start. A spec that claims a kind a built-in provider also
emits (nvidia.com/gpu) is refused, so two sources cannot disagree about one device.

Hooks in a user spec run inside the Alpine distro as root. That is the same trust as the
user placing a binary on the engine, and the surface says so; nothing here downloads a
spec.

This task carries the model, not the window: a list of every device the engine resolves,
with its source (built-in provider or file) and state (exposed, or invalid with the
reason), served to read health for the agent surface and to DD372, which is the friendly
view on top of it.

Done when: a hand-written spec exposing a device node is listed by read health and
docker run --device vendor.com/class=name sees it, and a broken spec is reported without
stopping the engine.

### §DD371 A DirectX device provider for non-NVIDIA GPUs

WSL2 paravirtualises every GPU, not only NVIDIA's, through /dev/dxg and the user-mode
libraries under /usr/lib/wsl/lib (libd3d12, libdxcore). A container with Mesa built with
the d3d12 Gallium driver gets OpenGL, Vulkan through dozen, and VA-API video over it;
DirectML and ONNX Runtime can use the same device for inference.

A second DeviceProvider on DD364's seam would emit a generic spec, for example
microsoft.com/dxg=all, with /dev/dxg and a read-only mount of /usr/lib/wsl/lib, whenever
the device node exists and no vendor provider has claimed it more specifically.

An idea rather than a design because the user-facing value is unproven: Ollama and most
CUDA images gain nothing from it, ROCm does not run on WSL through dxg, and the images
that benefit must ship a Mesa with d3d12, which few do. It becomes a design when a
concrete workload (an Intel Arc running an OpenVINO or DirectML image, or hardware video
encoding) is reported and verified on a real machine.

### §DD372 A Devices view for CDI

DD364 and DD370 make devices work; this makes them usable without knowing CDI. The
Engine page gets a Devices section, one card per device the engine resolves, built per
the window-chrome skill.

Each card shows the device's name (nvidia.com/gpu=all), what was detected (adapter name, driver version, memory), its source (built-in provider or a file in the specs folder), and its state: exposed, disabled, or invalid with DD370's reason. Its actions:
- Test: runs a throwaway container requesting the device (nvidia-smi for NVIDIA, a listing of its device nodes otherwise) and shows the output, so a broken driver is found here and not in a compose up.
- Copy for compose and Copy for docker run: the exact snippet, gpus: all where it applies, the CDI spelling otherwise.
- Disable / Enable: a user spec is renamed aside, a built-in provider skipped; the engine restarts after a confirmation naming the containers holding the device.

Add device opens a form instead of a text editor: kind and name, device nodes picked
from the distro's /dev, read-only mounts, environment, with a live preview of the spec
it writes. Import spec validates a file before copying it.

On the Containers page, a container holding a device gets a chip naming it, read from
its device requests.

Done when: on a machine with an NVIDIA card, the card is shown, Test prints nvidia-smi,
and the copied snippet starts Ollama on the GPU unchanged.

## Block B — The daemon client (talk to the engine)

## Block C — The window (claude-tray's elements)

## Block D — Container operations (what a user came to do)

### §DD369 Exporting a compose project as a bundle

The more useful unit than an image is the project: the Containers page already groups by
compose project and knows its working directory and config files from the
com.docker.compose labels. Export project writes one .zip holding the compose files as
resolved by docker compose config, the images every service runs saved with DD368's call
into one images.tar, and a manifest naming the project, the services, the image tags and
digests, and what was left out.

Services with build: are the point. Compose tags their images <project>-<service>; the
bundled compose replaces build: with image: pointing at that tag, so the client never
builds and never needs the source.

What is not carried, and the export dialog lists it before writing: bind mounts to host
paths, named volume data (an opt-in checkbox may archive volumes through a throwaway
container later, not in this task), and .env values. The .env is included only when the
user ticks it, with a warning that it may hold secrets.

Import project, on the same page, reads the manifest, loads images.tar, unpacks the
compose files into a folder the user picks, and offers Start, which runs the bundled
docker compose up -d there. A tag that already exists is reported as replaced.

Done when: a project with one built service and one pulled service, exported on one
machine, starts on a machine with no source and no network.

## Block E — Images, volumes and networks

### §DD367 Removing every unused image in one click

ImagesPage calls PruneDanglingImagesAsync, and DockerApi states dangling=true on
purpose: the same endpoint with dangling=false is prune -a, which the remark there
argues should never be reached by omitting a parameter. This task reaches it on purpose,
as its own method (PruneUnusedImagesAsync) and its own button, Remove unused images,
beside the existing one.

What makes the click safe is a confirmation that shows exactly what goes before it goes:
the images with no container at all, running or stopped, read from the image list's
Containers count (or /system/df), with the count, the total size and the first few tags.
Images a stopped container still references stay, which is the daemon's own rule, and
the dialog says so, so nobody expects their stopped stack to lose its image. The remark
in DockerApi that says "no running container" is checked against the daemon and
corrected in the same change.

After the prune the page reports what came back, as the dangling prune already does, and
the disk figure in Settings refreshes. Images marked by a label the agent surface uses
for its own session work are not treated differently: unused is unused.

Done when: one click, one confirmation, and the page lists only images some container
uses, with the freed size reported.

### §DD368 Saving and loading images as files

Save, not export. docker export writes a container's filesystem and drops the image's
config (CMD, ENTRYPOINT, ENV, exposed ports, layers), so what the other side imports is
not the image that was built. docker save (GET /images/get?names=...) writes the image
with its tags and config, and docker load (POST /images/load) restores it intact. The
task uses only the latter pair; the container export is out of scope.

The Images page gets Save to file on one or several selected rows, writing a .tar (gzip
optional, and load accepts both), and Load from file in the page header. Both stream
through the engine client with a progress bar measured in bytes, both are housekeeping
calls with the long timeout, and a cancelled save deletes its partial file. Load reports
the tags it restored, and a tag that already existed is named as replaced.

Against the non-goal A second Docker CLI: that excludes re-wrapping what docker already
answers well for someone at a terminal, and build, push and registry credentials in
particular. Saving to a file talks to no registry and holds no credential; it is here
because the person who needs it is the one delivering a build to someone who has only
the window.

Done when: an image saved on one machine loads on another through the window alone, runs
with the same command and environment, and DD368 can reuse the same calls.

## Block F — Installer and distribution (free, Apache 2.0)

### §DD290 DD290 — Seeing the winget submission through to a working install

From the portfolio review of 30/10/2026 (visibility, `produtos/freewilly.md`). DD282
shipped the submission path, and the first pull request to winget-pkgs is now open,
waiting for the moderators. Until it merges, `winget show alegauss.FreeHarbor` finds
nothing, and the README and the site rightly do not mention winget. The work is to
follow that pull request to its end, not to build anything new.

While it waits: answer the moderators' review comments, and if the validation VM fails
the install (the risk DD283 set aside, since the preflight exits 7 without WSL2), record
what it reported and fix the manifest or the installer's silent path. Once merged:
confirm `winget install alegauss.FreeHarbor` installs the current release on a clean
machine, then add `winget install alegauss.FreeHarbor` to the README's download line and
to the site, and check that the next release's automatic submission (DD282) produces an
update pull request rather than a new package.

Done when `winget show alegauss.FreeHarbor` lists the latest release and the README and
the site name the command.

### §DD292 DD292 — Distributing through the Microsoft Store

From the portfolio review of 30/10/2026 (visibility, `estrategia/portfolio.md`). An
unsigned installer meets SmartScreen on every first download, on exactly the corporate
laptop this tool is for. The author's Windows apps go to the Microsoft Store, which
signs the MSIX itself; claude-tray is listed there as 9P27BHWNT56D since its T412.

FreeHarbor's own restrictions are separate lines: WSL registration from inside a package
(DD309, the gate), the package build (DD310), packaged behaviour and updates (DD311),
the command line (DD312), start with Windows (DD313), the build-details link (DD314),
the first-run page that replaces the wizard (DD316), and removing the engine without an
uninstaller (DD317). The engine download stays (DD315): policy 10.2.2, as of version
7.20, forbids code that changes the described function, so the listing names it.

What stays here is the submission: the listing in en-US and pt-BR, the store art,
claude-tray's store-submit.ps1 ported, and certification notes that justify
runFullTrust, unvirtualizedResources (which DD309 showed the package needs), and the
engine download with its source, size and pinning. The README and the site's download
section name the Store beside winget and the installer, which both stay.

If DD309 shows MSIX cannot host the WSL registration, the fallback is policy 10.2.9's
listing by installer URL, which needs a signed, silent installer that downloads nothing
when run, so the engine moves to first launch; otherwise no Store.

Done when FreeHarbor is in the Store with its install working without admin, or the
reason it cannot be is recorded here.

### §DD313 Start with Windows from a package

The manifest half landed: a FreeHarborTray startup task, on, on the tray's Application,
and a FreeHarborEngine task, off, on an unlisted Engine Application that runs the same
exe with `--run` (build\msix\AppxManifest.xml). Measured from a sideload on 16 November
2026: the tray's task reads Enabled and the engine's Disabled. Under a package,
`--autostart` writes no Run value and names Settings > Apps > Startup.

Left: `--autostart on` and `off` under a package. Two ways, and the owner picks.

- **Settings.** `on` and `off` open `ms-settings:startupapps`, where the user flips
  "FreeHarbor engine". Small, and needs nothing below.
- **The API.** StartupTask answers per Application, not per package: from the tray's
  Application (the one the freeharbor.exe alias launches), `GetAsync("FreeHarborEngine")`
  fails and `GetForCurrentPackageAsync` lists only the tray's task; from the Engine
  Application it answers Disabled. So the verb must run as the Engine Application, through
  IApplicationActivationManager with arguments. Whether a parameterised Application
  receives extra activation arguments is unmeasured: activated with one, the process
  exited before WMI could read its command line. Then RequestEnableAsync and Disable,
  declared by hand as PackageIdentity's activation lookup is, with a task the user
  disabled in Settings named there rather than forced.

Done when `--autostart on` and `off` move the engine's task, or open the page that does,
from a sideload install.

### §DD316 The first launch carries what the setup wizard did

The Inno wizard does four things a package cannot: it runs --preflight before writing
anything (DD130), offers Turn it on for me with one elevated wsl.exe --install
--no-distribution (DD131, DD132), downloads the engine behind a checkbox (DD119), and
shows the after-install page about the tray overflow and the agent files (DD21, DD32). A
package runs no code until the user opens it.

So a packaged first launch, detected as no distribution registered and no settings.json,
opens the window on a first-run page built from the same pieces:

- the preflight report, from the same code --preflight runs, so there is still one opinion about the machine;
- when the WSL2 row blocks, the plain-words explanation, the command, and the button. WindowsElevation already elevates per step, and installing the app still asks for no administrator;
- after a restart, the tray's startup task brings the window back, replacing the wizard's RunOnce value;
- the engine download as an explicit button stating its size, or a copy step if DD315 ships the engine inside the package;
- the overflow note and the two agent setup commands, with paths valid under a package.

The promise changes and the listing says so: a machine that cannot host the engine now
gets a clean, removable package and this page, instead of nothing at all. The Inno
wizard keeps its own pages.

Done when a sideload install on a machine without WSL2 reaches a running engine through
this page alone.

### §DD317 Removing the engine without an uninstaller

The Inno uninstaller closes the tray, unregisters the freeharbor distribution by name
and offers to delete the root (DD14, DD121). Removing an MSIX package runs none of that.
DD309 measured what it leaves in the mode the package uses, with write virtualization
off: the distribution and its disk, the whole root under %LOCALAPPDATA%\FreeHarbor, and
a Run value naming an exe that no longer exists
(docs/specs/DD309-msix-virtualization.md).

Three parts:

- **A verb.** freeharbor --remove-engine stops the engine host, terminates and unregisters the distribution (terminate first, per DD209), and deletes distro, downloads, cli and cli-plugins, keeping settings.json and details.json unless --all is given. It prints what it removed and how much space came back. The Inno uninstaller calls the same code, so there is one removal and not two.
- **A place in the window.** Settings gets Remove engine, with a confirmation that states the disk size and that every image, container and volume goes with it.
- **The leftover after the fact.** The preflight gains a row for a registered distribution named freeharbor that no installed copy owns, or whose BasePath no longer exists, with the disk size and the unregister command as its remedy, so a reinstall after a bare package removal can clean up.

The Store listing and the site's uninstall note say to run Remove engine before
uninstalling.

Done when a sideload install, an engine provisioned, Remove engine, then
Remove-AppxPackage leaves no Lxss entry and no root.

### §DD362 The Store identity from the reservation

DD310 shipped the package with a provisional identity, `Alegauss.FreeHarbor` published
by `CN=FreeHarbor Sideload`, because FreeHarbor has no Partner Center reservation yet.
That is enough to build and sideload; the Store signs on submission and refuses an
upload whose Identity Name and Publisher differ from the reservation.

The owner reserves the name FreeHarbor under the Alegauss account, as claude-tray's was
(Store ID 9P27BHWNT56D, Publisher `CN=1ADDE401-...`). Then:

- `build\msix\AppxManifest.xml`: Identity Name and Publisher copied from Partner Center's
  Product identity page, exactly, and the comment that calls them provisional removed.
- `build-msix.ps1 -Sideload` keeps working: it signs with whatever subject the manifest's
  Publisher names, so a sideload build uses a self-signed certificate of that subject.
- PackagingTests gains a case that the Publisher is not the provisional one, so a Store
  build cannot go out with it again.

Done when `build-msix.cmd` produces a package whose identity matches the reservation,
which is what DD292's submission uploads.

### §DD366 Choosing the engine disk's drive at install

The provisioner imports the distribution into EnginePaths.Distribution, so the choice
has to reach the import, not just the installer. The Inno Setup wizard gets one page,
Engine disk location, defaulting to the current %LOCALAPPDATA%\FreeHarbor\distro and
showing the free space of the drive picked. It passes the folder to the first run, which
hands it to the import (wsl --import freeharbor <folder> ...). The Store copy's Setup
page (DD316) gets the same field, since it does the wizard's work there.

DD365 supplies the rest: the location is read back from WSL's own registration, so
nothing else needs to remember it, and the validation refusing removable, network and
full drives is the same code. A reinstall over a registered distribution does not show
the page, and says where the disk already is and that Settings moves it.

Done when: an install pointed at D:\FreeHarbor creates ext4.vhdx there, C: grows by only
the app itself, and Settings shows D: as the disk's location.

## Block G — The agent surface (an agent operates this, and pays in tokens)

## Block H — The public surface (the site a reader and an agent both read)

## Block I — The site on the design system
