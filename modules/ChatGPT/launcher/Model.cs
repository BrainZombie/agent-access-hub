#if HUB_READONLY && !HUB_ELEVATED_CHECK
#pragma warning disable 8600, 8601, 8602, 8603, 8604, 8618, 8625
#endif
using System;
using System.Collections.Generic;
using System.Linq;

namespace AdminLauncher
{
    internal enum DesktopIdentity { Unknown, None, Verified, Mismatch }

    internal sealed class ProcessRow
    {
        public readonly string Role;
        public readonly int Pid;
        public readonly int DesktopPid, ParentPid;
        public readonly long Born;
        public readonly DesktopIdentity Identity;
        public readonly bool NoArguments;
        public readonly bool? Elevated;

        public ProcessRow(string role, int pid, bool? elevated, int desktopPid = 0, int parentPid = 0,
                          long born = 0, DesktopIdentity identity = DesktopIdentity.Unknown, bool noArguments = false)
        {
            Role = role;
            Pid = pid;
            DesktopPid = desktopPid;
            ParentPid = parentPid;
            Born = born;
            Identity = identity;
            NoArguments = noArguments;
            Elevated = elevated;
        }
    }

    internal sealed class Snapshot
    {
        public bool Running;
        public bool Ambiguous;
        public bool HiddenFields { get; set; }
        public bool AccessDenied { get; set; }
        public bool InventoryUnavailable { get; set; }
        public readonly HashSet<int> HiddenCandidates = new HashSet<int>();
        public DesktopIdentity Identity;
        public readonly List<ProcessRow> Rows = new List<ProcessRow>();

        public bool Has(string role)
        {
            return Rows.Any(row => row.Role == role);
        }

        public bool Standard { get { return Rows.Any(row => row.Elevated == false); } }

        public bool Verified
        {
            get
            {
                return Running && !Ambiguous && Has("desktop") && Has("app-server") &&
                       Rows.All(row => row.Elevated == true);
            }
        }

        // A shell can finish between samples. Only compare the long-lived processes.
        public bool SameServers(Snapshot previous)
        {
            if (previous == null || !previous.Verified || !Verified) return false;
            return Identity == previous.Identity && ServerIds().SetEquals(previous.ServerIds());
        }

        private HashSet<string> ServerIds()
        {
            return new HashSet<string>(Rows.Where(row => row.Role == "desktop" ||
                row.Role == "app-server" || row.Role == "exec-server")
                .Select(row => row.Role + "/" + row.Pid + "/" + row.Born));
        }

        // Standard means at least one ordinary token. A successful ordinary launch
        // needs the whole stable desktop chain, not just one short-lived shell.
        internal bool StableDesktop(Snapshot previous)
        {
            return previous != null && Complete && previous.Complete &&
                   Identity == previous.Identity && ServerIds().SetEquals(previous.ServerIds()) &&
                   Rows.Where(r => r.Role == "desktop" || r.Role == "app-server" || r.Role == "exec-server")
                       .All(row => previous.Rows.Any(old => old.Role == row.Role && old.Pid == row.Pid &&
                           old.Born == row.Born && old.Elevated == row.Elevated));
        }
        internal bool Complete
        {
            get { return Running && !Ambiguous && !HiddenFields && !AccessDenied && !InventoryUnavailable &&
                HiddenCandidates.Count == 0 && Rows.Count(r => r.Role == "desktop") == 1 &&
                Has("app-server") && Rows.All(row => row.Elevated.HasValue); }
        }
        internal bool ClearToStart
        {
            get { return !Running && !Ambiguous && !HiddenFields && !AccessDenied && !InventoryUnavailable &&
                HiddenCandidates.Count == 0 && Rows.Count == 0; }
        }
    }

    internal enum Status
    {
        Verified = 0, Standard = 1, Unknown = 2, NotRunning = 3, NeedAdmin = 4,
        Busy = 5, Missing = 6, Untrusted = 7, Unsupported = 8, LaunchFailed = 9,
        UserMismatch = 10, AccessDenied = 11, IdentityMismatch = 12, AliasUnavailable = 13,
        AlreadyRunning = 17, StandardVerified = 18, LevelMismatch = 19, NoStandardDesktop = 20,
        InvalidArgs = 64, Cancelled = 1223
    }

    internal sealed class Result
    {
        public readonly Status Code;
        public readonly Snapshot State;
        public readonly bool RequireIdentity;
        public Result(Status code, Snapshot state = null, bool requireIdentity = false)
        {
            Code = code;
            State = state ?? new Snapshot();
            RequireIdentity = requireIdentity;
        }
    }
}
