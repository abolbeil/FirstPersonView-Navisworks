# Producing and handing out the installer

Two audiences, two pages. Everything below the first section is for you; the first
section is what your users need and nothing more.

---

## For the people you send it to

Send them one file: `Codex-FirstPersonView-<version>-Setup.exe`.

> Close Navisworks. Double-click the file. Tick your Navisworks versions. Press Install.
> Reopen Navisworks — **View** tab → **First Person View**.

That is the whole instruction. They do not build anything, install anything else, or
need administrator rights.

**Nothing has to be installed first.** The plugin needs .NET Framework 4.8 and
Navisworks, and any machine that runs Navisworks already has both — Navisworks
2024–2026 require Windows 10/11 64-bit, where 4.8 ships as part of the OS, and
Navisworks is itself a .NET Framework 4.8 application. The installer checks anyway and
prints what it found, so on the one machine in a hundred where something is missing
they get a sentence naming it rather than a plugin that never appears.

It installs into the user's own Windows profile
(`%APPDATA%\Autodesk\ApplicationPlugins`), which is why no admin rights are needed.

If a mail system strips `.exe` attachments, send the `.zip` beside it instead — same
install, as a folder with `Install.cmd` to double-click.

---

## For you: building the package

```
cd C:\Users\User\AI\Navis
.\Publish.cmd
```

(`Publish setup package.cmd` is the same thing, and is the one to double-click in
Explorer. At a PowerShell prompt a name with spaces needs `& ".\Publish setup
package.cmd"` — hence the short alias.)

That one command compiles the plugin, assembles the bundle, writes the manifest, builds
the `.exe`, packs the `.zip`, and finishes by telling you **which Navisworks releases
the package covers**. Read that line before sending anything.

Output lands in `dist\`.

### The one thing that is not automatic

A Navisworks add-in has to be **compiled against the API assemblies of the release it
will run in**. Navisworks stamps that assembly's version into every reference in the
compiled DLL — `21.0.0.0` for 2024, `22.0.0.0` for 2025, `23.0.0.0` for 2026 — and
ships no binding redirects for its own API. A 2024 build will not load in 2026. It does
not warn; the ribbon button simply is not there.

So a package covering 2024, 2025 and 2026 contains **three separate builds**, and the
machine doing the building needs all three sets of reference assemblies. Yours has
Navisworks 2024 and 2026 installed, so left alone it produces a package covering
**2024 and 2026** — everything except 2025.

### Covering 2025 without installing it

Compiling needs the reference assemblies, not a licensed install. Three files per
release, about 12 MB:

```
Autodesk.Navisworks.Api.dll
Autodesk.Navisworks.ComApi.dll
Autodesk.Navisworks.Interop.ComApi.dll
```

1. Send `Collect API assemblies.cmd` to somebody who has Navisworks 2025.
   (It is also inside every setup `.zip` you hand out, so a user who is told their
   version is not covered can run it without asking you for anything.)
2. They double-click it. It copies those three files onto their Desktop and zips them.
   It installs nothing, changes nothing in Navisworks, needs no admin rights, and
   touches no model or licence data.
3. Unzip what they send into `refs\`:

   ```
   refs\Navisworks-API-2025\...
   ```

4. Run `.\Publish.cmd` again.

The build picks that folder up automatically and the `.exe` now covers all three. The
folder name does not matter — the year is read from the assembly itself. A folder
missing any of the three is ignored on purpose: it would compile and then fail to load
inside Navisworks with a message nobody can act on. An installed release always wins
over a `refs\` copy, so a stale set cannot quietly replace the real thing.

**The alternative**, if that is easier: run `Build.cmd` on a machine that has 2025,
with the source folder copied across. The bundle keeps builds for releases the
current machine cannot rebuild, so builds accumulate across machines rather than
replacing each other. `-Fresh` is the switch that discards them.

### What the version numbers mean

| Navisworks | API assembly | Bundle folder | Manifest tag |
|---|---|---|---|
| 2024 | 21.0.0.0 | `Contents\v21` | `Nw21` |
| 2025 | 22.0.0.0 | `Contents\v22` | `Nw22` |
| 2026 | 23.0.0.0 | `Contents\v23` | `Nw23` |

Year − 2003. All three are .NET Framework 4.8, including 2026 — Autodesk kept 2026 on
4.8 rather than moving it to .NET 10.

### Before you send it

| Command | What it tells you |
|---|---|
| `Publish.cmd` | Which releases the package covers — the last thing it prints |
| `CheckApi.cmd` | Whether every API the plugin uses exists in the Navisworks on this machine |
| `CheckKeys.cmd` | Which plugin keys collide with Navisworks' own shortcuts |
| `verify\Test-Scripts.ps1` | The build and packaging scripts, checked on this machine |

The panel in Navisworks shows a build stamp. If it disagrees with the version you just
installed, Navisworks is still holding an older copy — close it completely (check Task
Manager for `Roamer.exe`) and install again. That one has cost several hours of chasing
symptoms that were really a stale assembly.
