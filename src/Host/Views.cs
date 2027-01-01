using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Reflection;
using System.Text;

// The GUI owns placeholders only. Each optional page runs in a separate process.
// No foreign HWND is accepted without verifying the parent and the host executable.
internal sealed class Workspace : Panel
{
    readonly string key;
    readonly Label note=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,ForeColor=Style.Muted};
    readonly HubButton retry=new("重新载入");
    Process? worker;
    bool quitting,ready,parked;
    string? resume;
    Task lastWrite=Task.CompletedTask;
    static Task Send(Process page,string command)=>Task.Run(()=>{
        try{page.StandardInput.WriteLine(command);}
        catch(IOException){}catch(InvalidOperationException){}
    });
    TaskCompletionSource<bool>? pending;
    public Workspace(string key){
        this.key=key;
        resizeDelay.Tick+=(_,_)=>{
            resizeDelay.Stop();
            if(worker!=null&&ready&&!quitting){
                if(lastWrite.IsCompleted)lastWrite=Send(worker,"fit");
                else ScheduleFit();
            }
        };
        SizeChanged+=(_,_)=>ScheduleFit();
        VisibleChanged+=(_,_)=>{Wake();ScheduleFit();};
        AccessibleName=key+" 工作区";
        BackColor=Color.White;
        Controls.AddRange([retry,note]);
        retry.Size=new Size(112,36);retry.Visible=false;
        retry.Click+=(_,_)=>LoadPage();
        Resize+=(_,_)=>retry.Location=new Point((Width-retry.Width)/2,Height/2+42);
    }
    readonly System.Windows.Forms.Timer resizeDelay=new(){Interval=40};
    void ScheduleFit(){
        if(worker!=null&&!quitting&&!resizeDelay.Enabled)resizeDelay.Start();
    }
    // A minimized form can stay Visible throughout a minimize / restore cycle.
    public void Wake(){
        if(parked&&!quitting&&!IsDisposed&&Visible&&FindForm() is {WindowState:not FormWindowState.Minimized})
            LoadPage();
    }
    public void LoadPage(){
        if(worker!=null)return;
        parked=false;
        note.Visible=true;note.Text="正在载入 "+key+" …";
        retry.Visible=false;
        var si=new ProcessStartInfo(Environment.ProcessPath!){
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,
            RedirectStandardOutput=true,StandardInputEncoding=new UTF8Encoding(false),StandardOutputEncoding=Encoding.UTF8};
        si.ArgumentList.Add("--pane");si.ArgumentList.Add(key);
        si.ArgumentList.Add(Environment.ProcessId.ToString());si.ArgumentList.Add(Handle.ToInt64().ToString());
        try{
            var p=Process.Start(si)??throw new InvalidOperationException();
            worker=p;ready=false;lastWrite=Task.CompletedTask;
            _=Listen(p);
        }catch(Exception e){Failed("无法启动 · "+e.GetType().Name);}
    }
    void Failed(string text){
        if(IsDisposed||quitting)return;
        note.Visible=true;note.Text=text+"\r\n可以继续使用其他页面。";
        retry.Visible=true;retry.BringToFront();
    }
    async Task Listen(Process p){
        string? failure=null;
        try{
            // Only the embedded view may be retired before it reaches READY.
            // After that, the page can veto shutdown while a user action is running.
            string? first=await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20));
            if(first!="READY"){
                failure=first?.StartsWith("FAIL ")==true?first[5..]:"页面未就绪";
                return;
            }
            if(resume!=null){
                lastWrite=Send(p,"resume "+resume);
                resume=null;
            }
            ready=true;note.Visible=false;retry.Visible=false;ScheduleFit();
            while(await p.StandardOutput.ReadLineAsync() is string line){
                if(IsDisposed)break;
                if(line=="VETO")pending?.TrySetResult(false);
                if(line.StartsWith("PARK ",StringComparison.Ordinal)&&line.Length<=2053){
                    parked=true;
                    resume=line.Length==5?null:line[5..];
                }
                if(line.StartsWith("FAIL "))failure=line[5..];
            }
            await p.WaitForExitAsync();
        }catch(TimeoutException){
            failure="页面启动超时";
            try{if(!p.HasExited)p.Kill();}catch(Exception){}
        }catch(Exception e){failure=e.GetType().Name;}
        finally{
            if(worker==p){
                worker=null;
                p.Dispose();
                pending?.TrySetResult(true);
                if(!quitting){
                    if(parked&&failure==null)Wake(); // Restored before the worker finished exiting.
                    else {parked=false;Failed(failure??"页面已关闭");}
                }
            }
        }
    }
    public async Task<bool> RequestClose(){
        if(worker==null)return true;
        quitting=true;
        try{
            pending=new(TaskCreationOptions.RunContinuationsAsynchronously);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var current=worker;
            await lastWrite.WaitAsync(timeout.Token);
            if(current!=worker)return true;
            lastWrite=Send(current,"close");
            await lastWrite.WaitAsync(timeout.Token);
            return await pending.Task.WaitAsync(timeout.Token);
        }catch{return worker==null;}
        finally{pending=null;quitting=false;}
    }
    protected override void Dispose(bool disposing){
        if(disposing)resizeDelay.Dispose();
        if(disposing && worker!=null){
            quitting=true;
            var current=worker;
            _=Task.Run(()=>{try{current.StandardInput.Close();}catch{}});
        }
        base.Dispose(disposing);
    }
}

