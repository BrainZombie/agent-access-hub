using System;
using System.IO;
using Token = AdminLauncher.ProcessInspector.Token;

namespace AdminLauncher
{
    internal static class PackageActivationTests
    {
        private const string Expected = "OpenAI.Codex_1.0.0.0_x64__2p2nqsd0c76g0";
        private const string AppId = PackageLocator.Family + "!App";
        private const string Image = @"X:\Example\app\ChatGPT.exe";

        private static void Assert(bool ok, string message)
        {
            if (!ok) throw new Exception("MSIX test failed: " + message);
        }

        private static bool Alias(string app, string other)
        {
            const string header = "<Package xmlns='http://schemas.microsoft.com/appx/manifest/foundation/windows10' " +
                "xmlns:u='http://schemas.microsoft.com/appx/manifest/uap/windows10/3' " +
                "xmlns:d='http://schemas.microsoft.com/appx/manifest/desktop/windows10'><Applications>";
            string xml = header + "<Application Id='App' Executable='app/ChatGPT.exe'>" + app +
                "</Application><Application Id='Other'>" + other + "</Application></Applications></Package>";
            bool declared;
            using (StringReader reader = new StringReader(xml))
                PackageLocator.ReadEntryPoint(reader, out declared);
            return declared;
        }

        private static Status Inspect(DesktopIdentity identity, bool strict, bool cold, bool useAlias, Status dispatch)
        {
            Snapshot active = Tests.Sample(true);
            active.Identity = identity;
            bool first = true;
            int starts = 0;
            Launcher launcher = new Launcher(() => {
                if (cold && first) { first = false; return new Snapshot(); }
                return active;
            }, () => { ++starts; return dispatch; }, () => true, delegate { });
            Result result = launcher.Run(!cold, strict, useAlias);
            Assert(result.RequireIdentity == (strict || cold && useAlias), "keep strict checks on refresh");
            Assert(starts == (cold ? 1 : 0), "no duplicate dispatch");
            return result.Code;
        }

        public static void Run()
        {
            LaunchSession closed = new LaunchSession();
            closed.Close();
            Assert(closed.Dispatch(() => { throw new Exception("unexpected dispatch"); }) == Status.Cancelled,
                   "closing before dispatch");
            const string declaration = "<Extensions><u:Extension Category='windows.appExecutionAlias'>" +
                "<u:AppExecutionAlias><d:ExecutionAlias Alias='chatgpt-desktop.exe'/></u:AppExecutionAlias>" +
                "</u:Extension></Extensions>";
            Assert(Alias(declaration, ""), "App alias");
            try { Alias(declaration + declaration, ""); throw new Exception("Duplicate alias accepted"); }
            catch (InvalidOperationException) { }
            Assert(!Alias("", declaration), "alias for another app");
            Assert(!Alias(declaration.Replace("chatgpt-desktop.exe", "other.exe"), ""), "unexpected alias");
            Assert(!Alias(declaration.Replace("Category=", "Executable='other.exe' Category="), ""), "redirected alias");
            Assert(!Alias("", ""), "older package");
            Assert(PackageActivation.Classify(15700, "", -1, "", Expected) == DesktopIdentity.None, "unpackaged");
            Assert(PackageActivation.Classify(5, "", -1, "", Expected) == DesktopIdentity.Unknown, "unreadable");
            Assert(PackageActivation.Classify(0, Expected, 0, AppId, Expected) == DesktopIdentity.Verified, "full ID");
            Assert(PackageActivation.Classify(0, "other", 0, AppId, Expected) == DesktopIdentity.Mismatch, "other build");
            Assert(PackageActivation.Classify(0, Expected, 0, AppId + "2", Expected) == DesktopIdentity.Mismatch, "other AppId");
            Assert(PackageActivation.Classify(0, Expected, 15703, "", Expected) == DesktopIdentity.Unknown, "missing AppId");
            foreach (DesktopIdentity identity in Enum.GetValues(typeof(DesktopIdentity)))
            foreach (Token token in Enum.GetValues(typeof(Token)))
            {
                bool allow = identity == DesktopIdentity.Verified && token == Token.Elevated;
                Assert((PackageActivation.Validate(Image, Image, identity, token) == Status.Verified) == allow,
                       "require both elevation and correct package");
                Assert(PackageActivation.Validate(Image + ".exe", Image, identity, token) == Status.Untrusted,
                       "actual executable mismatch");
            }
            Assert(Inspect(DesktopIdentity.None, false, false, true, Status.Verified) == Status.Verified,
                   "allow running direct mode");
            Assert(Inspect(DesktopIdentity.None, true, false, false, Status.Verified) == Status.IdentityMismatch,
                   "strict check detects missing identity");
            Assert(Inspect(DesktopIdentity.Unknown, true, false, true, Status.Verified) == Status.Unknown,
                   "query errors are inconclusive");
            Assert(Inspect(DesktopIdentity.Verified, true, false, true, Status.Verified) == Status.Verified,
                   "strict check accepts package");
            Assert(Inspect(DesktopIdentity.None, false, true, true, Status.Verified) == Status.IdentityMismatch,
                   "reject post-start loss of identity");
            Assert(Inspect(DesktopIdentity.None, false, true, false, Status.Verified) == Status.Verified,
                   "explicit direct launch");
            Assert(Inspect(DesktopIdentity.Verified, false, true, true, Status.Verified) == Status.Verified,
                   "packaged launch");
            Assert(Inspect(DesktopIdentity.None, false, true, true, Status.AliasUnavailable) == Status.AliasUnavailable,
                   "no automatic retry");
            Snapshot before = Tests.Sample(true), after = Tests.Sample(true);
            before.Identity = DesktopIdentity.None;
            after.Identity = DesktopIdentity.Verified;
            Assert(!before.SameServers(after), "identity must stay stable");
        }
    }
}
