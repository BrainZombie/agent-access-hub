using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

internal sealed class Diagnostics : Form
{
    readonly string root=Preferences.StrataRoot;
    readonly ComboBox task=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly ComboBox profile=new(){DropDownStyle=ComboBoxStyle.DropDownList};
    readonly HubButton run=new("运行检查",true);
    readonly Label state=new(){AutoEllipsis=true,ForeColor=Style.Muted};
    readonly TextBox result=new(){Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,
        BackColor=Color.White,BorderStyle=BorderStyle.None,Font=new Font("Consolas",10.5f)};
    readonly (string title,string[] args)[] checks=[
        ("只读体检",["doctor"]),("运行状态",["status"]),("所有模型档位",["list"]),
        ("预检模型档位",["check"]),("演练切换",["dry"]),
        ("OMP 服务状态",["omp","status"]),("服务路径",["paths"]),
        ("Strata 最近日志",["logs","strata","-n","30"]),("OMP 最近日志",["logs","omp","-n","30"]),("面板最近日志",["logs","panel","-n","30"])];
    static bool NeedsProfile(string[] args) => args is ["check"] or ["dry"];
    readonly CancellationTokenSource closing=new();
    bool running;
    public Diagnostics(){
        Text="Strata · 只读诊断";BackColor=Style.Bg;Font=new Font("Microsoft YaHei UI",10);
        StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(862,546);MinimumSize=new Size(730,350);
        task.SetBounds(18,21,198,32);profile.SetBounds(234,21,350,32);run.SetBounds(606,17,116,36);
        state.SetBounds(18,64,816,30);result.SetBounds(18,100,825,430);
        result.Anchor=AnchorStyles.Left|AnchorStyles.Top|AnchorStyles.Bottom|AnchorStyles.Right;
        Controls.AddRange([task,profile,run,state,result]);
        foreach(var item in checks)task.Items.Add(item.title);
        try{
            using var doc=JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root,"profiles.json")));
            foreach(var row in doc.RootElement.GetProperty("profiles").EnumerateArray()){
                var id=row.GetProperty("id").GetString();
                if(id!=null && Regex.IsMatch(id,@"^[\w][\w.-]{0,95}$"))profile.Items.Add(id);
            }
            if(profile.Items.Count>0)profile.SelectedIndex=0;
        }catch{state.Text="档位目录不兼容。其他诊断仍可运行。";}
        void Toggle(){
            bool needs=task.SelectedIndex>=0 && NeedsProfile(checks[task.SelectedIndex].args);
            profile.Enabled=needs&&!running;task.Enabled=!running;
            run.Enabled=!running&&(!needs||profile.SelectedIndex>=0);
        }
        task.SelectedIndexChanged+=(_,_)=>Toggle();task.SelectedIndex=0;
        run.Click+=async(_,_)=>{running=true;Toggle();await Execute();running=false;if(!IsDisposed)Toggle();};
        Shown+=(_,_)=>run.PerformClick();
        FormClosed+=(_,_)=>closing.Cancel();
    }
    static async Task<string> Limited(StreamReader reader,CancellationToken ct){
        char[] piece=new char[4096];var buf=new StringBuilder();int n;
        while((n=await reader.ReadAsync(piece.AsMemory(),ct))>0){
            if(buf.Length+n>384000)throw new InvalidDataException();
            buf.Append(piece,0,n);
        }
        return buf.ToString();
    }
    async Task Execute(){
        var entry=checks[task.SelectedIndex];
        var cmd=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,@"tools\Strata\llm.exe")){
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Directory.Exists(root)?root:AppContext.BaseDirectory,
            RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8,
            RedirectStandardError=true,StandardErrorEncoding=Encoding.UTF8};
        foreach(string arg in entry.args)cmd.ArgumentList.Add(arg);
        if(NeedsProfile(entry.args))cmd.ArgumentList.Add((string)profile.SelectedItem!);
        state.Text=entry.title+" · 正在读取";result.Clear();
        using var timer=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);timer.CancelAfter(20000);
        try{
            using var p=Process.Start(cmd)??throw new InvalidOperationException();
            try{
                var stdout=Limited(p.StandardOutput,timer.Token);var stderr=Limited(p.StandardError,timer.Token);
                await Task.WhenAll(stdout,stderr,p.WaitForExitAsync(timer.Token));
                if(!IsDisposed){
                    state.Text=entry.title+"  ·  退出码 "+p.ExitCode+"  ·  仅查看和预检，未执行切换";
                    result.Text=((await stdout)+(await stderr)).ReplaceLineEndings();
                }
            }finally{if(!p.HasExited)p.Kill(true);}
        }catch(Exception e){if(!IsDisposed)state.Text=entry.title+" 未完成 · "+e.GetType().Name;}
    }
}