internal static class PaneHost
{
    [StructLayout(LayoutKind.Sequential)]struct Frame {public int X,Y,Right,Bottom;}
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr h,out Frame frame);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr GetAncestor(IntPtr h,uint ga);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")]static extern bool IsWindowEnabled(IntPtr h);
    sealed class Surface(IntPtr parent) : Panel {
        protected override CreateParams CreateParams {
            get {
                var p=base.CreateParams;
                p.Parent=parent;
                p.Style|=0x40000000|0x02000000|0x10000000;
                return p;
            }
        }
    }
    sealed class PageLoader(string root) : AssemblyLoadContext {
        protected override Assembly? Load(AssemblyName n){
            if(n.Name==null||n.Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)return null;
            var file=Path.Combine(root,n.Name+".dll");
            return File.Exists(file)?LoadFromAssemblyPath(file):null;
        }
    }
    public static int Run(string name,string parentId,string hwnd){
        var descriptor=PageCatalog.All.SingleOrDefault(d=>d.Id==name);
        if(descriptor==null||!int.TryParse(parentId,out int parent)||
            !long.TryParse(hwnd,out long handle))return 64;
        var target=(IntPtr)handle;
        using var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true};
        void Tell(string line){try{output.WriteLine(line);}catch(IOException){}}
        try{
            if(GetWindowThreadProcessId(target,out int id)==0||id!=parent)return 64;
            using var p=Process.GetProcessById(parent);
            if(!string.Equals(p.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))return 64;
            string root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"views",name));
            string file=Path.Combine(root,"HubView."+name+".dll");
            if(!File.Exists(file)){Tell("FAIL "+name+" 界面模块未安装");return 2;}
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            var load=new PageLoader(root);
            Type entry=load.LoadFromAssemblyPath(file).GetType("AIHub."+name+"View",true)!;
            if(name is "Permissions" or "ChatGPT")
                entry.GetProperty("Recheck")?.SetValue(null,(Func<string,Task<string>>)(workspace=>Review.Fetch(name,workspace)));
            using var form=(Form)entry.GetMethod("Create")!.Invoke(null,null)!;
            var closer=entry.GetMethod("Close",new[]{typeof(Form),typeof(CloseReason)});
            // Opt-in only. A module may refuse for as long as it owns a dialog, an
            // operation or state it cannot recreate. Never kill it on an idle timeout.
            var capture=entry.GetMethod("CaptureIdle",new[]{typeof(Form)});
            var restore=entry.GetMethod("RestoreIdle",new[]{typeof(Form),typeof(string)});
            using var rootPanel=new Surface(target){BackColor=form.BackColor,AutoScroll=true};
            form.TopLevel=false;form.FormBorderStyle=FormBorderStyle.None;
            form.StartPosition=FormStartPosition.Manual;form.Location=Point.Empty;
            rootPanel.Controls.Add(form);
            _=rootPanel.Handle;
            using var timer=new System.Windows.Forms.Timer{Interval=750};
            using var app=new ApplicationContext();
            bool done=false,showing=true,ready=false;
            void Quit(){
                if(done)return;
                bool allow=true;
                if(!form.IsDisposed){
                    if(closer!=null)allow=closer.Invoke(null,new object[]{form,CloseReason.UserClosing}) is true;
                    else{form.Close();allow=form.IsDisposed||done;}
                }
                if(!allow){Tell("VETO");return;}
                done=true;app.ExitThread();
            }
            form.FormClosed+=(_,_)=>{done=true;app.ExitThread();};
            long hiddenAt=0;
            bool Exposed()=>IsWindowVisible(target)&&!IsIconic(GetAncestor(target,2));
            void Park(){
                if(capture==null||!ready||done||showing||form.Visible||form.IsDisposed||
                    !IsWindowEnabled(form.Handle)||!IsWindowEnabled(rootPanel.Handle)||
                    !IsWindowEnabled(GetAncestor(target,2))||rootPanel.AutoScrollPosition!=Point.Empty||
                    Application.OpenForms.Cast<Form>().Any(f=>f!=form&&!f.IsDisposed))return;
                string data;
                try{
                    if(capture.Invoke(null,[form]) is not string state || state.Length>512 ||
                        (state.Length!=0&&restore==null))return;
                    data=Convert.ToBase64String(Encoding.UTF8.GetBytes(state));
                }catch{ return; }
                if(Exposed())return;
                Quit();
                if(done)Tell("PARK "+data);
            }
            void Fit(){
                if(done)return;
                if(p.HasExited||GetWindowThreadProcessId(target,out int owner)==0||owner!=parent||!GetClientRect(target,out var rect)){Quit();return;}
                bool visible=Exposed();
                if(visible!=showing && ready){
                    showing=visible;
                    form.Visible=visible;
                    hiddenAt=visible?0:Environment.TickCount64;
                    timer.Interval=visible?750:1600;
                }
                if(!visible&&hiddenAt!=0&&Environment.TickCount64-hiddenAt>=45000){
                    hiddenAt=Environment.TickCount64;
                    Park();
                }
                if(!visible)return;
                if(rootPanel.Width!=rect.Right||rootPanel.Height!=rect.Bottom||!ready){
                    rootPanel.SetBounds(0,0,rect.Right,rect.Bottom);

                }
            }
            Fit();
            rootPanel.Show();
            form.Show();ready=true;
            int minW=Math.Max(form.MinimumSize.Width,descriptor.MinWidth*form.DeviceDpi/96);
            int minH=Math.Max(form.MinimumSize.Height,descriptor.MinHeight*form.DeviceDpi/96);
            void Layout(){
                if(!ready||form.IsDisposed||!showing)return;
                if(name=="ChatGPT"){
                    // Allow the parent resize to finish before replacing its old scroll range.
                    // Width includes any scrollbars still visible from the previous layout.
                    int height=rootPanel.Height;
                    int required=rootPanel.Width<820*form.DeviceDpi/96 ? 970*form.DeviceDpi/96 : minH;
                    int available=rootPanel.Width-(height<required ? SystemInformation.VerticalScrollBarWidth : 0);
                    if(available<820*form.DeviceDpi/96)required=970*form.DeviceDpi/96;
                    rootPanel.SuspendLayout();
                    rootPanel.AutoScrollMinSize=new Size(minW,required);
                    form.Size=new Size(Math.Max(minW,available),Math.Max(height,required));
                    form.Location=rootPanel.AutoScrollPosition;
                    rootPanel.ResumeLayout(true);
                    rootPanel.PerformLayout();
                    return;
                }
                int width=rootPanel.ClientSize.Width;
                form.Size=new Size(Math.Max(width,minW),Math.Max(rootPanel.ClientSize.Height,minH));
                form.Location=new Point(Math.Max(0,(width-form.Width)/2)+rootPanel.AutoScrollPosition.X,rootPanel.AutoScrollPosition.Y);
                rootPanel.AutoScrollMinSize=new Size(minW,minH);
            }
            bool scheduled=false;
            rootPanel.Resize+=(_,_)=>{
                if(name!="ChatGPT"){Layout();return;}
                if(done || scheduled || !rootPanel.IsHandleCreated)return;
                scheduled=true;
                rootPanel.BeginInvoke((Action)(()=>{scheduled=false;if(!done)Layout();}));
            };
            Layout();
            timer.Tick+=(_,_)=>Fit();timer.Start();
            _=Task.Run(async()=>{
                try{
                    using var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8);
                    while(!done){
                        string? command=await input.ReadLineAsync();
                        if(command=="fit")rootPanel.BeginInvoke((Action)Fit);
                        if(command is {Length:<=2055} && command.StartsWith("resume ",StringComparison.Ordinal)&&restore!=null){
                            rootPanel.BeginInvoke((Action)(()=>{
                                if(done||form.IsDisposed)return;
                                try{restore.Invoke(null,[form,Encoding.UTF8.GetString(Convert.FromBase64String(command[7..]))]);}
                                catch{ /* The page can still show a fresh read-only sample. */ }
                            }));
                        }
                        if(command==null||command=="close")rootPanel.BeginInvoke((Action)Quit);
                        if(command==null)return;
                    }
                }catch(Exception){}
            });
            Tell("READY");
            if(!done)Application.Run(app);
            return 0;
        }catch(Exception ex){
            var inner=ex.GetBaseException();
            Tell("FAIL "+name+" 无法载入 · "+inner.GetType().Name+" · "+inner.HResult);
            return 2;
        }
    }
}
