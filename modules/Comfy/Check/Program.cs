using System.Globalization;
using System.Text;
using StrataOps.Core;

// Read-only compatibility entry point. It never starts the supplied script, acquires
// a lease or signals an existing service. Code 10 means the requested endpoint is live.
// DETACHED_PROCESS has no console. Changing the code page throws even if
// stdout has been redirected to a valid file by the calling batch script.
try { Console.OutputEncoding = new UTF8Encoding(false); }
catch (IOException) { }
if (args is not ["--launcher", var launcher, "--port", var portText] ||
    !Path.IsPathFullyQualified(launcher) ||
    !int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out int port) ||
    !PortRules.IsValid(port))
{
    Console.Error.WriteLine("ComfyCheck --launcher <absolute .cmd or .bat> --port <1..65535>");
    return 2;
}
try
{
    if (!ServiceLocations.Load()) throw new InvalidDataException();
    var root=OpsPaths.Default.Root;
    var configured=Environment.GetEnvironmentVariable("AGENTHUB_STRATA_HOME");
    if (!string.IsNullOrWhiteSpace(configured) && !string.Equals(Path.GetFullPath(configured),root,StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException();
    var controller=new ComfyController(new OpsPaths(root, comfyLauncherPath:Path.GetFullPath(launcher)));
    int.TryParse(Environment.GetEnvironmentVariable("COMFY_STRATA_WAIT_SEC"), out int waitSeconds);
    long deadline=Environment.TickCount64 + Math.Clamp(waitSeconds, 0, 300) * 1000L;
    var result=controller.CheckScriptStart(port, out bool live);
    while (result.WaitForStrata && Environment.TickCount64 < deadline)
    {
        Thread.Sleep((int)Math.Clamp(deadline - Environment.TickCount64, 0, 2000));
        result=controller.CheckScriptStart(port, out live);
    }
    Console.WriteLine(result.Message);
    if (result.Detail != null) Console.WriteLine(result.Detail);
    return live ? 10 : result.ExitCode;
}
catch(Exception ex) when (ex is not OutOfMemoryException)
{
    Console.Error.WriteLine($"ComfyUI preflight unavailable ({ex.GetType().Name}).");
    return 1;
}
