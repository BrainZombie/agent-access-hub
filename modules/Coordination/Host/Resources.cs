using System.Security.Cryptography;
using AIHub.Coordination;
using StrataOps.Core;

namespace AIHub.Coordination;

internal sealed partial class Pair
{
    readonly Dictionary<string,PlanBudget> budgets=new();
    readonly Dictionary<string,string> fingerprints=new();
    readonly object meter=new();
    string bus="";
    readonly Dictionary<string,(long Length,DateTime Modified)> assets=new(StringComparer.OrdinalIgnoreCase);
    static (long,DateTime) Stamp(string name) {
        var f=new FileInfo(name);
        return f.Exists ? (f.Length,f.LastWriteTimeUtc) : (-1,Directory.GetLastWriteTimeUtc(name));
    }
    void CheckAssets() {
        foreach(var (name,stamp) in assets)
            Require((File.Exists(name)||Directory.Exists(name))&&Stamp(name)==stamp,"模型、引擎或分词器已变更，请重新确认。");
    }
    static string Digest(string file)
    {
        using var input=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(input));
    }
    static void Require(bool valid,string message)
    {
        if(!valid)throw new InvalidOperationException(message);
    }
    static bool Enough(PlanBudget b, ResourceSample r) =>
        r.Devices.Length==1 && r.RamGiB>=b.RamGiB.Value && r.CommitGiB>=b.CommitGiB.Value &&
        r.FreeMiB[0]>=b.VramMiB.Value;
    static void ValidatePlan(PlanReport plan)
    {
        Require(plan.Decision=="ready" && plan.Strata.Length==0 && plan.Comfy.Length==0 &&
            plan.Resources.Devices.Length==1 && plan.Budget.RamGiB.Value>0 && plan.Budget.VramMiB.Value>0 &&
            plan.Budget.CommitGiB.Value>0 && Enough(plan.Budget,plan.Resources),plan.Summary);
    }
    void Start()
    {
        Require(ServiceLocations.Load(),"无法读取本机路径。");
        var paths=OpsPaths.Default;
        var store=new ProfileStore(paths);
        var entry=store.FindEntry(store.LoadRegistry(),profile)??throw new InvalidOperationException("找不到档位。");
        var cfg=store.Resolve(entry);
        Require(cfg.Ready && cfg.Config!=null,"目标模型尚未就绪。");
        var baseDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AgentAccessHub","coordination");
        Directory.CreateDirectory(baseDir);
        receiptPath=Path.Combine(baseDir,"last.json");
        string root=Path.Combine(paths.ComfyHome,"ComfyUI");
        string py=Path.Combine(paths.ComfyHome,"python_embeded","python.exe");
        string runtime=Path.Combine(Program.Root,"runtime");
        var config=cfg.Config!;
        foreach(var file in new[]{paths.ProfilesConfigPath,entry.ProfileFile,Path.Combine(root,"main.py"),
            Path.Combine(root,"comfy","model_management.py"),
            Path.Combine(Path.GetDirectoryName(config.Exe)!,"BUILD.json"),Path.Combine(cfg.ControlDir,"VERSION"),
            Path.Combine(root,"server.py"),Path.Combine(root,"execution.py"),Path.Combine(cfg.ControlDir,"serve","server.py"),
            Path.Combine(Program.Root,"BerthSafe.exe"),Path.Combine(runtime,"hub_comfy.py"),Path.Combine(runtime,"hub_strata.py"),
            Path.Combine(runtime,"hub_worker.py")})
        {
            Require(File.Exists(file),"缺少协作组件或服务文件。请检查安装和兼容性。");
            fingerprints[file]=Digest(file);
        }
        Require(File.Exists(py)&&File.Exists(cfg.ControlPythonPath),"专用实例需要已配置的 Python 环境。");
        assets[config.Exe]=Stamp(config.Exe);
        for(int i=0;i+1<config.Args.Count;i++)
            if(config.Args[i] is "--native" or "--pack" or "--ple-gguf" or "--expert-profile" or "--draft-model" or "--embd-gguf" or "--mtp-draft-vocab")
                assets[config.Args[i+1]]=Stamp(config.Args[i+1]);
        foreach(string name in new[]{"tokenizer.json","token_type.json","vocab.json","merges.txt","chat_template.jinja"}){
            var file=Path.Combine(config.Tokenizer!,name);
            assets[file]=Stamp(file);
        }
        CheckAssets();
        var left=ResourcePlanner.Observe("strata",profile,vramMiB:strataMinimum);
        ValidatePlan(left);
        var right=ResourcePlanner.Observe("comfy",vramMiB:vram);
        ValidatePlan(right);
        budgets.Add("strata",left.Budget);budgets.Add("comfy",right.Budget);
        bus=left.Resources.Devices.Single().Bus;
        Require(right.Resources.Devices.Single().Bus==bus&&bus.Length>0,"GPU 映射不稳定。");
        string folder=Path.Combine(baseDir,"instances",generation);
        Require(!Directory.Exists(folder),"专用实例目录已存在，未复用。");
        string StrataDir=Directory.CreateDirectory(Path.Combine(folder,"strata")).FullName;
        string ComfyDir=Directory.CreateDirectory(Path.Combine(folder,"comfy")).FullName;
        Note("starting","正在验证 Strata 专用端口和模型参数。");
        int a=VacantPort();
        strata=new("strata",a,cfg.ControlPythonPath,StrataDir,cfg.ModelName,
            new{kind="strata",control=cfg.ControlDir,profile=entry.ProfileFile,work=StrataDir,
                exe=cfg.Config!.Exe,model=cfg.ModelName,port=a},Permit);
        CheckBoot(strata);
        Note("starting","正在初始化 ComfyUI 独立队列，禁用自定义节点。");
        int b=VacantPort();
        comfy=new("comfy",b,py,ComfyDir,"ComfyUI",new{kind="comfy",root,port=b,work=ComfyDir},Permit);
        CheckBoot(comfy);
        ReadBoth();
    }
    static void CheckBoot(Worker w)
    {
        Require(w.Command("boot",150) is {Loaded:false,Sealed:true,Busy:0},"启动后没有获得空闲且封闭的入口。");
    }

    void CheckPair()
    {
        strata!.Verify();comfy!.Verify();
        var paths=OpsPaths.Default;
        if(ExternalReservation.Inspect(paths) is { } reservation)
            throw new InvalidOperationException(reservation.Reason);
        foreach(var (file,hash) in fingerprints) Require(Digest(file)==hash,"配置或适配器已改变，必须重新确认。");
        var sys=Win32SystemOps.Instance;
        Require(!LaunchGuard.AdditionalService(sys,strata.Pid,comfy.Pid),"发现额外服务进程，停止自动交接。");
        var live=new ComfyController(paths).GetStatus(force:true);
        Require(!live.Instances.Any(p=>p.Pid!=comfy.Pid) &&
            sys.GetPortOwnerPid(ComfyController.DefaultPort)==0 &&
            sys.GetPortOwnerPid(PortRules.Default)==0,"发现额外实例或外部端口占用。");
    }
    ResourceSample Sample()
    {
        var sample=ResourcePlanner.Measure();
        Require(sample.Devices.Length==1 && sample.Devices[0].Bus==bus &&
            sample.RamGiB>0&&sample.CommitGiB>0 && sample.TotalMiB[0]>0,"资源或设备映射无法确认。");
        return sample;
    }

    // Check every graph. Credit only the dedicated worker's reusable CUDA
    // allocator reservation, never somebody else's GPU use or a prior POST.
    bool Permit(string kind,int reservedMiB)
    {
        lock(meter)
        {
            bool Open(){lock(sync)return ready&&running&&owner==kind&&pending=="";}
            if(!Open())return false;
            CheckPair();
            var r=Sample();
            if(r.FreeMiB[0]<=0||r.RamGiB<1||r.CommitGiB<1)return false;
            if(kind=="comfy"){
                var b=budgets[kind];
                if(reservedMiB<0 || reservedMiB>r.TotalMiB[0] || r.RamGiB<b.RamGiB.Value ||
                    r.CommitGiB<b.CommitGiB.Value || r.FreeMiB[0]+reservedMiB<b.VramMiB.Value)return false;
            }
            return Open();
        }
    }
}
