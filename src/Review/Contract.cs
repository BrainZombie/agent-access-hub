using System;

internal static class ReviewContract
{
    internal const string Prefix = "AgentHub.Review.";
    internal const int Limit = 2 * 1024 * 1024;
    internal static bool Supports(string scope)
    {
        switch (scope) {
            case "Permissions": case "Shell": case "Pi": case "Claude":
            case "ChatGPT": case "Orca": case "Dsh": case "Cua":
            case "Omp": case "Strata": case "Comfy": return true;
            default: return false;
        }
    }

    // Only path hints for read-only ACL evaluation. No executable names or commands.
    internal static readonly string[] Keys = {
        "AGENTHUB_WORKSPACE", "AGENTHUB_PI_HOME", "AGENTHUB_ORCA_HOME",
        "AGENTHUB_CUA_HOME", "AGENTHUB_CLAUDE_HOME", "AGENTHUB_DSH_HOME",
        "AGENTHUB_OMP_HOME", "AGENTHUB_COMFY_HOME", "PI_CODING_AGENT_DIR", "CLAUDE_CONFIG_DIR", "CODEX_HOME", "DSH_HOME"
    };
}
