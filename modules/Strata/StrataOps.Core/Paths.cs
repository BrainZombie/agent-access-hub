namespace StrataOps.Core;

public sealed class OpsPaths
{
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string Home(string variable, string fallback)
    {
        var value = Environment.GetEnvironmentVariable(variable)?.Trim();
        return !string.IsNullOrWhiteSpace(value) && Path.IsPathFullyQualified(value) && value.Length>=3 && value[1]==':' &&
            new DriveInfo(value[..3]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram
            ? Path.GetFullPath(value) : fallback;
    }

    public static OpsPaths Default { get; } = new(Home("AGENTHUB_STRATA_HOME",
        Path.Combine(Local, "AgentAccessHub", "strata")));

    public string Root { get; }
    public string ProfilesConfigPath { get; }
    public string ProfilesDir { get; }
    public string StateDir { get; }
    public string LogDir { get; }
    public string ActiveStatePath { get; }
    public string LockPath { get; }
    public string OmpStudioDir { get; }
    public string OmpDesktopExe { get; }
    public string DefaultControlDir { get; }
    public string ComfyHome { get; }
    public string ComfyLauncherPath { get; }
    public bool OmpHostInstalled =>
        (File.Exists(Path.Combine(OmpStudioDir, "node", "node.exe")) &&
         File.Exists(Path.Combine(OmpStudioDir, "web", "host.mjs"))) ||
        File.Exists(Path.Combine(OmpStudioDir, "omp-studio-web.cmd"));

    public OpsPaths(string root, string? ompStudioDir = null, string? ompDesktopExe = null,
        string? defaultControlDir = null, string? comfyLauncherPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
        ProfilesConfigPath = Path.Combine(Root, "profiles.json");
        ProfilesDir = Path.Combine(Root, "profiles");
        StateDir = Path.Combine(Root, "state");
        LogDir = Path.Combine(Root, "logs");
        ActiveStatePath = Path.Combine(StateDir, "active.json");
        LockPath = Path.Combine(StateDir, "switch.lock");
        var installedOmp = Path.Combine(Local, "Programs", "OMP Studio");
        OmpStudioDir = ompStudioDir ?? Home("AGENTHUB_OMP_HOME", installedOmp);
        var desktop = Path.Combine(OmpStudioDir, "OMP Studio.exe");
        OmpDesktopExe = ompDesktopExe ?? (File.Exists(desktop) ? desktop : Path.Combine(installedOmp, "OMP Studio.exe"));
        DefaultControlDir = defaultControlDir ?? Home("AGENTHUB_STRATA_CLI_HOME", Path.Combine(Root, "strata-cli"));
        ComfyHome = Path.GetDirectoryName(comfyLauncherPath) ??
            Home("AGENTHUB_COMFY_HOME", Path.Combine(Local, "Programs", "ComfyUI"));
        var launcher = Path.Combine(ComfyHome, "launch_comfyui.cmd");
        var portable = Path.Combine(ComfyHome, "run_nvidia_gpu.bat");
        ComfyLauncherPath = comfyLauncherPath ?? (File.Exists(launcher) || !File.Exists(portable) ? launcher : portable);
    }
}
