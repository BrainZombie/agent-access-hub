using System.Diagnostics;
using System.Text.Json;
using System.Text;

if(Path.GetFileNameWithoutExtension(Environment.ProcessPath!).StartsWith("HubProbe.")){
    string name=Path.GetFileNameWithoutExtension(Environment.ProcessPath!)["HubProbe.".Length..];
    string mode=File.ReadAllText(name+".case");
    string src=JsonSerializer.Serialize(new {schema=1,module=name,state="ok",title="就绪",primary="test",secondary="sample",details=new[]{"fixture"}});
    switch(mode) {
        case "hang":await Task.Delay(60000);break;
        case "invalid":Console.WriteLine("}");break;
        case "overflow":Console.WriteLine(new string('x',75000));break;
        case "crash":Environment.Exit(73);break;
        case "version":Console.WriteLine(src.Replace("\"schema\":1","\"schema\":2"));break;
        case "wrong":Console.WriteLine(src.Replace(name,"Misdirected"));break;
        case "stderr":Console.Error.WriteLine(new string('x',90000));Console.WriteLine(src);break;
        case "query":while(Console.ReadLine()=="sample")Console.WriteLine(src);break;
        default:Console.WriteLine(src);break;
    }
    return;
}
var baseDir=AppContext.BaseDirectory;
int total=0;
void Check(bool ok,string label){
    if(!ok)throw new Exception(label+" failed");
    Console.WriteLine("PASS "+label);
    total++;
}
void Case(string id,string mode){
    File.WriteAllText(Path.Combine(baseDir,id+".case"),mode,new UTF8Encoding(false));
    File.Copy(Environment.ProcessPath!, Path.Combine(baseDir,"HubProbe."+id+".exe"),true);
}
JsonElement J(object value)=>JsonSerializer.SerializeToElement(value);
foreach(var id in new[]{"Omp","Comfy","Strata","ChatGPT","Permissions","Pi","Dsh","Cua","Shell","Claude"}){
    int slot=PageCatalog.IndexFor(Definition.All.Single(d=>d.Id==id));
    string? expected=id switch{"Pi"=>null,"Cua"=>"ChatGPT","Dsh" or "Shell" or "Claude"=>"Permissions",_=>id};
    Check((slot<0?null:PageCatalog.All[slot].Id)==expected,$"route {id}");
}
Check(PageCatalog.All.Select(p=>p.Id).Distinct().Count()==PageCatalog.All.Length,"unique workspace ids");
var evidence=new Readiness(Signal.Yes("entry"),Signal.No("no settings"),Readiness.NoLogin,Readiness.NotTested);
var bare=new Result(1,"Claude","ok","CLI","entry","",[]);
Result Roundtrip(Readiness? facts)=>Result.Parse("Claude",JsonSerializer.Serialize(bare with {readiness=facts}));
Check(Roundtrip(null).readiness==null && Roundtrip(evidence).readiness==evidence,"optional evidence");
Check(Result.Parse("Claude",JsonSerializer.Serialize(bare).Replace("\"readiness\":null","\"readiness\":[1]")).readiness==null,
    "future readiness type leaves basic reading usable");
Check(Roundtrip(evidence with {authentication=new("future","x")}).readiness==null &&
    Roundtrip(evidence with {availability=Signal.Yes("broken\ntext")}).primary=="entry","unknown evidence does not break legacy data");
var explicitNo=LoginEvidence.Parse("Claude",1,"{\"loggedIn\":false}","").Merge(evidence,"Claude",DateTime.Now);
Check(explicitNo.authentication.state=="no" && explicitNo.availability.state=="partial","signed out still has working local CLI");
Check(LoginEvidence.Parse("Claude",0,"{\"loggedIn\":true,\"email\":\"NONPUBLIC_SENTINEL\"}","")==LoginStatus.SignedIn &&
    LoginEvidence.Parse("Claude",0,"{\"loggedIn\":false}","")==LoginStatus.Unrecognized &&
    LoginEvidence.Parse("Claude",0,"{\"loggedIn\":true,\"authMethod\":\"future\"}","")==LoginStatus.Unrecognized &&
    LoginEvidence.Parse("Claude",1,"{\"loggedIn\":\"false\"}","")==LoginStatus.Unrecognized,"strict boolean and matching exit");
Check(LoginEvidence.Parse("ChatGPT",0,"","Logged in using ChatGPT\r\n")==LoginStatus.SignedIn &&
    LoginEvidence.Parse("ChatGPT",1,"","Not logged in")==LoginStatus.SignedOut &&
    LoginEvidence.Parse("ChatGPT",1,"","other error")==LoginStatus.Unrecognized,"Codex login status allowlist");
var key=LoginEvidence.Parse("ChatGPT",0,"","Logged in using an API key - NONPUBLIC_SENTINEL").Merge(evidence,"ChatGPT",DateTime.Now);
Check(key.authentication.state=="partial" && !JsonSerializer.Serialize(key).Contains("NONPUBLIC_SENTINEL") &&
    LoginEvidence.Parse("Claude",0,"{\"loggedIn\":true,\"authMethod\":\"api_key\"}","")==LoginStatus.ApiKey,"API key is not a verified login");
Check(new[]{LoginStatus.Unavailable,LoginStatus.Custom,LoginStatus.Missing,LoginStatus.Untrusted,LoginStatus.Unrecognized}
    .All(mode=>mode.Merge(evidence,"Claude",DateTime.Now).authentication.state=="unknown"),"unknown status never becomes signed out");
