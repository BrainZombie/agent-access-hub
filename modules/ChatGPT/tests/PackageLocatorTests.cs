using System;
using System.IO;
using System.Security;

namespace AdminLauncher
{
    internal static class PackageLocatorTests
    {
        private const string Old = "OpenAI.Codex_1.9.0.0_x64__2p2nqsd0c76g0";
        private const string New = "OpenAI.Codex_1.10.0.0_x64__2p2nqsd0c76g0";

        private static void Assert(bool condition, string name)
        {
            if (!condition) throw new Exception("Package locator test failed: " + name);
        }

        private static void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new Exception("Package locator accepted " + name);
        }

        private static string Read(string apps)
        {
            string xml = "<Package xmlns='http://schemas.microsoft.com/appx/manifest/foundation/windows10'>" +
                         "<Applications>" + apps + "</Applications></Package>";
            using (StringReader reader = new StringReader(xml))
                return PackageLocator.ReadEntryPoint(reader);
        }

        public static void Run()
        {
            Assert(PackageLocator.Newest(new string[0]) == null, "uninstalled");
            Assert(PackageLocator.Newest(new[] { New, Old }) == New, "numeric versions");
            Assert(PackageLocator.Newest(new[] { Old, New }) == New, "enumeration order");
            Reject<InvalidOperationException>(delegate {
                PackageLocator.Newest(new[] { Old, New.Replace("1.10.0.0", "invalid") });
            }, "a malformed newer package");
            Reject<InvalidOperationException>(delegate {
                PackageLocator.Newest(new[] { New.Replace("2p2nqsd0c76g0", "example") });
            }, "another publisher");
            Reject<InvalidOperationException>(delegate {
                PackageLocator.Newest(new[] { New.Replace("x64", @"x64\..\example") });
            }, "path components in a package name");

            const string main = "<Application Id='App' Executable='app/ChatGPT.exe'/>";
            const string other = @"<Application Id='Other' Executable='app\Codex.exe'/>";
            Assert(Read(other + main) == @"app\ChatGPT.exe", "select App by ID");
            Assert(Read(@"<Application Id='App' Executable='app\Codex.exe'/>") == @"app\Codex.exe",
                   "legacy entry point");
            Reject<InvalidOperationException>(delegate { Read(other); }, "missing App");
            Reject<InvalidOperationException>(delegate { Read(main + main); }, "duplicate App");
            Reject<System.Xml.XmlException>(delegate {
                using (StringReader reader = new StringReader("<!DOCTYPE Package><Package/>"))
                    PackageLocator.ReadEntryPoint(reader);
            }, "manifest with a DTD");
            foreach (string invalid in new[] { "", "app/unknown.exe", "app/ChatGPT.exe --args",
                    @"app\..\ChatGPT.exe", @"X:\app\ChatGPT.exe", @"\\example\app\ChatGPT.exe",
                    "app/ChatGPT.exe:alternate", "app/ChatGPT.exe " })
                Reject<InvalidOperationException>(delegate {
                    Read("<Application Id='App' Executable='" + invalid + "'/>");
                }, "an unknown or unsafe executable");

            const string store = @"X:\WindowsApps\";
            Assert(PackageLocator.IsStorePath(store + New, New), "secondary volume");
            Assert(!PackageLocator.IsStorePath(store + Old, New), "wrong package directory");
            Assert(!PackageLocator.IsStorePath(@"X:\Example\WindowsApps\" + New, New), "user folder");
            Assert(!PackageLocator.IsStorePath(@"\\example\WindowsApps\" + New, New), "network share");
            Reject<SecurityException>(delegate { PackageLocator.RequireStore(5); }, "developer package");
            PackageLocator.RequireStore(3);
            Reject<SecurityException>(delegate { PackageLocator.RequireSigner("OpenAI OpCo, LLC Extra"); },
                                      "partial signer match");
            PackageLocator.RequireSigner("OpenAI OpCo, LLC");
        }
    }
}
