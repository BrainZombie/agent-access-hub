#if HUB_READONLY && !HUB_ELEVATED_CHECK
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Xml;

namespace AdminLauncher
{
    internal sealed class DesktopPackage
    {
        internal readonly string Image, FullName;
        internal readonly bool HasAlias;

        internal DesktopPackage(string image, string fullName, bool hasAlias)
        {
            Image = image;
            FullName = fullName;
            HasAlias = hasAlias;
        }
    }

    internal static class PackageLocator
    {
        internal const string Family = "OpenAI.Codex_2p2nqsd0c76g0";
        internal const string Alias = "chatgpt-desktop.exe";
        private const int FilterHead = 0x10;
        private const int InsufficientBuffer = 122;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int FindPackagesByPackageFamily(string family, int filter,
            ref int count, [Out] IntPtr[] names, ref int length, IntPtr buffer, IntPtr properties);
        [DllImport("kernelbase.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetStagedPackageOrigin(string name, out int origin);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int GetPackagePathByFullName(string name, ref int length, StringBuilder path);

        private static InvalidOperationException Unsupported()
        {
            return new InvalidOperationException("The installed desktop package is unavailable or unsupported.");
        }

        private static string GetMainPackage()
        {
            int count = 0, length = 0;
            int status = FindPackagesByPackageFamily(Family, FilterHead, ref count, null,
                                                      ref length, IntPtr.Zero, IntPtr.Zero);
            if (status == 0 && count == 0) return null;
            if (status != InsufficientBuffer || count <= 0 || length <= 0) throw Unsupported();
            IntPtr[] pointers = new IntPtr[count];
            IntPtr buffer = Marshal.AllocHGlobal(checked(length * sizeof(char)));
            try
            {
                if (FindPackagesByPackageFamily(Family, FilterHead, ref count, pointers,
                                                ref length, buffer, IntPtr.Zero) != 0)
                    throw Unsupported();
                string[] names = new string[count];
                for (int i = 0; i < count; ++i)
                    names[i] = Marshal.PtrToStringUni(pointers[i]);
                return Newest(names);
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }

        // Validate the newest main package only. Never fall back after a failed check.
        internal static string Newest(string[] names)
        {
            string selected = null;
            Version newest = null;
            foreach (string name in names)
            {
                if (String.IsNullOrEmpty(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw Unsupported();
                string[] parts = name.Split('_');
                Version version;
                if (parts.Length != 5 || parts[0] + "_" + parts[4] != Family ||
                    parts[2].Length == 0 || parts[3].Length != 0 ||
                    !Version.TryParse(parts[1], out version) || version.Revision < 0)
                    throw Unsupported();
                if (newest == null || version > newest)
                {
                    selected = name;
                    newest = version;
                }
            }
            return selected;
        }

        internal static void RequireStore(int origin)
        {
            if (origin != 3) // PackageOrigin_Store
                throw new SecurityException("The application must be installed from the Microsoft Store.");
        }

        internal static bool IsStorePath(string path, string name)
        {
            string root = Path.GetPathRoot(path);
            if (root == null || root.Length != 3 || root[1] != ':' || root[2] != '\\') return false;
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return String.Equals(path, Path.Combine(root, "WindowsApps", name), StringComparison.OrdinalIgnoreCase) ||
                   (programFiles.Length > 0 && String.Equals(path, Path.Combine(programFiles, "WindowsApps", name),
                                                            StringComparison.OrdinalIgnoreCase));
        }

        private static void CheckLocation(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new SecurityException("The package path contains a reparse point.");
        }

        private static string InstallDirectory(string name)
        {
            int origin, length = 0;
            if (GetStagedPackageOrigin(name, out origin) != 0) throw Unsupported();
            RequireStore(origin);
            if (GetPackagePathByFullName(name, ref length, null) != InsufficientBuffer || length <= 1)
                throw Unsupported();
            StringBuilder path = new StringBuilder(length);
            if (GetPackagePathByFullName(name, ref length, path) != 0) throw Unsupported();
            string directory = path.ToString();
            if (!IsStorePath(directory, name) || new DriveInfo(Path.GetPathRoot(directory)).DriveType != DriveType.Fixed)
                throw new SecurityException("Untrusted package location.");
            for (DirectoryInfo d = new DirectoryInfo(directory); d != null; d = d.Parent)
                CheckLocation(d.FullName);
            return directory;
        }

        internal static string ReadEntryPoint(TextReader input)
        {
            bool ignored;
            return ReadEntryPoint(input, out ignored);
        }

        internal static string ReadEntryPoint(TextReader input, out bool hasAlias)
        {
            XmlReaderSettings settings = new XmlReaderSettings {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4194304
            };
            XmlDocument document = new XmlDocument { XmlResolver = null };
            using (XmlReader reader = XmlReader.Create(input, settings)) document.Load(reader);
            XmlNamespaceManager ns = new XmlNamespaceManager(document.NameTable);
            ns.AddNamespace("p", "http://schemas.microsoft.com/appx/manifest/foundation/windows10");
            XmlNodeList apps = document.SelectNodes("/p:Package/p:Applications/p:Application[@Id='App']", ns);
            if (apps.Count != 1) throw Unsupported();
            string entry = ((XmlElement)apps[0]).GetAttribute("Executable").Replace('/', '\\');
            ns.AddNamespace("u", "http://schemas.microsoft.com/appx/manifest/uap/windows10/3");
            ns.AddNamespace("d", "http://schemas.microsoft.com/appx/manifest/desktop/windows10");
            XmlNodeList aliases = apps[0].SelectNodes(
                "p:Extensions/u:Extension[@Category='windows.appExecutionAlias' and not(@Executable)]" +
                "/u:AppExecutionAlias/d:ExecutionAlias[@Alias='" + Alias + "']", ns);
            if (aliases.Count > 1) throw Unsupported();
            hasAlias = aliases.Count == 1;
            foreach (string allowed in new[] { @"app\ChatGPT.exe", @"app\Codex.exe" })
                if (String.Equals(entry, allowed, StringComparison.OrdinalIgnoreCase)) return allowed;
            throw Unsupported();
        }

        internal static DesktopPackage FindVerifiedPackage()
        {
            try
            {
                string name = GetMainPackage();
                if (name == null) return null;
                string directory = InstallDirectory(name);
                string manifest = Path.Combine(directory, "AppxManifest.xml");
                CheckLocation(manifest);
                string executable;
                bool hasAlias;
                using (StreamReader reader = File.OpenText(manifest))
                    executable = Path.Combine(directory, ReadEntryPoint(reader, out hasAlias));
                CheckLocation(Path.GetDirectoryName(executable));
                CheckLocation(executable);
                VerifySignature(executable);
                return new DesktopPackage(executable, name, hasAlias);
            }
            catch (EntryPointNotFoundException) { throw Unsupported(); }
            catch (XmlException) { throw Unsupported(); }
            catch (IOException) { throw Unsupported(); }
#if !HUB_READONLY
            catch (UnauthorizedAccessException) { throw Unsupported(); }
#endif
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustFile
        {
            internal int Size;
            internal IntPtr Path, Handle, KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            internal int Size;
            internal IntPtr PolicyCallback, SipClient;
            internal int UiChoice, RevocationChecks, UnionChoice;
            internal IntPtr File;
            internal int StateAction;
            internal IntPtr State, Url;
            internal int Flags, UiContext;
            internal IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, int index, bool counter, int counterIndex);
        [DllImport("wintrust.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, int index);
        [DllImport("crypt32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern int CertGetNameStringW(IntPtr cert, int type, int flags,
            [MarshalAs(UnmanagedType.LPStr)] string oid, StringBuilder name, int length);

        // Inspect the leaf of the exact chain accepted by WinVerifyTrust.
        private static string VerifiedCommonName(IntPtr state)
        {
            IntPtr data = WTHelperProvDataFromStateData(state);
            if (data == IntPtr.Zero) return null;
            IntPtr signer = WTHelperGetProvSignerFromChain(data, 0, false, 0);
            if (signer == IntPtr.Zero) return null;
            IntPtr providerCert = WTHelperGetProvCertFromChain(signer, 0);
            if (providerCert == IntPtr.Zero) return null;
            // CRYPT_PROVIDER_CERT starts with DWORD cbStruct and an aligned PCCERT_CONTEXT.
            IntPtr cert = Marshal.ReadIntPtr(providerCert, IntPtr.Size);
            if (cert == IntPtr.Zero) return null;
            StringBuilder name = new StringBuilder(256);
            int length = CertGetNameStringW(cert, 3, 0, "2.5.4.3", name, name.Capacity);
            return length == name.Length + 1 ? name.ToString() : null;
        }

        internal static void RequireSigner(string name)
        {
            if (name != "OpenAI OpCo, LLC")
                throw new SecurityException("Unexpected application signer.");
        }

        private static void VerifySignature(string path)
        {
            RequireSigner(VerifiedSigner(path));
        }

        internal static string VerifiedSigner(string path)
        {
            Guid action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // GENERIC_VERIFY_V2
            TrustFile file = new TrustFile { Size = Marshal.SizeOf(typeof(TrustFile)) };
            TrustData data = new TrustData {
                Size = Marshal.SizeOf(typeof(TrustData)),
                UiChoice = 2, UnionChoice = 1, StateAction = 1, // NONE, FILE, VERIFY
                RevocationChecks = 1,
#if HUB_READONLY
                Flags = 0x1000 | 0x80 | 0x2000 // Cache-only certificate retrieval for automatic checks
#else
                Flags = 0x80 | 0x2000 // Check chain except root, disable MD2/MD4
#endif
            };
            try
            {
                file.Path = Marshal.StringToHGlobalUni(path);
                data.File = Marshal.AllocHGlobal(file.Size);
                Marshal.StructureToPtr(file, data.File, false);
                try
                {
                    if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0 || data.State == IntPtr.Zero)
                        throw new SecurityException("The application signature could not be verified.");
                    return VerifiedCommonName(data.State);
                }
                finally
                {
                    data.StateAction = 2; // WTD_STATEACTION_CLOSE
                    WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(data.File);
                Marshal.FreeHGlobal(file.Path);
            }
        }
    }
}
