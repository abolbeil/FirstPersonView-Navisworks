// Codex First Person View - the installer, as a single self-contained executable.
//
// WHY AN EXE AT ALL. Every installation problem this project has had was a problem with
// getting a SCRIPT to run on somebody else's machine, not with installing: an AllSigned
// execution policy refusing an unsigned .ps1; the mark of the web on a file that arrived by
// email; a policy pushed by Group Policy that ignores -ExecutionPolicy Bypass; and Windows
// letting people double-click Install.cmd from inside the ZIP, which copies out that one
// file and leaves the plugin behind. An executable has none of those failure modes. It
// carries the plugin inside itself, so there is nothing to extract and nothing to sit next
// to, and Windows runs it without asking anything about script policy.
//
// The one thing an exe does NOT solve is SmartScreen: an unsigned executable downloaded from
// the internet shows "Windows protected your PC" until somebody clicks More info -> Run
// anyway. That needs a code-signing certificate, not a code change, and the read-me says so
// in the words the box uses.
//
// WHY CONSOLE AND NOT A WINDOW. This source compiles unchanged as net8.0, which is what lets
// it be compiled and RUN as part of the build rather than shipped on hope - the same
// discipline the rest of the project uses. A WinForms installer cannot be built or exercised
// anywhere but Windows, and shipping an unverified installer to fix a broken install is the
// wrong trade. Everything the user sees is written to be read: numbered steps, one idea per
// line, and no jargon that is not immediately explained.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Codex.FirstPersonView.Installer
{
    public static class Setup
    {
        /// <summary>The bundle folder name, as Navisworks expects to find it.</summary>
        private const string BundleName = "Codex.FirstPersonView.bundle";

        /// <summary>The plugin DLL inside each per-release folder.</summary>
        private const string PluginDll = "Codex.Navisworks.FirstPerson.dll";

        /// <summary>
        /// The version, taken from the assembly the build stamped rather than from a constant
        /// somebody has to remember to edit. Publish-Setup.ps1 passes -p:Version, the SDK
        /// writes the attribute, and this reads it back - so the installer cannot claim a
        /// version it was not built as.
        /// </summary>
        public static string Version = ReadVersion();

        private static string ReadVersion()
        {
            try
            {
                var attribute = (AssemblyInformationalVersionAttribute)Attribute.GetCustomAttribute(
                    Assembly.GetExecutingAssembly(), typeof(AssemblyInformationalVersionAttribute));

                if (attribute != null && !string.IsNullOrEmpty(attribute.InformationalVersion))
                {
                    // The SDK appends "+<commit>" when it knows one; nobody needs to read that.
                    var text = attribute.InformationalVersion;
                    var plus = text.IndexOf('+');
                    return plus > 0 ? text.Substring(0, plus) : text;
                }
            }
            catch
            {
                // A version we cannot read is cosmetic; installing still works.
            }

            return "0.0.0";
        }

        private static bool quiet;
        private static bool assumeYes;
        private static bool chooseAll;
        private static readonly List<int> chosenYears = new List<int>();

        // Counted, not written by hand. The chooser is skipped when a package holds a single
        // release, and with fixed numbers the display jumped from "3." to "5." on the first
        // machine that happened on - which makes a user look for the step they missed.
        private static int stepNumber;
        private static string Step_() { stepNumber++; return stepNumber.ToString(CultureInfo.InvariantCulture) + ". "; }

        /// <summary>
        /// The console installation, and the whole of the logic. Program.cs decides between
        /// this and the window; everything either of them does happens in here.
        /// </summary>
        public static int RunConsole(string[] args)
        {
            quiet = args.Any(a => Eq(a, "/quiet") || Eq(a, "-quiet") || Eq(a, "--quiet"));
            assumeYes = quiet || args.Any(a => Eq(a, "/y") || Eq(a, "-y") || Eq(a, "/yes"));

            var uninstall = args.Any(a => Eq(a, "/uninstall") || Eq(a, "-uninstall") || Eq(a, "--uninstall"));
            var allUsers = args.Any(a => Eq(a, "/allusers") || Eq(a, "-allusers"));

            chooseAll = args.Any(a => Eq(a, "/all") || Eq(a, "-all"));

            // /for:2024,2026 - for a silent or scripted install, where nobody is there to
            // tick anything.
            var forArgument = args.FirstOrDefault(a => a.StartsWith("/for:", StringComparison.OrdinalIgnoreCase)
                                                    || a.StartsWith("-for:", StringComparison.OrdinalIgnoreCase));
            if (forArgument != null)
            {
                foreach (var piece in forArgument.Substring(5).Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int year;
                    if (int.TryParse(piece.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out year))
                    {
                        chosenYears.Add(year);
                    }
                }
            }

            try
            {
                Console.Title = "Codex First Person View " + Version;
            }
            catch
            {
                // No console title when output is redirected. Not worth a thought.
            }

            try
            {
                return uninstall ? Uninstall(allUsers) : Install(allUsers);
            }
            catch (Exception ex)
            {
                Line("");
                Bad("  SOMETHING WENT WRONG");
                Bad("  " + ex.Message);
                Line("");
                Pause();
                return 2;
            }
        }

        // ---------------------------------------------------------------------------------
        // Install
        // ---------------------------------------------------------------------------------

        private static int Install(bool allUsers)
        {
            Banner();

            // --- 1. what is in this installer -------------------------------------------
            stepNumber = 0;
            Head(Step_() + "What this will install");

            var payload = ReadPayload();
            if (payload.Count == 0)
            {
                Bad("  This installer has no plugin inside it, which means it was built wrongly.");
                Bad("  Ask for a new copy.");
                Pause();
                return 2;
            }

            var releases = ReleasesIn(payload);
            if (releases.Count == 0)
            {
                Bad("  The plugin inside this installer has no build for any Navisworks release.");
                Pause();
                return 2;
            }

            Step("Codex First Person View " + Version);
            Step("WASD first-person navigation and quick section planes.");
            Line("");
            Step("Builds for Navisworks " + string.Join(", ", releases.Select(r => r.Year.ToString(CultureInfo.InvariantCulture)).ToArray()));

            // --- 2. what is on this machine ---------------------------------------------
            Head(Step_() + "Checking this computer");

            // WHY NOTHING IS BUNDLED WITH THIS INSTALLER.
            //
            // The plugin needs exactly two things, and both are already there on any machine
            // that can run Navisworks at all:
            //
            //   .NET Framework 4.8   preinstalled on Windows 10 version 1903 and later and on
            //                        every Windows 11 (Microsoft's own versions-and-
            //                        dependencies table). Navisworks 2024-2026 require
            //                        Windows 10 or 11 64-bit, and Navisworks is itself a .NET
            //                        Framework 4.8 application - so a machine that runs
            //                        Navisworks has it by definition.
            //   Navisworks           obviously not something an add-in can bring with it.
            //
            // Shipping a copy of the framework would add about 110 MB to deliver something
            // that is present every time. What is worth doing instead is PROVING it here, per
            // machine, and naming the fix if it is ever absent - so a missing requirement
            // appears as one clear sentence rather than as a plugin that does not turn up.
            Step("Windows:  " + WindowsDescription());

            var release = ReadDotNetRelease();
            var frameworkText = DotNetVersionText(release);
            if (release <= 0)
            {
                // The exe is running, so SOME .NET Framework is present - only the registry
                // read failed. Worth a word, never worth stopping for.
                Warn(".NET Framework:  present, but its exact version could not be read.");
            }
            else if (release < 528040)
            {
                Bad(".NET Framework:  " + frameworkText + " - the plugin needs 4.8.");
                Bad("  Windows 10 version 1903 and later, and all of Windows 11, include 4.8");
                Bad("  already. On an older Windows, install it from:");
                Bad("  https://dotnet.microsoft.com/download/dotnet-framework/net48");
                Line("");
                Warn("Carrying on - but the plugin will not load until 4.8 is installed.");
            }
            else
            {
                Good(".NET Framework:  " + frameworkText + "  (4.8 is what the plugin needs)");
            }

            Line("");

            var installs = FindNavisworks();
            if (installs.Count == 0)
            {
                Warn("No Navisworks installation was found in Program Files.");
                Warn("Carrying on anyway - it may be installed somewhere unusual.");
            }
            else
            {
                foreach (var install in installs)
                {
                    var covered = releases.Any(r => r.Series == install.Series);
                    if (covered)
                    {
                        Good("Navisworks " + install.Year + "  -  covered by this installer");
                    }
                    else
                    {
                        Warn("Navisworks " + install.Year + "  -  NOT covered by this installer");
                    }
                }

                var uncovered = installs.Where(i => !releases.Any(r => r.Series == i.Series)).ToList();
                if (uncovered.Count > 0)
                {
                    Line("");
                    Warn("This installer has no build for Navisworks "
                         + string.Join(", ", uncovered.Select(u => u.Year.ToString(CultureInfo.InvariantCulture)).ToArray()) + ".");
                    Warn("It will install, but that version will not show the plugin - there is");
                    Warn("nothing inside for it to load. A build has to be compiled against that");
                    Warn("release's own API assemblies, and this one was not.");
                    Line("");

                    // Actionable, because the person reading this can fix it themselves in a
                    // couple of minutes and would otherwise just be stuck. The script named
                    // here ships in the ZIP form of this package and in the source folder.
                    Warn("To get it covered: run  Collect API assemblies.cmd  (in the ZIP version");
                    Warn("of this package) and send what it produces to whoever sent you this.");
                    Warn("It copies three Autodesk reference files off this machine and installs");
                    Warn("nothing. Their next build will cover you.");
                }
            }

            // --- 3. Navisworks must be closed -------------------------------------------
            Head(Step_() + "Navisworks must be closed");

            if (!WaitForNavisworksToClose())
            {
                return 3;
            }

            Good("Navisworks is not running.");

            // --- 4. which versions ---------------------------------------------------------
            var chosen = ChooseReleases(releases, installs);
            if (chosen.Count == 0)
            {
                Line("");
                Warn("Nothing was chosen, so nothing has been installed.");
                Pause();
                return 0;
            }

            // Only the chosen releases go in. The manifest is filtered to match, because a
            // manifest naming a build that is not there tells Navisworks to load a file that
            // does not exist.
            payload = FilterPayload(payload, chosen);

            // --- permission ---------------------------------------------------------------
            var pluginsRoot = PluginsRoot(allUsers);
            var target = Path.Combine(pluginsRoot, BundleName);

            if (!assumeYes)
            {
                Head(Step_() + "Ready");
                Step("Setting up for Navisworks "
                     + string.Join(", ", chosen.Select(c => c.Year.ToString(CultureInfo.InvariantCulture)).ToArray()));
                Step("It will be installed to:");
                Step("  " + target);
                Line("");
                Console.Write("  Press Enter to install, or close this window to stop.  ");
                Console.ReadLine();
            }

            // --- install ------------------------------------------------------------------
            Head(Step_() + "Installing");

            var result = InstallTo(payload, chosen, allUsers, Step);
            if (!result.Ok)
            {
                Line("");
                foreach (var line in result.Message.Split('\n')) { Bad(line.TrimEnd('\r')); }
                if (allUsers)
                {
                    Bad("An all-users install needs administrator rights: right-click this");
                    Bad("installer and choose 'Run as administrator'.");
                }

                Pause();
                return 3;
            }

            if (result.Stamp != null)
            {
                Good("Installed build: " + result.Stamp);
                Step("The plugin's panel shows this same line. If it ever disagrees,");
                Step("Navisworks is still running an older copy - close it completely");
                Step("and install again.");
            }

            // --- 8. how to use it ----------------------------------------------------------
            Head("Done. How to start:");
            Line("");
            Line("   1. Open Navisworks and load a model.");
            Line("   2. View tab -> First Person View, or press Ctrl+Shift+P.");
            Line("   3. Press W, A, S or D in the model to start walking.");
            Line("      Move the mouse to look around.");
            Line("   4. Press Esc to stop.");
            Line("");
            Line("   Press P while walking for the full list of keys.");
            Line("");

            Pause();
            return 0;
        }

        // ---------------------------------------------------------------------------------
        // Uninstall
        // ---------------------------------------------------------------------------------

        private static int Uninstall(bool allUsers)
        {
            Banner();
            Head("Removing Codex First Person View");

            if (!WaitForNavisworksToClose()) { return 3; }

            var removed = 0;
            foreach (var root in new[] { PluginsRoot(false), PluginsRoot(true) })
            {
                var bundle = Path.Combine(root, BundleName);
                if (!Directory.Exists(bundle)) { continue; }

                try
                {
                    Directory.Delete(bundle, true);
                    Good("Removed " + bundle);
                    removed++;
                }
                catch (Exception ex)
                {
                    Bad("Could not remove " + bundle);
                    Bad("  " + ex.Message);
                }
            }

            if (removed == 0) { Warn("Nothing to remove - the plugin is not installed for this user."); }

            // Settings are kept on purpose: somebody uninstalling to fix a problem usually
            // reinstalls straight after, and losing their walk speed and remapped keys in the
            // process would be a poor reward.
            var settings = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Codex", "FirstPersonView");
            if (Directory.Exists(settings))
            {
                Line("");
                Step("Your settings and key bindings were kept, in case you reinstall:");
                Step("  " + settings);
            }

            Line("");
            Pause();
            return 0;
        }

        // ---------------------------------------------------------------------------------
        // The install itself - one implementation, two front ends
        // ---------------------------------------------------------------------------------

        internal sealed class InstallResult
        {
            public bool Ok;
            public string Message = "";
            public string Stamp;
            public string Target = "";
        }

        internal static bool NavisworksIsRunning()
        {
            try { return System.Diagnostics.Process.GetProcessesByName("Roamer").Length > 0; }
            catch { return false; }
        }

        /// <summary>
        /// Backs up whatever is installed, writes the chosen releases, and reads the build
        /// stamp back out of the file it just wrote.
        ///
        /// The window and the console both call this, so neither can drift from the other -
        /// and the harness calls it with targetOverride pointing at a temporary folder, so
        /// the whole path from payload to installed tree is exercised on every build without
        /// touching a real profile.
        /// </summary>
        internal static InstallResult InstallTo(
            Dictionary<string, byte[]> payload,
            List<Release> chosen,
            bool allUsers,
            Action<string> log,
            string targetOverride = null)
        {
            if (log == null) { log = delegate { }; }

            var filtered = FilterPayload(payload, chosen);
            var target = targetOverride ?? Path.Combine(PluginsRoot(allUsers), BundleName);

            try
            {
                if (Directory.Exists(target))
                {
                    var existing = StampOf(Path.Combine(target, "Contents"));
                    if (existing != null) { log("Currently installed: " + existing); }

                    var backup = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Codex", "FirstPersonView", "backups",
                        BundleName + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));

                    CopyTree(target, backup);
                    log("Backed up to " + backup);

                    // THE WHOLE FOLDER GOES, every time. Copying over the top would
                    // leave a file from an older version behind whenever one is
                    // renamed or dropped, and Navisworks would happily load it - a
                    // stale assembly looks identical to a bug in the new code, and
                    // has cost this project hours more than once.
                    //
                    // Settings are NOT in here. They live in
                    // %APPDATA%\\Codex\\FirstPersonView\\settings.ini, outside the
                    // bundle, so speeds and key bindings survive this untouched.
                    Directory.Delete(target, true);
                    log("Removed the old version - this is a clean install.");
                    log("Your settings and key bindings are kept.");
                }
                else
                {
                    log("Nothing installed yet - this is a fresh install.");
                }

                Directory.CreateDirectory(target);
                WritePayload(filtered, target);
                log("Installed to " + target);

                foreach (var release in chosen)
                {
                    log("  Navisworks " + release.Year.ToString(CultureInfo.InvariantCulture)
                        + "  ->  Contents\\" + release.Folder);
                }

                // Read it back rather than trusting the copy. Navisworks keeps running the
                // previous assembly when a write silently fails, and every symptom of that
                // looks exactly like a bug in the new code.
                var stamp = StampOf(Path.Combine(target, "Contents"));
                if (stamp != null) { log("Verified on disk: " + stamp); }
                else { log("Installed, but the build stamp could not be read back."); }

                return new InstallResult { Ok = true, Stamp = stamp, Target = target };
            }
            catch (UnauthorizedAccessException)
            {
                return new InstallResult
                {
                    Ok = false,
                    Target = target,
                    Message = "Windows would not let the installer write to:" + Environment.NewLine
                              + target + Environment.NewLine + Environment.NewLine
                              + "Something is holding it open - usually Navisworks itself. Close it"
                              + Environment.NewLine + "completely and try again.",
                };
            }
            catch (Exception ex)
            {
                return new InstallResult
                {
                    Ok = false,
                    Target = target,
                    Message = "The install did not finish:" + Environment.NewLine + ex.Message,
                };
            }
        }

        /// <summary>Removes the bundle from both possible locations. Settings are kept.</summary>
        internal static int RemoveInstalled(Action<string> log)
        {
            if (log == null) { log = delegate { }; }

            var removed = 0;
            foreach (var root in new[] { PluginsRoot(false), PluginsRoot(true) })
            {
                var bundle = Path.Combine(root, BundleName);
                if (!Directory.Exists(bundle)) { continue; }

                try
                {
                    Directory.Delete(bundle, true);
                    log("Removed " + bundle);
                    removed++;
                }
                catch (Exception ex)
                {
                    log("Could not remove " + bundle + ": " + ex.Message);
                }
            }

            if (removed == 0) { log("Nothing to remove - it is not installed for this user."); }
            return removed;
        }

        /// <summary>The .NET Framework release number, for the window to display.</summary>
        internal static int ReadDotNetReleaseForUi() { return ReadDotNetRelease(); }

        // ---------------------------------------------------------------------------------
        // Choosing which releases to set up
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// Asks which Navisworks versions to set up, as a tick list.
        ///
        /// THE DEFAULT IS THE ANSWER for almost everybody: the versions actually installed on
        /// this computer come pre-ticked, so pressing Enter does the right thing without a
        /// decision being made. The list is shown anyway rather than silently deciding,
        /// because it is also the one place the installer can be overruled - somebody with
        /// Navisworks in a folder the scan does not know about can tick their version by hand
        /// instead of being told it was not found.
        ///
        /// When nothing is detected at all, everything is ticked: a machine the scan cannot
        /// read is far more likely to have Navisworks somewhere unusual than to have none.
        /// </summary>
        private static List<Release> ChooseReleases(List<Release> releases, List<NavisworksInstall> installs)
        {
            var ticked = new bool[releases.Count];
            var anyDetected = false;

            for (var i = 0; i < releases.Count; i++)
            {
                ticked[i] = installs.Any(install => install.Series == releases[i].Series);
                if (ticked[i]) { anyDetected = true; }
            }

            if (!anyDetected)
            {
                for (var i = 0; i < ticked.Length; i++) { ticked[i] = true; }
            }

            // A year named on the command line wins outright: nobody typed /for:2026 hoping
            // for a menu.
            if (chosenYears.Count > 0)
            {
                for (var i = 0; i < releases.Count; i++) { ticked[i] = chosenYears.Contains(releases[i].Year); }
                return Selected(releases, ticked);
            }

            if (chooseAll)
            {
                for (var i = 0; i < ticked.Length; i++) { ticked[i] = true; }
                return Selected(releases, ticked);
            }

            if (quiet || releases.Count == 1)
            {
                // One release in the package is not a choice, it is a fact.
                if (releases.Count == 1) { ticked[0] = true; }
                return Selected(releases, ticked);
            }

            var chooserHeading = Step_() + "Choose which Navisworks versions to set up";

            while (true)
            {
                Head(chooserHeading);
                Line("");

                for (var i = 0; i < releases.Count; i++)
                {
                    var install = installs.FirstOrDefault(x => x.Series == releases[i].Series);
                    var note = install != null ? "installed on this computer" : "not found on this computer";
                    Line("     [" + (ticked[i] ? "x" : " ") + "] " + (i + 1).ToString(CultureInfo.InvariantCulture)
                         + ". Navisworks " + releases[i].Year.ToString(CultureInfo.InvariantCulture)
                         + "   (" + note + ")");
                }

                Line("");
                Step("Type a number to tick or untick it, A for all, then press Enter.");
                Step("Or just press Enter to accept what is ticked.");
                Line("");
                Console.Write("  > ");

                var answer = Console.ReadLine();
                if (answer == null) { return Selected(releases, ticked); }

                answer = answer.Trim();
                if (answer.Length == 0)
                {
                    var chosen = Selected(releases, ticked);
                    if (chosen.Count > 0) { return chosen; }

                    Line("");
                    Warn("Nothing is ticked. Tick at least one, or close this window to stop.");
                    continue;
                }

                if (Eq(answer, "a") || Eq(answer, "all"))
                {
                    for (var i = 0; i < ticked.Length; i++) { ticked[i] = true; }
                    continue;
                }

                var understood = false;
                foreach (var piece in answer.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    int number;
                    if (int.TryParse(piece, NumberStyles.Integer, CultureInfo.InvariantCulture, out number)
                        && number >= 1 && number <= releases.Count)
                    {
                        ticked[number - 1] = !ticked[number - 1];
                        understood = true;
                        continue;
                    }

                    // A year is at least as natural to type as a line number, so accept it.
                    int year;
                    if (int.TryParse(piece, NumberStyles.Integer, CultureInfo.InvariantCulture, out year))
                    {
                        for (var i = 0; i < releases.Count; i++)
                        {
                            if (releases[i].Year == year) { ticked[i] = !ticked[i]; understood = true; }
                        }
                    }
                }

                if (!understood)
                {
                    Line("");
                    Warn("That was not one of the numbers above.");
                }
            }
        }

        private static List<Release> Selected(List<Release> releases, bool[] ticked)
        {
            var chosen = new List<Release>();
            for (var i = 0; i < releases.Count; i++)
            {
                if (ticked[i]) { chosen.Add(releases[i]); }
            }

            return chosen;
        }

        /// <summary>
        /// Keeps only the chosen releases, and rewrites the manifest to match.
        ///
        /// Both halves are needed. Dropping a Contents folder without editing
        /// PackageContents.xml leaves Navisworks with an entry pointing at a DLL that is not
        /// there; editing the manifest without dropping the folder ships a build nothing will
        /// ever load. The manifest is filtered by removing the component groups whose module
        /// path names a folder that is no longer present - the same rule, read off the file
        /// rather than reconstructed.
        /// </summary>
        internal static Dictionary<string, byte[]> FilterPayload(Dictionary<string, byte[]> payload, List<Release> chosen)
        {
            var keep = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var folders = chosen.Select(c => c.Folder).ToList();

            foreach (var pair in payload)
            {
                var parts = pair.Key.Split('/');
                var contentsAt = Array.FindIndex(parts, p => string.Equals(p, "Contents", StringComparison.OrdinalIgnoreCase));

                if (contentsAt >= 0 && contentsAt + 1 < parts.Length)
                {
                    if (!folders.Any(f => string.Equals(f, parts[contentsAt + 1], StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }
                }

                keep[pair.Key] = pair.Value;
            }

            var manifestKey = keep.Keys.FirstOrDefault(k => k.EndsWith("PackageContents.xml", StringComparison.OrdinalIgnoreCase));
            if (manifestKey != null)
            {
                var filtered = FilterManifest(Encoding.UTF8.GetString(keep[manifestKey]), folders);
                if (filtered != null) { keep[manifestKey] = Encoding.UTF8.GetBytes(filtered); }
            }

            return keep;
        }

        /// <summary>
        /// Removes the component groups for releases that are not being installed.
        ///
        /// Done with a text scan over the &lt;Components&gt; blocks rather than an XML
        /// document, because a manifest this installer cannot parse must still install: the
        /// worst outcome of leaving it alone is a Navisworks log entry about a missing
        /// module, and the worst outcome of throwing here is an installer that refuses to run.
        ///
        /// THE TAG CARRIES ATTRIBUTES. This matched the literal "&lt;Components&gt;" for a
        /// long time, and the generator writes
        /// &lt;Components Description="Navisworks 2024"&gt; - so it matched nothing, found no
        /// blocks, and returned the manifest untouched. Harmless while every bundle held one
        /// release, because filtering one release down to one release is a no-op. The moment
        /// a bundle held two and somebody ticked one, the manifest still advertised a DLL
        /// that had just been left out of the payload, and Navisworks would be told to load a
        /// file that is not there.
        /// </summary>
        internal static string FilterManifest(string xml, List<string> folders)
        {
            try
            {
                var result = new StringBuilder();
                var position = 0;

                while (true)
                {
                    var open = IndexOfComponentsTag(xml, position);
                    if (open < 0) { break; }

                    var close = xml.IndexOf("</Components>", open, StringComparison.OrdinalIgnoreCase);
                    if (close < 0) { break; }

                    var block = xml.Substring(open, close + "</Components>".Length - open);

                    // A block naming no module is not a per-release block - keep it verbatim
                    // rather than guessing at what it is for.
                    if (block.IndexOf("<ComponentEntry", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        result.Append(xml, position, close + "</Components>".Length - position);
                        position = close + "</Components>".Length;
                        continue;
                    }

                    var wanted = folders.Any(f =>
                        block.IndexOf("/" + f + "/", StringComparison.OrdinalIgnoreCase) >= 0);

                    result.Append(xml, position, open - position);
                    if (wanted) { result.Append(block); }

                    position = close + "</Components>".Length;
                }

                result.Append(xml, position, xml.Length - position);
                return result.ToString();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// The next opening &lt;Components&gt; tag at or after <paramref name="from"/>,
        /// with or without attributes, or -1.
        ///
        /// Separate and named so the one thing that went wrong here - assuming the tag has
        /// no attributes - is stated in one place and tested on its own.
        /// </summary>
        internal static int IndexOfComponentsTag(string xml, int from)
        {
            var at = from;
            while (at >= 0 && at < xml.Length)
            {
                at = xml.IndexOf("<Components", at, StringComparison.OrdinalIgnoreCase);
                if (at < 0) { return -1; }

                var after = at + "<Components".Length;
                if (after >= xml.Length) { return -1; }

                // "<Components>" or "<Components ..." - but NOT "</Components>", which the
                // IndexOf above cannot return, and not a longer element name that merely
                // starts with the same letters.
                var next = xml[after];
                if (next == '>' || char.IsWhiteSpace(next)) { return at; }

                at = after;
            }

            return -1;
        }

        // ---------------------------------------------------------------------------------
        // The payload
        // ---------------------------------------------------------------------------------

        /// <summary>
        /// The bundle, carried inside this executable as an embedded zip.
        ///
        /// Read into memory as path -> bytes rather than extracted to a temporary folder:
        /// there is no temp directory to fail to create, nothing left behind if the install
        /// is interrupted, and no window in which a half-extracted copy could be mistaken for
        /// an installed one. The whole thing is well under a megabyte.
        /// </summary>
        internal static Dictionary<string, byte[]> ReadPayload()
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var assembly = Assembly.GetExecutingAssembly();

            var name = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("payload.zip", StringComparison.OrdinalIgnoreCase));
            if (name == null) { return files; }

            using (var stream = assembly.GetManifestResourceStream(name))
            {
                if (stream == null) { return files; }

                using (var archive = new ZipArchive(stream, ZipArchiveMode.Read))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (entry.FullName.EndsWith("/", StringComparison.Ordinal)) { continue; }
                        if (entry.Length == 0 && entry.Name.Length == 0) { continue; }

                        using (var entryStream = entry.Open())
                        using (var memory = new MemoryStream())
                        {
                            entryStream.CopyTo(memory);
                            files[entry.FullName.Replace('\\', '/')] = memory.ToArray();
                        }
                    }
                }
            }

            return files;
        }

        internal static void WritePayload(Dictionary<string, byte[]> payload, string target)
        {
            foreach (var pair in payload)
            {
                var destination = Path.Combine(target, pair.Key.Replace('/', Path.DirectorySeparatorChar));
                var folder = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(folder)) { Directory.CreateDirectory(folder); }
                File.WriteAllBytes(destination, pair.Value);
            }
        }

        internal sealed class Release
        {
            public int Series;
            public int Year;
            public string Folder = "";
        }

        /// <summary>Which Navisworks releases the payload actually carries a build for.</summary>
        internal static List<Release> ReleasesIn(Dictionary<string, byte[]> payload)
        {
            var found = new List<Release>();

            foreach (var path in payload.Keys)
            {
                var parts = path.Split('/');
                for (var i = 0; i < parts.Length - 1; i++)
                {
                    if (!string.Equals(parts[i], "Contents", StringComparison.OrdinalIgnoreCase)) { continue; }

                    var folder = parts[i + 1];
                    if (folder.Length < 2 || (folder[0] != 'v' && folder[0] != 'V')) { continue; }

                    int series;
                    if (!int.TryParse(folder.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out series)) { continue; }
                    if (!path.EndsWith(PluginDll, StringComparison.OrdinalIgnoreCase)) { continue; }
                    if (found.Any(r => r.Series == series)) { continue; }

                    // The release map, same as everywhere else in this project: year - 2003.
                    // Confirmed rather than assumed - Navisworks Manage 2024 ships
                    // Autodesk.Navisworks.Api.dll version 21.0.0.0.
                    found.Add(new Release { Series = series, Year = series + 2003, Folder = folder });
                }
            }

            return found.OrderBy(r => r.Year).ToList();
        }

        // ---------------------------------------------------------------------------------
        // The machine
        // ---------------------------------------------------------------------------------

        internal sealed class NavisworksInstall
        {
            public int Year;
            public int Series;
            public string Path = "";
        }

        internal static List<NavisworksInstall> FindNavisworks()
        {
            var found = new List<NavisworksInstall>();

            var roots = new[]
            {
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)"),
            };

            foreach (var root in roots)
            {
                if (string.IsNullOrEmpty(root)) { continue; }

                var autodesk = Path.Combine(root, "Autodesk");
                if (!Directory.Exists(autodesk)) { continue; }

                foreach (var directory in SafeDirectories(autodesk))
                {
                    var name = Path.GetFileName(directory) ?? "";

                    // Freedom ships the API but does not load add-ins, so listing it would
                    // promise something that cannot happen.
                    if (name.IndexOf("Freedom", StringComparison.OrdinalIgnoreCase) >= 0) { continue; }
                    if (name.IndexOf("Navisworks", StringComparison.OrdinalIgnoreCase) < 0) { continue; }
                    if (!File.Exists(Path.Combine(directory, "Roamer.exe"))) { continue; }

                    var digits = new string(name.Where(char.IsDigit).ToArray());
                    int year;
                    if (digits.Length < 4 || !int.TryParse(digits.Substring(digits.Length - 4), NumberStyles.Integer, CultureInfo.InvariantCulture, out year)) { continue; }
                    if (found.Any(f => f.Year == year)) { continue; }

                    found.Add(new NavisworksInstall { Year = year, Series = year - 2003, Path = directory });
                }
            }

            return found.OrderBy(f => f.Year).ToList();
        }

        /// <summary>
        /// The installed .NET Framework 4.x release number, or 0 when it cannot be read.
        ///
        /// One key holds it for every 4.x version - they are in-place updates of each other,
        /// so there is no list to walk, just a number to compare. Microsoft's table maps the
        /// number to a version; the mapping lives in DotNetVersionText, which is plain
        /// arithmetic and therefore testable anywhere.
        /// </summary>
        private static int ReadDotNetRelease()
        {
#if NETFRAMEWORK
            try
            {
                using (var key = Microsoft.Win32.RegistryKey
                    .OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                {
                    if (key == null) { return 0; }

                    var value = key.GetValue("Release");
                    return value == null ? 0 : Convert.ToInt32(value, CultureInfo.InvariantCulture);
                }
            }
            catch
            {
                return 0;
            }
#else
            // The test build runs on .NET 8, and on Linux, where there is no such registry.
            // The mapping below is what actually needs testing, and it is reached directly.
            return 0;
#endif
        }

        /// <summary>
        /// Microsoft's release-number to version mapping, as documented in
        /// "The .NET Framework versions and dependencies" table.
        ///
        /// Compared with >= rather than matched exactly, on purpose: the table lists a
        /// DIFFERENT number for the same version on different Windows builds - 4.8 alone is
        /// 528040, 528049, 528372 and 528449 - and new ones appear with new Windows releases.
        /// An equality test would report a future Windows as having no .NET at all.
        /// </summary>
        internal static string DotNetVersionText(int release)
        {
            if (release <= 0) { return "unknown"; }
            if (release >= 533320) { return "4.8.1"; }
            if (release >= 528040) { return "4.8"; }
            if (release >= 461808) { return "4.7.2"; }
            if (release >= 461308) { return "4.7.1"; }
            if (release >= 460798) { return "4.7"; }
            if (release >= 394802) { return "4.6.2"; }
            if (release >= 393295) { return "4.6.1"; }
            if (release >= 393273) { return "4.6"; }
            return "4.5 or earlier";
        }

        /// <summary>
        /// The name of the Windows this is running on.
        ///
        /// NOT Environment.OSVersion, which reported "Microsoft Windows NT 6.2.9200.0" on a
        /// real Windows 11 machine - 6.2 is Windows 8. Windows lies to a process that does
        /// not declare compatibility with newer versions in its manifest, and it has done
        /// since Windows 8.1; an installer telling somebody they are on Windows 8 is worse
        /// than saying nothing.
        ///
        /// The registry does not lie. ProductName still says "Windows 10" on Windows 11 -
        /// Microsoft never updated it - so the build number decides: 22000 and above is 11.
        /// </summary>
        internal static string WindowsDescription()
        {
            var bitness = IntPtr.Size == 8 ? "64-bit" : "32-bit";

#if NETFRAMEWORK
            try
            {
                using (var key = Microsoft.Win32.RegistryKey
                    .OpenBaseKey(Microsoft.Win32.RegistryHive.LocalMachine, Microsoft.Win32.RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key != null)
                    {
                        var product = key.GetValue("ProductName") as string;
                        var display = key.GetValue("DisplayVersion") as string;
                        var build = key.GetValue("CurrentBuild") as string;

                        int buildNumber;
                        if (product != null && build != null
                            && int.TryParse(build, NumberStyles.Integer, CultureInfo.InvariantCulture, out buildNumber)
                            && buildNumber >= 22000)
                        {
                            product = product.Replace("Windows 10", "Windows 11");
                        }

                        if (!string.IsNullOrEmpty(product))
                        {
                            var text = product;
                            if (!string.IsNullOrEmpty(display)) { text += "  " + display; }
                            if (!string.IsNullOrEmpty(build)) { text += "  (build " + build + ")"; }
                            return text + "  " + bitness;
                        }
                    }
                }
            }
            catch
            {
                // Fall through to the version number, which is at least true about itself.
            }
#endif

            return Environment.OSVersion.VersionString + "  " + bitness;
        }

        private static IEnumerable<string> SafeDirectories(string path)
        {
            try { return Directory.GetDirectories(path); }
            catch { return new string[0]; }
        }

        private static string PluginsRoot(bool allUsers)
        {
            var baseFolder = allUsers
                ? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            if (string.IsNullOrEmpty(baseFolder))
            {
                baseFolder = Environment.GetEnvironmentVariable(allUsers ? "ProgramData" : "APPDATA") ?? "";
            }

            return Path.Combine(baseFolder, "Autodesk", "ApplicationPlugins");
        }

        private static bool WaitForNavisworksToClose()
        {
            while (true)
            {
                System.Diagnostics.Process[] running;
                try { running = System.Diagnostics.Process.GetProcessesByName("Roamer"); }
                catch { return true; }

                if (running.Length == 0) { return true; }

                Warn("Navisworks is open, and it holds the plugin file while it runs.");

                if (quiet)
                {
                    Bad("Close Navisworks and run this installer again.");
                    return false;
                }

                Warn("Please close Navisworks completely, then press Enter here.");
                Console.Write("  ");
                Console.ReadLine();
            }
        }

        /// <summary>
        /// The build stamp, read out of whichever plugin DLL is under a Contents folder.
        ///
        /// .NET stores string literals as UTF-16, so the stamp the plugin shows in its panel
        /// is sitting in the file as plain text and can be read without loading the assembly -
        /// which matters, because loading it would need the Navisworks assemblies it
        /// references and would lock the file.
        /// </summary>
        internal static string StampOf(string contentsFolder)
        {
            try
            {
                if (!Directory.Exists(contentsFolder)) { return null; }

                foreach (var dll in Directory.GetFiles(contentsFolder, PluginDll, SearchOption.AllDirectories))
                {
                    var stamp = StampInFile(File.ReadAllBytes(dll));
                    if (stamp != null) { return stamp; }
                }
            }
            catch
            {
                // A stamp we cannot read is a warning, never a failed install.
            }

            return null;
        }

        internal static string StampInFile(byte[] bytes)
        {
            var text = Encoding.Unicode.GetString(bytes);
            var match = System.Text.RegularExpressions.Regex.Match(text, @"build \d+\.\d+\.\d+\s+\d{4}-\d{2}-\d{2}");
            return match.Success ? match.Value : null;
        }

        private static void CopyTree(string from, string to)
        {
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var relative = file.Substring(from.Length).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var destination = Path.Combine(to, relative);
                var folder = Path.GetDirectoryName(destination);
                if (!string.IsNullOrEmpty(folder)) { Directory.CreateDirectory(folder); }
                File.Copy(file, destination, true);
            }
        }

        // ---------------------------------------------------------------------------------
        // Saying things
        // ---------------------------------------------------------------------------------

        private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static void Banner()
        {
            Line("");
            Colour(ConsoleColor.Cyan, "  ==================================================");
            Colour(ConsoleColor.Cyan, "   Codex First Person View " + Version);
            Colour(ConsoleColor.Cyan, "   WASD navigation and quick sections for Navisworks");
            Colour(ConsoleColor.Cyan, "  ==================================================");
        }

        private static void Head(string text) { Line(""); Colour(ConsoleColor.Cyan, text); }
        private static void Line(string text) { Console.WriteLine(text); }
        private static void Step(string text) { Console.WriteLine("  " + text); }
        private static void Good(string text) { Colour(ConsoleColor.Green, "  " + text); }
        private static void Warn(string text) { Colour(ConsoleColor.Yellow, "  " + text); }
        private static void Bad(string text) { Colour(ConsoleColor.Red, "  " + text); }

        private static void Colour(ConsoleColor colour, string text)
        {
            try
            {
                var previous = Console.ForegroundColor;
                Console.ForegroundColor = colour;
                Console.WriteLine(text);
                Console.ForegroundColor = previous;
            }
            catch
            {
                Console.WriteLine(text);
            }
        }

        private static void Pause()
        {
            if (quiet) { return; }
            Console.Write("  Press Enter to close.  ");
            try { Console.ReadLine(); } catch { }
        }
    }
}
