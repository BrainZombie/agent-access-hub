using System;
using System.Collections.Generic;
using System.Linq;

namespace AdminLauncher
{
    internal sealed class ProcessRow
    {
        public readonly string Role;
        public readonly int Pid;
        public readonly bool? Elevated;

        public ProcessRow(string role, int pid, bool? elevated)
        {
            Role = role;
            Pid = pid;
            Elevated = elevated;
        }
    }

    internal sealed class Snapshot
    {
        public bool Running;
        public bool Ambiguous;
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
            return ServerIds().SetEquals(previous.ServerIds());
        }

        private HashSet<string> ServerIds()
        {
            return new HashSet<string>(Rows.Where(row => row.Role == "desktop" ||
                row.Role == "app-server" || row.Role == "exec-server")
                .Select(row => row.Role + "/" + row.Pid));
        }
    }

    internal enum Status
    {
        Verified = 0, Standard = 1, Unknown = 2, NotRunning = 3, NeedAdmin = 4,
        Busy = 5, Missing = 6, Untrusted = 7, Unsupported = 8, LaunchFailed = 9,
        UserMismatch = 10, AccessDenied = 11, InvalidArgs = 64, Cancelled = 1223
    }

    internal sealed class Result
    {
        public readonly Status Code;
        public readonly Snapshot State;
        public Result(Status code, Snapshot state = null)
        {
            Code = code;
            State = state ?? new Snapshot();
        }
    }
}
