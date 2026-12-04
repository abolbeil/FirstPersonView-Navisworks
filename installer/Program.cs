// The entry point: a window by default, a console when asked.
//
// WHY BOTH. The window is what people expect from something called Setup.exe, and it is what
// this installer shows unless told otherwise. The console flow is still there in full, for
// three reasons that all turned out to matter:
//
//   * A scripted or silent install (/quiet, /for:2024) needs text, not a dialog nobody is
//     there to click.
//   * If the window ever fails to open - a locked-down machine, a missing font, a broken
//     display driver - the installer must still install rather than disappear. A GUI failure
//     falls back to the console, because the one thing an installer must never do is nothing.
//   * The console path is the one that can be compiled and RUN as net8.0 in installer/test,
//     so the logic behind both is exercised on every build. The window is a thin layer over
//     it: it decides nothing and computes nothing that Setup.cs does not.
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Codex.FirstPersonView.Installer
{
    internal static class Program
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AllocConsole();

        private const int AttachParentProcess = -1;

        [STAThread]
        private static int Main(string[] args)
        {
            var wantsConsole = false;
            foreach (var argument in args)
            {
                var a = argument.TrimStart('/', '-').ToLowerInvariant();
                if (a == "quiet" || a == "console" || a == "uninstall" || a == "y" || a == "yes"
                    || a == "all" || a.StartsWith("for:"))
                {
                    wantsConsole = true;
                }
            }

            if (wantsConsole)
            {
                ShowConsole();
                return Setup.RunConsole(args);
            }

            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                using (var form = new InstallerForm())
                {
                    Application.Run(form);
                    return form.ExitCode;
                }
            }
            catch (Exception ex)
            {
                // The window could not open. Say so plainly and install anyway.
                ShowConsole();
                Console.WriteLine();
                Console.WriteLine("  The installer window could not be opened:");
                Console.WriteLine("    " + ex.Message);
                Console.WriteLine("  Continuing without it.");
                return Setup.RunConsole(args);
            }
        }

        /// <summary>
        /// Gets a console for a windows-subsystem program.
        ///
        /// Attach to the one that launched us when there is one - so output lands in the
        /// PowerShell window somebody typed into, rather than in a second window that closes
        /// before it can be read. Otherwise allocate a fresh one.
        /// </summary>
        private static void ShowConsole()
        {
            try
            {
                if (!AttachConsole(AttachParentProcess)) { AllocConsole(); }
            }
            catch
            {
                // No console is survivable: a silent install has nobody reading it anyway.
            }
        }
    }
}
