Put folders of Navisworks API assemblies here to build for a release this machine
does not have installed.

WHY. A Navisworks add-in is compiled against the API assemblies of the release it will
run in. Navisworks stamps that assembly's version into the compiled DLL - 21.0.0.0 for
2024, 22.0.0.0 for 2025, 23.0.0.0 for 2026 - and ships no binding redirects for its own
API, so a build for one will not load in another. Covering three releases means three
builds, and almost nobody has three Navisworks installed on one machine.

Compiling needs only the reference assemblies, not a licensed install. So:

  1. Send "Collect API assemblies.cmd" to somebody who HAS the release you are missing.
     It is in the plugin source folder, one level up from here.

  2. They double-click it. It copies three DLLs out of their Navisworks folder onto
     their Desktop and zips them. It installs nothing and changes nothing.

  3. Unzip what they send back into THIS folder, so you end up with, for example:

         refs\Navisworks-API-2026\Autodesk.Navisworks.Api.dll
                                  Autodesk.Navisworks.ComApi.dll
                                  Autodesk.Navisworks.Interop.ComApi.dll

  4. Run "Publish setup package.cmd". It picks this up automatically and the installer
     it produces covers that release too.

The folder name does not matter - the year is read from the assembly itself. A folder
missing any of the three assemblies is ignored on purpose: it would compile and then
fail to load inside Navisworks, with a message nobody can act on.

An installed release always wins over a folder here, so a stale copy cannot quietly
replace the real thing.
