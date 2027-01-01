using AdminLauncher;
namespace AIHub;

public static class ChatGPTView
{
#nullable enable
    public static Func<string, Task<string>>? Recheck { get; set; }
#nullable restore
    public static Form Create() => new ChatGPTPanel();
    public static string CaptureIdle(Form view) => ((ChatGPTPanel)view).CaptureIdle();
    public static void RestoreIdle(Form view,string value) => ((ChatGPTPanel)view).RestoreIdle(value);
}

internal sealed partial class ChatGPTPanel : Form { }
