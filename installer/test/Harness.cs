// Exercises the installer's logic against real data, on any platform.
//
// It does NOT install anything: the parts that touch %APPDATA% are driven with a temporary
// folder standing in for the plugins root, and the parts that read the machine are checked
// for not throwing rather than for a particular answer, because this machine has no
// Navisworks on it.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using Codex.FirstPersonView.Installer;

namespace Codex.FirstPersonView.Installer.Test
{
    public static class Harness
    {
        private static int failures;

        private static void Check(string name, bool ok)
        {
            Console.WriteLine((ok ? "  PASS " : "  FAIL ") + name);
            if (!ok) { failures++; }
        }

        public static int Main()
        {
            Console.WriteLine();
            Console.WriteLine("Installer payload");

            // A payload shaped exactly like the real one: three releases, icons, manifest.
            var zipPath = Path.Combine(Path.GetTempPath(), "codex-payload-test.zip");
            if (File.Exists(zipPath)) { File.Delete(zipPath); }

            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                Write(archive, "PackageContents.xml", "<x/>");
                foreach (var v in new[] { "v21", "v22", "v23" })
                {
                    Write(archive, "Contents/" + v + "/Codex.Navisworks.FirstPerson.dll",
                          Encoding.Unicode.GetString(Encoding.Unicode.GetBytes("MZ build 2.12.0  2026-09-07 ")));
                    Write(archive, "Contents/" + v + "/Resources/FirstPersonView_16.ico", "ico");
                }
            }

