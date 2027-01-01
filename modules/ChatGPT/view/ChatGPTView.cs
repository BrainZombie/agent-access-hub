using AdminLauncher;
namespace AIHub;

public static class ChatGPTView
{
#nullable enable
    public static Func<string, Task<string>>? Recheck { get; set; }
#nullable restore
    public static Form Create() => new ChatGPTPanel();
}

internal sealed partial class ChatGPTPanel : Form { }
