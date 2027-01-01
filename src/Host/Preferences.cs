using System.Text.Json;
using System.Globalization;

internal static class Preferences
{
    internal static readonly (string Key,string Label,string Help)[] Fields=[
        ("WORKSPACE","权限检查工作区","默认检查当前用户目录，选择你的代码目录可核对写入权限"),
        ("STRATA_HOME","Strata 工作目录","包含 profiles.json 和 profiles 子目录"),
        ("STRATA_CLI_HOME","Strata 引擎目录","可选，指定包含 strata.py 与 python 子目录的默认控制目录"),
        ("COMFY_HOME","ComfyUI","包含启动脚本的根目录。无需填写即可观察临时实例"),
        ("OMP_HOME","OMP Studio","安装目录或包含 web、node 的工作目录"),
        ("PI_HOME","Pi","默认使用用户目录下的 .pi\\agent"),
        ("CLAUDE_BIN","Claude Code 入口","可选，包含 claude.exe 或 claude.cmd 的本机目录"),
        ("CLAUDE_HOME","Claude Code 设置","默认使用用户目录下的 .claude"),
        ("ORCA_HOME","Orca","应用安装目录，包含 resources\\bin"),
        ("DSH_HOME","DeepSeek Harness","默认使用用户目录下的 .dsh"),
        ("CUA_HOME","CUA","默认使用本地应用数据目录下的 Codex-CUA-Compatibility"),
        ("STRATA_PORT","Pi 目录检查端口","选填，仅在手动检查时查询本机 /v1/models"),
        ("DSH_PORT","DSH 健康端口","选填，仅检查本机 /health，不发送凭据")
    ];
    static string Root=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AgentAccessHub");
    static string FileName=>Path.Combine(Root,"paths.json");
    public static string StrataRoot=>Environment.GetEnvironmentVariable("AGENTHUB_STRATA_HOME")??Path.Combine(Root,"strata");
    public static Dictionary<string,string> Values {get;private set;}=new();
    public static bool Malformed {get;private set;}
    public static bool Port(string key)=>key.EndsWith("_PORT",StringComparison.Ordinal);
    static bool Valid(string key,string value){
        if(Port(key))return ushort.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out ushort n)&&n>0;
        if(!Path.IsPathFullyQualified(value)||value.Length<3||value[1]!=':'||!char.IsAsciiLetter(value[0])||value.IndexOfAny(Path.GetInvalidPathChars())>=0)return false;
        return new DriveInfo(value[..3]).DriveType is DriveType.Fixed or DriveType.Removable or DriveType.Ram;
    }
    public static void Load(){
        try{
            if(!File.Exists(FileName))return;
            if(new FileInfo(FileName).Length>65536)throw new InvalidDataException();
            var obj=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(FileName))??throw new InvalidDataException();
            foreach(var (key,_,_) in Fields){
                if(!obj.TryGetValue(key,out var value))continue;
                try{
                    if(string.IsNullOrWhiteSpace(value)||!Valid(key,value)){Malformed=true;continue;}
                    Values[key]=value;
                    string name="AGENTHUB_"+key;
                    if(string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name)))Environment.SetEnvironmentVariable(name,value);
                }catch{Malformed=true;}
            }
        }catch{Malformed=true;}
    }
    public static void Save(Dictionary<string,string> proposed){
        foreach(var (key,label,_) in Fields){
            if(!proposed.TryGetValue(key,out var value))continue;
            if(!Valid(key,value)||(!Port(key)&&!Directory.Exists(value)))
                throw new ArgumentException(label+(Port(key)?" 需要 1 到 65535 的端口号":" 需要已存在的本地目录"));
        }
        Directory.CreateDirectory(Root);
        string temp=Path.Combine(Root,Guid.NewGuid().ToString("N")+".tmp");
        try{
            File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(proposed,new JsonSerializerOptions{WriteIndented=true}));
            if(File.Exists(FileName))File.Replace(temp,FileName,FileName+".bak");
            else File.Move(temp,FileName);
            Values=proposed;Malformed=false;
        }finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

internal sealed class Locations : Form
{
    public Locations(){
        Text="路径与端口  ·  Agent Access Hub";Font=new("Microsoft YaHei UI",10);
        BackColor=Style.Bg;StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;
        ClientSize=new Size(770,645);MinimumSize=new Size(555,380);AutoScaleMode=AutoScaleMode.Dpi;
        var header=new Label{Text=Preferences.Malformed?"部分设置无法读取，已使用默认值。保存时将备份旧文件。":"留空即可自动发现。自定义设置只保存在当前用户的本机目录，环境变量优先。",
            ForeColor=Style.Ink,Dock=DockStyle.Top,Height=56,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(18,0,10,0)};
        var scroll=new Panel{Dock=DockStyle.Fill,AutoScroll=true,BackColor=Color.White};
        var save=new HubButton("保存设置",true){Size=new(120,38)};
        var cancel=new HubButton("取消"){Size=new(92,38),DialogResult=DialogResult.Cancel};
        var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=63,Padding=new Padding(10),FlowDirection=FlowDirection.RightToLeft};
        actions.Controls.AddRange([save,cancel]);CancelButton=cancel;
        Controls.AddRange([scroll,header,actions]);
        var fields=new Dictionary<string,TextBox>();
        foreach(var (key,name,help) in Preferences.Fields.Reverse()){
            var row=new Panel{Dock=DockStyle.Top,Height=74,Width=730};
            var title=new Label{Text=name,ForeColor=Style.Ink,TextAlign=ContentAlignment.MiddleLeft};
            title.SetBounds(18,7,155,33);
            var edit=new TextBox{Text=Preferences.Values.GetValueOrDefault(key,""),AccessibleName=name,PlaceholderText="自动"};
            edit.SetBounds(180,10,458,32);edit.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
            fields.Add(key,edit);
            var hint=new Label{ForeColor=Style.Muted,Text=help,AutoEllipsis=true,Font=new Font(Font.FontFamily,9)};
            hint.SetBounds(180,41,534,24);hint.Anchor=edit.Anchor;
            row.Controls.AddRange([title,edit,hint]);
            if(!Preferences.Port(key)){
                var browse=new HubButton("浏览"){AccessibleName="选择 "+name};
                browse.SetBounds(648,7,72,33);browse.Anchor=AnchorStyles.Top|AnchorStyles.Right;
                browse.Click+=(_,_)=>{
                    using var select=new FolderBrowserDialog{Description=name,UseDescriptionForTitle=true,ShowNewFolderButton=false};
                    if(Directory.Exists(edit.Text))select.SelectedPath=edit.Text;
                    if(select.ShowDialog(this)==DialogResult.OK)edit.Text=select.SelectedPath;
                };
                row.Controls.Add(browse);
            }
            row.TabIndex=Preferences.Fields.Length-fields.Count;
            scroll.Controls.Add(row);
        }
        Shown+=(_,_)=>{fields["WORKSPACE"].Focus();scroll.AutoScrollPosition=Point.Empty;};
        save.Click+=(_,_)=>{
            try{
                Preferences.Save(fields.Where(p=>!string.IsNullOrWhiteSpace(p.Value.Text)).ToDictionary(p=>p.Key,p=>p.Value.Text.Trim()));
                MessageBox.Show(this,"已保存在当前用户目录。重新打开面板后应用，运行中的任务不受影响。",Text);
                DialogResult=DialogResult.OK;
            }catch(Exception ex){MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        };
    }
}