            var payload = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            using (var archive = ZipFile.OpenRead(zipPath))
            {
                foreach (var entry in archive.Entries)
                {
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) { continue; }
                    using (var stream = entry.Open())
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        payload[entry.FullName] = memory.ToArray();
                    }
                }
            }

            Check("a three-release payload reads back  -> " + payload.Count + " files", payload.Count == 7);

            // --- release detection: the mapping, inside the installer --------------------
            Console.WriteLine();
            Console.WriteLine("Release detection");

            var releases = Setup.ReleasesIn(payload);
            Check("three releases found", releases.Count == 3);
            Check("  v21 is Navisworks 2024", releases.Any(r => r.Folder == "v21" && r.Year == 2024));
            Check("  v22 is Navisworks 2025", releases.Any(r => r.Folder == "v22" && r.Year == 2025));
            Check("  v23 is Navisworks 2026", releases.Any(r => r.Folder == "v23" && r.Year == 2026));

            // A Contents folder holding only icons is not a build, and must not be counted -
            // it would make the installer claim to cover a release it cannot load.
            var iconsOnly = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "Contents/v24/Resources/FirstPersonView_16.ico", new byte[] { 1 } },
            };

            Check("a folder with no plugin DLL is not counted as a release",
                  Setup.ReleasesIn(iconsOnly).Count == 0);

            // --- writing it out -----------------------------------------------------------
            Console.WriteLine();
            Console.WriteLine("Writing the bundle");

            var target = Path.Combine(Path.GetTempPath(), "codex-install-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(target);

            try
            {
                Setup.WritePayload(payload, target);

                var written = Directory.GetFiles(target, "*", SearchOption.AllDirectories);
                Check("every file is written  -> " + written.Length, written.Length == payload.Count);

                Check("  the tree is rebuilt, not flattened",
                      File.Exists(Path.Combine(target, "Contents", "v23", "Codex.Navisworks.FirstPerson.dll")));

                Check("  icons land beside their own DLL",
                      File.Exists(Path.Combine(target, "Contents", "v22", "Resources", "FirstPersonView_16.ico")));

                // The check that catches a stale install: read the stamp back out of the file
                // that was actually written, exactly as the installer does.
                var stamp = Setup.StampOf(Path.Combine(target, "Contents"));
                Check("the build stamp reads back from the written DLL  -> " + (stamp ?? "(none)"),
                      stamp == "build 2.12.0  2026-09-07");
            }
            finally
            {
                try { Directory.Delete(target, true); } catch { }
                try { File.Delete(zipPath); } catch { }
            }

            // --- choosing which releases to install ---------------------------------------
            Console.WriteLine();
            Console.WriteLine("Choosing versions");

            // COPIED FROM WHAT New-PackageContentsXml ACTUALLY EMITS, attributes and all.
            //
            // This fixture used to be nested - an outer <Components> wrapping three
            // attribute-less inner ones - which is the shape the generator produced back
            // when it was wrong, and which made Navisworks load nothing and show no ribbon
            // buttons. The generator was fixed; this fixture was not, so the installer's
            // manifest filter went on being tested against a manifest that no longer exists
            // and passed while being unable to match the real one at all.
            //
            // Test-Scripts.ps1 asserts the generator still emits this shape, so the two
            // cannot drift apart again without something failing.
            var manifest = string.Join("\n", new[]
            {
                "<ApplicationPackage SchemaVersion=\"1.0\" AppVersion=\"9.9.9\">",
                "  <CompanyDetails Name=\"Codex\" />",
                "  <Components Description=\"Navisworks 2024\">",
                "    <RuntimeRequirements OS=\"Win64\" Platform=\"NAVMAN|NAVSIM\" SeriesMin=\"Nw21\" SeriesMax=\"Nw21\" />",
                "    <ComponentEntry ModuleName=\"./Contents/v21/Codex.Navisworks.FirstPerson.dll\" />",
                "  </Components>",
                "  <Components Description=\"Navisworks 2025\">",
                "    <RuntimeRequirements OS=\"Win64\" Platform=\"NAVMAN|NAVSIM\" SeriesMin=\"Nw22\" SeriesMax=\"Nw22\" />",
                "    <ComponentEntry ModuleName=\"./Contents/v22/Codex.Navisworks.FirstPerson.dll\" />",
                "  </Components>",
                "  <Components Description=\"Navisworks 2026\">",
                "    <RuntimeRequirements OS=\"Win64\" Platform=\"NAVMAN|NAVSIM\" SeriesMin=\"Nw23\" SeriesMax=\"Nw23\" />",
                "    <ComponentEntry ModuleName=\"./Contents/v23/Codex.Navisworks.FirstPerson.dll\" />",
                "  </Components>",
                "</ApplicationPackage>",
            });

            var full = new Dictionary<string, byte[]>(payload, StringComparer.OrdinalIgnoreCase);
            full["PackageContents.xml"] = Encoding.UTF8.GetBytes(manifest);

            var only2024 = Setup.ReleasesIn(full).Where(r => r.Year == 2024).ToList();
            var filtered = Setup.FilterPayload(full, only2024);

            Check("choosing one release drops the other two  -> " + filtered.Count + " files",
                  filtered.Keys.Any(k => k.Contains("v21")) &&
                  !filtered.Keys.Any(k => k.Contains("v22")) &&
                  !filtered.Keys.Any(k => k.Contains("v23")));

            Check("  files outside Contents are kept", filtered.ContainsKey("PackageContents.xml"));

            // Both halves matter. A manifest still naming v22 would tell Navisworks to load a
            // file that is not there; dropping the folder without editing the manifest is the
            // same bug seen from the other side.
            var filteredManifest = Encoding.UTF8.GetString(filtered["PackageContents.xml"]);
            Check("  the manifest keeps the chosen release", filteredManifest.Contains("/v21/"));
            Check("  and stops naming the ones left out",
                  !filteredManifest.Contains("/v22/") && !filteredManifest.Contains("/v23/"));

            var stillXml = false;
            try { new System.Xml.XmlDocument().LoadXml(filteredManifest); stillXml = true; } catch { stillXml = false; }
            Check("  and is still well-formed XML", stillXml);

            var two = Setup.ReleasesIn(full).Where(r => r.Year != 2025).ToList();
            var filteredTwo = Setup.FilterPayload(full, two);
            var manifestTwo = Encoding.UTF8.GetString(filteredTwo["PackageContents.xml"]);
            Check("choosing two of three keeps exactly those two",
                  manifestTwo.Contains("/v21/") && manifestTwo.Contains("/v23/") && !manifestTwo.Contains("/v22/"));

            Check("choosing all keeps everything",
                  Setup.FilterPayload(full, Setup.ReleasesIn(full)).Count == full.Count);

            // A manifest this installer cannot make sense of must not stop an install.
            Check("rubbish in the manifest does not throw",
                  Setup.FilterManifest("not xml at all", new List<string> { "v21" }) != null);

            // THE BUG THIS PINS. The scan looked for the literal "<Components>", and the
            // generator writes <Components Description="Navisworks 2024">. It therefore
            // matched nothing and handed the manifest back untouched - invisible while every
            // bundle held one release, and a manifest advertising a missing DLL the moment
            // one held two.
            Check("an opening tag with attributes is found",
                  Setup.IndexOfComponentsTag("<Components Description=\"Navisworks 2024\">", 0) == 0);
            Check("  and one without them",
                  Setup.IndexOfComponentsTag("<Components>", 0) == 0);
            Check("  a closing tag is not an opening one",
                  Setup.IndexOfComponentsTag("</Components>", 0) < 0);
            Check("  nor is a longer name that starts the same way",
                  Setup.IndexOfComponentsTag("<ComponentsExtra>", 0) < 0);
            Check("  and absence is -1, not an exception",
                  Setup.IndexOfComponentsTag("<ApplicationPackage />", 0) < 0);

            // The end state that matters, asserted on the filtered text rather than on the
            // scan: every Contents folder the manifest still names must exist in the payload.
            foreach (var chosen in new[]
            {
                Setup.ReleasesIn(full).Where(r => r.Year == 2026).ToList(),
                Setup.ReleasesIn(full).Where(r => r.Year != 2025).ToList(),
                Setup.ReleasesIn(full),
            })
            {
                var kept = Setup.FilterPayload(full, chosen);
                var text = Encoding.UTF8.GetString(kept["PackageContents.xml"]);
                var consistent = true;

                foreach (var folder in new[] { "v21", "v22", "v23" })
                {
                    var named = text.Contains("/" + folder + "/");
                    var shipped = kept.Keys.Any(k => k.Replace('\\', '/').Contains("/" + folder + "/"));
                    if (named != shipped) { consistent = false; }
                }

                Check("  manifest and payload agree for " + chosen.Count + " release(s)", consistent);
            }

            // --- the install itself, which is what the window calls -----------------------
            Console.WriteLine();
            Console.WriteLine("Installing (the shared path behind both the window and the console)");

            var installTarget = Path.Combine(Path.GetTempPath(), "codex-install-" + Guid.NewGuid().ToString("N"));
            try
            {
                var log = new List<string>();
                var chosen = Setup.ReleasesIn(full).Where(r => r.Year != 2025).ToList();
                var result = Setup.InstallTo(full, chosen, false, log.Add, installTarget);

                Check("the install reports success", result.Ok);
                Check("  it writes the chosen releases",
                      File.Exists(Path.Combine(installTarget, "Contents", "v21", "Codex.Navisworks.FirstPerson.dll")) &&
                      File.Exists(Path.Combine(installTarget, "Contents", "v23", "Codex.Navisworks.FirstPerson.dll")));
                Check("  and not the one left out",
                      !Directory.Exists(Path.Combine(installTarget, "Contents", "v22")));
                Check("  it verifies the stamp on disk  -> " + (result.Stamp ?? "(none)"),
                      result.Stamp == "build 2.12.0  2026-09-07");
                Check("  and says what it did", log.Any(l => l.Contains("Installed to")));

                // Installing again over the top is the normal case, not the exception: it must
                // back up rather than merge, or files from an older build would survive into a
                // newer install and Navisworks would load a mixture.
                var second = new List<string>();
                var again = Setup.InstallTo(full, Setup.ReleasesIn(full).Where(r => r.Year == 2025).ToList(),
                                            false, second.Add, installTarget);

                Check("installing again succeeds", again.Ok);
                Check("  the previous version is backed up first", second.Any(l => l.Contains("Backed up to")));
                Check("  and the old release folders are gone, not merged",
                      !Directory.Exists(Path.Combine(installTarget, "Contents", "v21")) &&
                      Directory.Exists(Path.Combine(installTarget, "Contents", "v22")));
            }
            finally
            {
                try { Directory.Delete(installTarget, true); } catch { }
            }

            Console.WriteLine();
            Console.WriteLine("Reporting the machine");
            Check("the Windows description is not the Environment.OSVersion lie",
                  !Setup.WindowsDescription().Contains("6.2.9200") || !OperatingSystem.IsWindows());

            // --- the machine scan ---------------------------------------------------------
            Console.WriteLine();
            Console.WriteLine("Scanning for Navisworks");

            var installs = Setup.FindNavisworks();
            Check("the scan runs without throwing on a machine with none  -> " + installs.Count + " found",
                  installs != null);

            // --- the requirements check ----------------------------------------------------
            Console.WriteLine();
            Console.WriteLine("Requirements: .NET Framework version mapping");

            // Microsoft publish a DIFFERENT release number for the same version on different
            // Windows builds - 4.8 alone is 528040, 528049, 528372 and 528449 - so the
            // mapping is a >= comparison, not a lookup. Every published 4.8 number must read
            // as 4.8, or a perfectly good machine gets told to install what it already has.
            foreach (var release in new[] { 528040, 528049, 528372, 528449 })
            {
                Check("  " + release + " is 4.8", Setup.DotNetVersionText(release) == "4.8");
            }

            Check("  533320 is 4.8.1", Setup.DotNetVersionText(533320) == "4.8.1");
            Check("  533325 is 4.8.1", Setup.DotNetVersionText(533325) == "4.8.1");
            Check("  461808 is 4.7.2", Setup.DotNetVersionText(461808) == "4.7.2");
            Check("  394802 is 4.6.2", Setup.DotNetVersionText(394802) == "4.6.2");

            // The one that matters: anything below 4.8 must NOT read as 4.8, or the warning
            // never fires on the machine that needs it.
            Check("  4.7.2 is not mistaken for 4.8", Setup.DotNetVersionText(461808) != "4.8");

            // A future Windows will ship a release number nobody has seen yet. It must read
            // as at least 4.8, never as "no .NET at all".
            Check("  a future release number still reads as 4.8 or later",
                  Setup.DotNetVersionText(999999) == "4.8.1");

            Check("  an unreadable registry reads as unknown, not as missing",
                  Setup.DotNetVersionText(0) == "unknown");

            // --- the stamp reader on rubbish ----------------------------------------------
            Console.WriteLine();
            Console.WriteLine("Robustness");

            Check("a file with no stamp returns nothing, rather than throwing",
                  Setup.StampInFile(new byte[] { 1, 2, 3, 4 }) == null);

            Check("an empty payload yields no releases",
                  Setup.ReleasesIn(new Dictionary<string, byte[]>()).Count == 0);

            Console.WriteLine();
            Console.WriteLine(failures == 0 ? "ALL INSTALLER CHECKS PASSED" : failures + " INSTALLER CHECK(S) FAILED");
            return failures == 0 ? 0 : 1;
        }

        private static void Write(ZipArchive archive, string path, string content)
        {
            var entry = archive.CreateEntry(path);
            using (var stream = entry.Open())
            {
                var bytes = path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                    ? Encoding.Unicode.GetBytes("MZ" + "build 2.12.0  2026-09-07" + " ")
                    : Encoding.UTF8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }
    }
}