var session=J(new {orcaSessionId="parent",agent="pi"});
var live=J(new {taskId="task_A",dispatchId="ctx_B",state="ready",outcome="in_progress",liveness="live",terminalState="active"});
var closed=J(new {taskId="task_A",dispatchId="ctx_B",state="succeeded",liveness="exited",terminalState="released"});
var dispatch=J(new {dispatch=new {id="ctx_B",task_id="task_A",status="completed",creator_orca_session_id="parent"}});
JsonElement Sample(string id,string source)=>J(new {dispatch=new {id,taskId="task_A",status="completed"},
    worker=new {dispatchId=id,startOptions=new {agent="codex",runtime=new {source,model="fixture-model",effort="high"}}}});
var route=OrcaLink.Describe([session],closed,dispatch,Sample("ctx_B","admitted"));
Check(OrcaLink.Active(live) && OrcaLink.State(live)=="执行中","ready with live evidence");
Check(OrcaLink.State(J(new {state="ready"}))=="已就绪","ready alone");
Check(!OrcaLink.Active(closed) && OrcaLink.Release(closed)=="已释放","release");
Check(route[0].Contains("Pi → Orca → Codex") && route[1].Contains("fixture-model"),"verified route");
Check(!String.Join("",route).Contains("ctx_B"),"no raw dispatch ID");
Check(OrcaLink.Describe([session],closed,dispatch,Sample("ctx_C","admitted")).Length==1,"different dispatch rejected");
Check(!OrcaLink.Describe([session],closed,dispatch,Sample("ctx_B","configured"))[1].Contains("fixture-model"),"no model inference");
Check(OrcaLink.Keys(J(new {taskId="task_x",dispatchId="ctx_wrong --help"}))==null,"untrusted id rejected");
Definition Obj(string id,bool stream=false)=>new(id,id,3,2,"","",stream);
var allSlots=Definition.All.Select(d=>new Slot(d,baseDir)).ToArray();
var guiPlan=ProbeBatch.Plan(allSlots).ToArray();
Check(guiPlan.Length==12 && guiPlan.Select(s=>s.Item).Distinct().Count()==12,"all independent modules scheduled once");
Check(guiPlan.Where(s=>s.Item.Definition.Stream).All(s=>s.Delay==0)&&
      guiPlan.Single(s=>s.Item.Definition.Id=="Comfy").Item.Definition.Interval==3,"no delay on streams");
var delays=guiPlan.Where(s=>!s.Item.Definition.Stream).Select(s=>s.Delay).ToArray();
Check(delays[0]==0 && delays.Zip(delays.Skip(1)).All(pair=>pair.First<pair.Second) &&
    delays[^1]<2000 && ProbeBatch.Plan([allSlots.Last()]).Single().Delay==0,"stagger cold starts only");
var once=Definition.All.Select(d=>new Slot(d with {Stream=false},baseDir)).ToArray();
var cold=ProbeBatch.Plan(once).ToArray();
Check(cold[0].Item.Definition.Id=="ChatGPT"&&cold[^1].Delay<2000&&
      cold.Select(s=>s.Delay).Distinct().Count()==once.Length,"full report spaces all cold starts without serial waits");
foreach(var s in once)s.Dispose();
foreach(var s in allSlots)s.Dispose();
Case("Broken","hang");Case("Healthy","ok");
using var slow=new Slot(Obj("Broken"),baseDir);
using var good=new Slot(Obj("Healthy"),baseDir);
using var missing=new Slot(Obj("Absent"),baseDir);
var start=Stopwatch.StartNew();
var a=ProbeBatch.Query([slow,good,missing],false);
while((good.Checked==null||missing.Checked==null)&&!a.IsCompleted&&start.ElapsedMilliseconds<1900)await Task.Delay(15);
Check(good.Error==null&&good.Last?.title=="就绪" && !a.IsCompleted,"another probe returns while one is hanging");
Check(missing.Error!=null && missing.Last==null,"missing binary");
await a;
Check(slow.Error?.StartsWith("超时")==true && start.ElapsedMilliseconds<5000,"timeout bounds the hung child");
Check(slow.Due-Environment.TickCount64>4000,"backoff is per module");
foreach(var mode in new[]{"invalid","version","wrong","overflow","crash"}){
    File.WriteAllText(Path.Combine(baseDir,"Broken.case"),mode);
    await slow.Update();Check(!string.IsNullOrEmpty(slow.Error) && !slow.Running,mode);
    if(mode is "version" or "wrong" or "invalid")Check(slow.Incompatible && slow.Due-Environment.TickCount64>295000,"degrade "+mode);
    if(mode=="crash")Check(!slow.Incompatible,"crash is not protocol drift");
}
File.WriteAllText(Path.Combine(baseDir,"Broken.case"),"stderr");
await slow.Update();Check(slow.Error==null&&slow.Last!=null,"recovery and stderr drain");
File.WriteAllText(Path.Combine(baseDir,"Broken.case"),"invalid");
await slow.Update();Check(slow.Error!=null && slow.Last?.title=="就绪" && JsonSerializer.Serialize(slow.Export()).Contains("\"stale\":true"),"last success explicitly stale");
Check(good.Error==null&&good.History.Count==1,"unrelated slot state unchanged");
good.SetPaused(true);
Check(good.Paused && good.Last!=null,"pause retains last evidence");
good.SetPaused(false);
Check(!good.Paused && good.Due==0,"resume schedules immediate check");
Case("Query","query");
using(var stream=new Slot(Obj("Query",true),baseDir)){
    await stream.Update();await stream.Update();
    Check(stream.Last?.title=="就绪"&&stream.Error==null&&stream.History.Count==1,"persistent sample pipe deduplicates history");
}
await Task.Delay(300);
Check(!Process.GetProcessesByName("HubProbe.Query").Any(p=>p.MainModule?.FileName==Path.Combine(baseDir,"HubProbe.Query.exe")),"stream exits when released");
Console.WriteLine($"{total} tests passed");
