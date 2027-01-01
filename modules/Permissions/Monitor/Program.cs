using System;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using System.Reflection;
using System.IO;

[assembly: AssemblyTitle("Agent Access Hub - Permissions")]
namespace AgentPermissions {
    static class Program {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
        [STAThread]
        static int Main(string[] args) {
            if(args.Length==1 && args[0]=="--json") {
                try {
                    var report=Inventory.Take();
                    using(var stdout=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false))){
                        stdout.WriteLine(new JavaScriptSerializer().Serialize(report));
                    }
                    return report.Warnings+report.Denied>0?2:(report.Unknown+report.Unchecked>0 || report.Processes.Count==0?3:0);
                } catch(Exception ex) { Console.Error.WriteLine(ex.GetType().Name);return 1; }
            }
            if(args.Length>0) return 64;
            SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new Dashboard());
            return 0;
        }
    }
    sealed class Dashboard : Form {
        readonly Label heading=new Label(), status=new Label(), footer=new Label();
        readonly Button refresh=new Button();
        readonly CheckBox auto=new CheckBox();
        readonly ListView list=new ListView();
        readonly Timer timer=new Timer{Interval=10000};
        readonly Color ink=Color.FromArgb(34,36,68), accent=Color.FromArgb(88,82,201);
        bool busy;
        public Dashboard() {
            Text="智能体权限监测  ·  Agent Access Hub";
            Font=new Font("Microsoft YaHei UI",9.5f);
            BackColor=Color.FromArgb(244,245,255);ForeColor=ink;DoubleBuffered=true;
            AutoScaleDimensions=new SizeF(96,96);
            AutoScaleMode=AutoScaleMode.Dpi;
            StartPosition=FormStartPosition.CenterScreen;
            ClientSize=new Size(1100,655);MinimumSize=new Size(810,445);
            heading.SetBounds(22,16,460,39);heading.Text="智能体权限监测";
            heading.Font=new Font(Font.FontFamily,17,FontStyle.Bold);
            status.SetBounds(24,61,790,30);
            refresh.SetBounds(956,27,120,37);refresh.Text="立即刷新";
            refresh.FlatStyle=FlatStyle.Flat;refresh.FlatAppearance.BorderSize=0;
            refresh.BackColor=accent;refresh.ForeColor=Color.White;
            refresh.EnabledChanged+=delegate {
                refresh.BackColor=refresh.Enabled?accent:Color.FromArgb(216,227,233);
                refresh.Text=refresh.Enabled?"立即刷新":"正在检查";
            };
            auto.SetBounds(795,34,154,28);auto.Text="每 10 秒刷新";auto.Checked=true;
            auto.Anchor=refresh.Anchor=AnchorStyles.Right|AnchorStyles.Top;
            status.Anchor=AnchorStyles.Top|AnchorStyles.Left|AnchorStyles.Right;
            list.SetBounds(24,99,1052,493);list.BackColor=Color.White;list.ForeColor=ink;
            list.Anchor=AnchorStyles.Top|AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
            list.View=View.Details;list.FullRowSelect=true;list.HideSelection=false;list.MultiSelect=false;
            list.HeaderStyle=ColumnHeaderStyle.Nonclickable;list.BorderStyle=BorderStyle.None;
            list.SmallImageList=new ImageList{ImageSize=new Size(1,29)};
            string[] headings={"角色","PID","完整性","已提权","关联进程","判断"};
            int[] widths={188,76,106,84,245,309};
            for(int i=0;i<headings.Length;i++) list.Columns.Add(headings[i],widths[i]);
            list.Resize+=delegate {list.Columns[5].Width=Math.Max(242,list.ClientSize.Width-list.Columns.Cast<ColumnHeader>().Take(5).Sum(c=>c.Width)-25);};
            footer.SetBounds(24,609,1054,37);footer.Anchor=AnchorStyles.Left|AnchorStyles.Right|AnchorStyles.Bottom;
            footer.ForeColor=Color.FromArgb(67,87,105);
            footer.Text="双击进程查看目录、文件与令牌检查。DACL 表示访问规则，不代表实际调用已通过。";
            list.ShowItemToolTips=true;
            list.ItemActivate+=delegate {
                if(list.SelectedItems.Count==0)return;
                var item=list.SelectedItems[0];
                MessageBox.Show(this,item.ToolTipText,"能力检查 · "+item.Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
            };
            Controls.AddRange(new Control[]{heading,status,auto,refresh,list,footer});
            refresh.Click+=delegate {Scan();};
            Shown+=delegate {Scan();timer.Start();};
            timer.Tick+=delegate {if(auto.Checked && WindowState!=FormWindowState.Minimized)Scan();};
            FormClosed+=delegate {timer.Dispose();};
        }

        async void Scan(){
            if(busy || IsDisposed)return;
            busy=true;refresh.Enabled=false;
            if(list.Items.Count==0)status.Text="正在读取进程令牌…";
            try{
                var report=await Task.Run(()=>Inventory.Take());
                if(IsDisposed)return;
                int top=list.TopItem==null ? 0 : list.TopItem.Index;
                list.BeginUpdate();
                try {
                    list.Items.Clear();
                    foreach(var r in report.Processes.OrderByDescending(p=>p.State=="mismatch").ThenByDescending(p=>p.State=="unknown")){
                        var item=new ListViewItem(new[]{r.Role,r.Pid.ToString(),r.Level,
                            r.Elevated==null?"未知":(r.Elevated.Value?"是":"否"),
                            String.IsNullOrEmpty(r.Host)?"—":r.Host,r.Denied>0?"DACL 拒绝 "+r.Denied:r.ObserverLimited?"观察者受限":r.Unchecked>0?"DACL 未确认 "+r.Unchecked:r.Note});
                        item.ToolTipText=r.Chain+"   "+r.Level+"\n"+r.Note+(r.ShellKind==null?"":"\n"+r.ShellMode+" · "+r.Exe)+
                            "\n受限 SID "+r.Restricted+"   AppContainer "+r.Container+"\n\n"+r.ElevationAdvice+"\n\n"+String.Join("\n",r.Checks.ToArray())+
                            "\n\n仅评估目标进程令牌与指定对象的 DACL。应用策略、沙箱、网络与凭证需另行验证。";
                        if(r.State=="mismatch"||r.State=="unknown"||r.Denied+r.Unchecked>0){
                            item.BackColor=Color.FromArgb(255,241,220);item.ForeColor=Color.FromArgb(139,66,12);
                        }else if(list.Items.Count%2==1)item.BackColor=Color.FromArgb(241,247,248);
                        list.Items.Add(item);
                    }
                } finally { list.EndUpdate(); }
                if(top>0 && top<list.Items.Count)list.TopItem=list.Items[top];
                status.Text=String.Format("{0:HH:mm:ss}    已识别 {1} 个进程     权限差异 {2}     未确认 {3}",
                    DateTime.Now,report.Processes.Count,report.Warnings,report.Unknown);
                status.Text+="    观察受限 "+report.ObserverLimited+"    DACL 拒绝 "+report.Denied+"    未检查 "+report.Unchecked;
                status.ForeColor=report.Warnings+report.Unknown+report.Denied+report.Unchecked>0?Color.FromArgb(155,76,18):accent;
            } catch(Exception e){
                if(!IsDisposed){status.Text="本轮查询失败，数据未刷新 · "+e.GetType().Name;status.ForeColor=Color.Firebrick;}
            } finally {busy=false;if(!IsDisposed)refresh.Enabled=true;}
        }
    }
}
