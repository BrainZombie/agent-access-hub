using AdminLauncher;
namespace AIHub;

public static class ChatGPTView
{
    public static Form Create() => new ChatGPTPanel();
}

internal sealed partial class ChatGPTPanel : Form { }
