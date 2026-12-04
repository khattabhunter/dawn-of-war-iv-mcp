using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DawnOfWarIV.McpBridge;
using KingArt.GameCore;
using KingArt.GameLib;
using KingArt.Spatial;
using KingArt.TimeScale;
using Assets.Code.Entities;

var results=new List<object>();
var failed=0;
var timer=Stopwatch.StartNew();
var testsDirectory=FindTestsDirectory();
var scratch=Path.Combine(AppContext.BaseDirectory,"scratch",Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(scratch);
string FindTestsDirectory()
{
    for(var directory=new DirectoryInfo(AppContext.BaseDirectory);directory!=null;directory=directory.Parent)
        if(File.Exists(Path.Combine(directory.FullName,"PluginTests.csproj"))&&File.Exists(Path.Combine(directory.FullName,"node-interop.mjs")))
            return directory.FullName;
    throw new DirectoryNotFoundException("Run the plugin test build from its source checkout; node-interop.mjs was not found above the build output.");
}
async Task Test(string name,Func<Task> test)
{
    try { await test(); results.Add(new {name,passed=true}); Console.WriteLine("PASS "+name); }
    catch(Exception ex) { failed++;results.Add(new {name,passed=false,error=ex.GetType().Name+": "+ex.Message});Console.WriteLine("FAIL "+name+": "+ex.Message); }
}
void Check(bool ok,string why){if(!ok)throw new Exception(why);}
JsonElement Json(object value)=>JsonSerializer.SerializeToElement(value);
JsonElement Execute(GameAdapter a,string method,object args)=>Json(a.Execute(method,Json(args)));
void BeginOrder(GameAdapter a,JsonElement args)=>a.CreateOperation("game.order",args).TryExecute(CancellationToken.None,out _);
(Game Game,EntityService Entities,TimeScaleManager Time,GameAdapter Adapter,MainThreadQueue Queue) NewDelayedFixture()
{
    var fixtureGame=new Game();var fixtureEntities=new EntityService();var fixtureTime=new TimeScaleManager();
    fixtureEntities.Items[13]=new(13,true,true,true);
    ServiceLocator.Services[typeof(Game)]=fixtureGame;
    ServiceLocator.Services[typeof(EntityService)]=fixtureEntities;
    ServiceLocator.Services[typeof(SpatialService)]=new SpatialService();
    var fixtureAdapter=new GameAdapter(_=>{},allowControl:true);fixtureAdapter.ObserveTimeManager(fixtureTime);
    return(fixtureGame,fixtureEntities,fixtureTime,fixtureAdapter,new MainThreadQueue());
}
Task<object> QueueOrder(GameAdapter adapter,MainThreadQueue queue,object args,CancellationToken cancellation=default)
    =>queue.EnqueueOperation(()=>adapter.CreateOperation("game.order",Json(args)),cancellation);
void Reject(Action call,string code)
{
    try {call();throw new Exception("Expected rejection "+code);}
    catch(BridgeException ex){Check(ex.Code==code,$"Expected {code}, got {ex.Code}");}
}
async Task RejectTask(Task<object> task,string code)
{
    try {await task.WaitAsync(TimeSpan.FromSeconds(1));throw new Exception("Expected rejection "+code);}
    catch(BridgeException ex){Check(ex.Code==code,$"Expected {code}, got {ex.Code}");}
    catch(OperationCanceledException) when(code=="CANCELLED"){}
}

await Test("queue cancellation before drain prevents execution",async()=>
{
    var q=new MainThreadQueue();using var stop=new CancellationTokenSource();var count=0;
    var task=q.Enqueue(()=>++count,stop.Token);stop.Cancel();q.Drain();
    try{await task;}catch(Exception){}
    Check(task.IsCompleted&&count==0,"A canceled queued operation executed or never completed.");
});
await Test("queue cancellation completes without game update",async()=>
{
    var q=new MainThreadQueue();using var stop=new CancellationTokenSource();
    var task=q.Enqueue(()=>true,stop.Token);stop.Cancel();
    await Task.WhenAny(task,Task.Delay(500));Check(task.IsCompleted,"Cancellation requires a later game update to complete.");
    try{await task;}catch(Exception){}q.Drain();
});
await Test("queue bounds cap pending work at 32",async()=>
{
    var q=new MainThreadQueue();var count=0;var tasks=Enumerable.Range(0,32).Select(_=>q.Enqueue(()=>++count,CancellationToken.None)).ToArray();
    Reject(()=>q.Enqueue(()=>++count,CancellationToken.None),"BUSY");
    q.Drain();Check(count==8,"Drain must bound work per update.");
    for(var i=0;i<3;i++)q.Drain();await Task.WhenAll(tasks);Check(count==32,"Queued work missing or duplicated.");
});
await Test("queue stop faults pending work without execution",async()=>
{
    var q=new MainThreadQueue();var count=0;var task=q.Enqueue(()=>++count,CancellationToken.None);q.Stop();
    await RejectTask(task,"STOPPED");q.Drain();Check(count==0,"Stopped work executed.");
});
await Test("request reader rejects missing newline",async()=>
{
    using var s=new MemoryStream(Encoding.UTF8.GetBytes("{}"));
    try {await PipeBridge.ReadLine(s,CancellationToken.None);throw new Exception("Unterminated request accepted.");}
    catch(BridgeException ex){Check(ex.Code=="BAD_REQUEST","Wrong missing-newline error.");}
});
await Test("request reader enforces byte limit",async()=>
{
    using var s=new MemoryStream(Encoding.UTF8.GetBytes(new string('a',PipeBridge.MaximumRequestBytes+1)+"\n"));
    try {await PipeBridge.ReadLine(s,CancellationToken.None);throw new Exception("Oversized request accepted.");}
    catch(BridgeException ex){Check(ex.Code=="TOO_LARGE","Wrong oversized error.");}
});
await Test("request reader rejects a second record in same buffer",async()=>
{
    using var s=new MemoryStream(Encoding.UTF8.GetBytes("{}\n{}\n"));
    try {await PipeBridge.ReadLine(s,CancellationToken.None);throw new Exception("Multiple records accepted.");}
    catch(BridgeException ex){Check(ex.Code=="BAD_REQUEST","Wrong multiple-record error.");}
});

var pipeQueue=new MainThreadQueue();
var dispatchCount=0;var mutationCount=0;
var queued=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
Task<object> Dispatch(string method,JsonElement args,CancellationToken cancellation)
{
    Interlocked.Increment(ref dispatchCount);
    if(method=="increment")
    {
        var pending=pipeQueue.Enqueue(()=>Interlocked.Increment(ref mutationCount),cancellation);queued.TrySetResult();return pending;
    }
    if(method=="big")return Task.FromResult<object>(new {text=new string('x',PipeBridge.MaximumResponseBytes+100)});
    if(method=="payload")return Task.FromResult<object>(new {text=new string('p',args.GetProperty("size").GetInt32())});
    if(method=="fail")throw new BridgeException("FIXTURE_FAILURE","Intentional test failure.");
    return Task.FromResult<object>(new {method,args=args.Clone(),call=dispatchCount});
}
var pipeLogs=new List<string>();
using(var bridge=new PipeBridge(Dispatch,s=>{lock(pipeLogs)pipeLogs.Add(s);},scratch))
{
    bridge.Start();
    var discoveryPath=Path.Combine(scratch,"bridge.json");
    for(var n=0;n<200&&!File.Exists(discoveryPath);n++)await Task.Delay(10);
    Check(File.Exists(discoveryPath),"Isolated pipe discovery was not published.");
    using var d=JsonDocument.Parse(await File.ReadAllTextAsync(discoveryPath));
    var token=d.RootElement.GetProperty("token").GetString()!;
    var fullPipe=d.RootElement.GetProperty("pipeName").GetString()!;
    var pipeName=fullPipe[@"\\.\pipe\".Length..];
    async Task<NamedPipeClientStream> Connect()
    {
        var client=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous);
        await client.ConnectAsync(3000);return client;
    }
    async Task<JsonElement> Raw(string payload)
    {
        await using var client=await Connect();using var timeout=new CancellationTokenSource(4000);
        await client.WriteAsync(Encoding.UTF8.GetBytes(payload),timeout.Token);await client.FlushAsync(timeout.Token);
        using var reader=new StreamReader(client,new UTF8Encoding(false,true),false,1024,true);
        var line=await reader.ReadLineAsync(timeout.Token);Check(line!=null,"Bridge closed without response.");
        using var doc=JsonDocument.Parse(line!);return doc.RootElement.Clone();
    }
    string Request(string method,object? parameters=null,string? id=null,string? auth=null)=>JsonSerializer.Serialize(new{version=1,id=id??Guid.NewGuid().ToString("N"),token=auth??token,method,@params=parameters??new{}})+"\n";
    await Test("real current-user named pipe returns authenticated response",async()=>
    {
        var r=await Raw(Request("echo",new{value=9},"echo-id"));
        Check(r.GetProperty("ok").GetBoolean()&&r.GetProperty("id").GetString()=="echo-id","Wrong response correlation.");
        Check(r.GetProperty("result").GetProperty("args").GetProperty("value").GetInt32()==9,"Payload lost.");
    });
    await Test("production Node client interoperates with C# named pipe",async()=>
    {
        var psi=new ProcessStartInfo("node"){RedirectStandardOutput=true,RedirectStandardError=true,UseShellExecute=false,CreateNoWindow=true};
        psi.ArgumentList.Add(Path.Combine(testsDirectory,"node-interop.mjs"));psi.ArgumentList.Add(discoveryPath);
        using var process=Process.Start(psi)!;var stdout=process.StandardOutput.ReadToEndAsync();var stderr=process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));
        Check(process.ExitCode==0,"Node client failed: "+await stderr);Check((await stdout).Contains("PASS Node-to-C#"),"Node client did not complete.");
    });
    await Test("invalid token is rejected before dispatch with correlated id",async()=>
    {
        var before=dispatchCount;var r=await Raw(Request("echo",id:"bad-auth",auth:new string('0',64)));
        Check(!r.GetProperty("ok").GetBoolean()&&r.GetProperty("error").GetProperty("code").GetString()=="UNAUTHORIZED","Invalid token accepted.");
        Check(dispatchCount==before,"Invalid token reached dispatcher.");
        Check(r.GetProperty("id").GetString()=="bad-auth","Token rejection is not correlated; the MCP client rejects it as malformed.");
    });
    await Test("malformed JSON rejection does not stop listener",async()=>
    {
        var r=await Raw("{not json}\n");Check(r.GetProperty("error").GetProperty("code").GetString()=="BAD_JSON","Wrong malformed JSON response.");
        Check((await Raw(Request("echo"))).GetProperty("ok").GetBoolean(),"Listener failed after malformed JSON.");
    });
    await Test("malformed protocol version is a protocol error",async()=>
    {
        var r=await Raw(JsonSerializer.Serialize(new{version="1",id="bad-version",token,method="echo",@params=new{}})+"\n");
        Check(r.GetProperty("error").GetProperty("code").GetString()=="PROTOCOL_VERSION","Wrong-type version was not rejected as protocol input.");
    });
    await Test("oversized request cannot dispatch",async()=>
    {
        var before=dispatchCount;
        var r=await Raw(Request("echo",new{text=new string('x',PipeBridge.MaximumRequestBytes)}));
        Check(!r.GetProperty("ok").GetBoolean()&&dispatchCount==before,"Oversized input reached dispatcher.");
    });
    await Test("oversized result returns bounded error",async()=>
    {
        var r=await Raw(Request("big"));Check(r.GetProperty("error").GetProperty("code").GetString()=="TOO_LARGE","Oversized result was not rejected.");
    });
    await Test("identical retry returns cached result without re-execution",async()=>
    {
        var request=Request("echo",new{value=2},"replay-id");var first=await Raw(request);var before=dispatchCount;var second=await Raw(request);
        Check(dispatchCount==before&&first.GetRawText()==second.GetRawText(),"Identical retry re-executed or changed response.");
    });
    await Test("request id reuse with different args is rejected",async()=>
    {
        var before=dispatchCount;var r=await Raw(Request("echo",new{value=3},"replay-id"));
        Check(!r.GetProperty("ok").GetBoolean()&&dispatchCount==before,"ID collision silently returned unrelated cached success or re-executed.");
    });
    await Test("response cache bounds retained bytes",async()=>
    {
        for(var n=0;n<5;n++)Check((await Raw(Request("payload",new{size=2*1024*1024}))).GetProperty("ok").GetBoolean(),"Bounded large response failed.");
        var retained=(long)typeof(PipeBridge).GetField("_cachedBytes",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(bridge)!;
        Check(retained<=8*1024*1024,"Response cache exceeds 8 MiB.");
    });
    await Test("client disconnect cancels queued mutation before drain",async()=>
    {
        await using(var client=await Connect())
        {
            await client.WriteAsync(Encoding.UTF8.GetBytes(Request("increment")));await client.FlushAsync();
            await queued.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        await Task.Delay(200);pipeQueue.Drain();await Task.Delay(50);
        Check(mutationCount==0,"Mutation executed after client disconnected before game update.");
    });
    await Test("native protocol accepts a new connection after cancelled client",async()=>
    {
        var r=await Raw(Request("echo"));Check(r.GetProperty("ok").GetBoolean(),"Listener remained blocked after cancelled client.");
    });
    await Test("tokens do not appear in connection logs",()=>
    {
        lock(pipeLogs)Check(!pipeLogs.Any(s=>s.Contains(token,StringComparison.Ordinal)),"Session token leaked in log.");return Task.CompletedTask;
    });
}
await Test("dispose removes its discovery file",()=>{Check(!File.Exists(Path.Combine(scratch,"bridge.json")),"Stale discovery survived disposal.");return Task.CompletedTask;});
await Test("immediate startup disposal does not republish stale endpoint",async()=>
{
    var directories=new List<string>();
    for(var n=0;n<16;n++)
    {
        var directory=Path.Combine(scratch,"lifecycle-"+n);directories.Add(directory);
        var b=new PipeBridge((_,_,_)=>Task.FromResult<object>(true),_=>{},directory);b.Start();b.Dispose();
    }
    await Task.Delay(100);
    Check(directories.All(p=>!File.Exists(Path.Combine(p,"bridge.json"))),"Disposed bridge republished its endpoint.");
});

Game game=new();EntityService entities=new();SpatialService spatial=new();TimeScaleManager time=new();
ServiceLocator.Services[typeof(Game)]=game;ServiceLocator.Services[typeof(EntityService)]=entities;ServiceLocator.Services[typeof(SpatialService)]=spatial;
GameAdapter? adapter=null;
await Test("default adapter allows data and rejects all control",()=>
{
    var readOnly=new GameAdapter(_=>{});readOnly.ObserveTimeManager(time);var before=game.Calls.Count;
    Check(!readOnly.Methods.Contains("game.order")&&!readOnly.Methods.Contains("game.pause"),"Default adapter advertises game control.");
    Check(readOnly.OrderKinds.Length==0,"Default adapter still advertises supported order kinds.");
    Check(Execute(readOnly,"game.state",new{}).GetProperty("available").GetBoolean(),"Read-only state unavailable.");
    Reject(()=>BeginOrder(readOnly,Json(new{kind="stop",entityIds=new[]{11}})),"NOT_SUPPORTED");
    Reject(()=>readOnly.Execute("game.pause",Json(new{paused=true})),"NOT_SUPPORTED");
    Check(game.Calls.Count==before&&!time.IsPaused,"Default adapter changed the game.");return Task.CompletedTask;
});
await Test("adapter binds independently supplied fixture API shapes",()=>{adapter=new GameAdapter(_=>{},allowControl:true);adapter.ObserveTimeManager(time);return Task.CompletedTask;});
await Test("orders require an observed time manager before selection",()=>
{
    var unobserved=new GameAdapter(_=>{},allowControl:true);var before=game.Calls.Count;
    Reject(()=>BeginOrder(unobserved,Json(new{kind="stop",entityIds=new[]{11}})),"GAME_NOT_UPDATING");
    Check(game.Calls.Count==before,"Missing time manager allowed a native selection or command.");return Task.CompletedTask;
});
if(adapter!=null)
{
    var a=adapter;
    await Test("adapter reports fixture state without inventing balances",()=>
    {
        var r=Execute(a,"game.state",new{});Check(r.GetProperty("available").GetBoolean(),"Fixture battle not available.");
        Check(r.GetProperty("resources").GetProperty("Requisition").GetProperty("value").GetDouble()==123.5,"Resource read changed value.");return Task.CompletedTask;
    });
    await Test("visible entities omit hidden enemies",()=>
    {
        var r=Execute(a,"game.entities",new{owner="visible"});var ids=r.GetProperty("entities").EnumerateArray().Select(x=>x.GetProperty("id").GetInt32()).ToArray();
        Check(ids.Contains(21)&&!ids.Contains(22),"Fog filtering leaked hidden enemy or removed visible enemy.");return Task.CompletedTask;
    });
    await Test("local entities exclude enemy and allied ownership",()=>
    {
        var r=Execute(a,"game.entities",new{owner="local"});Check(r.GetProperty("entities").EnumerateArray().All(x=>x.GetProperty("isLocal").GetBoolean()),"Nonlocal entity included.");return Task.CompletedTask;
    });
    await Test("entity filters create nonnull default nullable reference proxies",()=>
    {
        Execute(a,"game.entities",new{owner="local"});Execute(a,"game.entities",new{owner="visible"});
        Check(entities.LastOwnFilter is {HasValue:false}&&entities.LastKnownFilter is {HasValue:false},"Generated nullable reference filter was null or nondefault.");
        Check(!ReferenceEquals(entities.LastOwnFilter,entities.LastKnownFilter),"Each call must construct its own default filter proxy.");return Task.CompletedTask;
    });
    await Test("multiplayer mutation is rejected before any selection",()=>
    {
        game.IsMultiplayerGame=true;var before=game.Calls.Count;
        try{Reject(()=>BeginOrder(a,Json(new{kind="stop",entityIds=new[]{11}})),"OFFLINE_MATCH_REQUIRED");Check(game.Calls.Count==before,"Multiplayer changed selection.");}
        finally{game.IsMultiplayerGame=false;}return Task.CompletedTask;
    });
    await Test("finished battle rejects commands",()=>
    {
        game.BattleView.GameFinished=true;try{Reject(()=>BeginOrder(a,Json(new{kind="stop",entityIds=new[]{11}})),"BATTLE_NOT_READY");}
        finally{game.BattleView.GameFinished=false;}return Task.CompletedTask;
    });
    await Test("stale battle generation rejects before any native call",()=>
    {
        var before=game.Calls.Count;Reject(()=>BeginOrder(a,Json(new{kind="stop",entityIds=new[]{11},expectedBattleGeneration=6})),"STALE_BATTLE");
        Check(game.Calls.Count==before,"Stale request changed game selection.");return Task.CompletedTask;
    });
    await Test("foreign or unselectable entity rejected before selection",()=>
    {
        var before=game.Calls.Count;
        foreach(var id in new[]{21,12,999})Reject(()=>BeginOrder(a,Json(new{kind="stop",entityIds=new[]{id}})),"INVALID_ENTITY");
        Check(game.Calls.Count==before,"Invalid entity changed selection.");return Task.CompletedTask;
    });
    await Test("hidden and allied attack targets rejected before selection",()=>
    {
        var before=game.Calls.Count;
        foreach(var id in new[]{22,31,11})Reject(()=>BeginOrder(a,Json(new{kind="attack",entityIds=new[]{11},targetId=id})),"INVALID_TARGET");
        Check(game.Calls.Count==before,"Invalid target changed selection.");return Task.CompletedTask;
    });
    await Test("native 2D move contract accepts x and y",async()=>
    {
        var queue=new MainThreadQueue();
        var pending=queue.EnqueueOperation(()=>a.CreateOperation("game.order",Json(new{kind="move",entityIds=new[]{11},position=new{x=10f,y=20f},expectedBattleGeneration=7})),CancellationToken.None);
        queue.Drain();Check(!pending.IsCompleted,"Order completed before queued selection applied.");
        game.AdvanceTick();queue.Drain();var r=Json(await pending.WaitAsync(TimeSpan.FromSeconds(1)));
        Check(r.GetProperty("status").GetString()=="queued"&&game.LastDestination.x==10&&game.LastDestination.y==20,"Wrong native destination.");
    });
    await Test("paused orders are rejected before selection or command mutation",()=>
    {
        var before=game.Calls.Count;var destination=game.LastDestination;
        var sequence=Execute(a,"game.state",new{}).GetProperty("eventSequence").GetInt64();
        foreach(var cause in new[]{PauseCause.UserMenu,PauseCause.PauseFeature})
        {
            time.Pause(cause);
            try
            {
                foreach(var kind in new[]{"move","attack_move","attack","stop"})
                    Reject(()=>BeginOrder(a,Json(new{kind,entityIds=new[]{11},position=new{x=30f,y=40f},targetId=21})),"GAME_PAUSED");
                Check(game.Calls.Count==before,"Paused order changed selection or dispatched a native command.");
                Check(game.LastDestination.x==destination.x&&game.LastDestination.y==destination.y,"Paused order changed destination.");
                Check(Execute(a,"game.state",new{}).GetProperty("eventSequence").GetInt64()==sequence,"Rejected paused order emitted a success event.");
                Check(time.IsPaused&&time.Causes.SetEquals(new[]{cause}),"Order changed the existing pause.");
            }
            finally{time.Resume(cause);}
        }
        return Task.CompletedTask;
    });
    await Test("unsupported order does not mutate selection",()=>
    {
        var before=game.Calls.Count;Reject(()=>BeginOrder(a,Json(new{kind="retreat",entityIds=new[]{11}})),"NOT_SUPPORTED");Check(game.Calls.Count==before,"Unsupported order modified selection.");return Task.CompletedTask;
    });
    await Test("user-owned pause cannot be resumed by bridge",()=>
    {
        time.Pause(PauseCause.UserMenu);a.ObserveTimeManager(time);
        try{Reject(()=>a.Execute("game.pause",Json(new{paused=false})),"PAUSE_NOT_OWNED");Check(time.IsPaused,"User pause was released.");}
        finally{time.Resume(PauseCause.UserMenu);}return Task.CompletedTask;
    });
    await Test("bridge refuses resume after another pause cause appears",()=>
    {
        Execute(a,"game.pause",new{paused=true});Check(time.IsPaused,"Pause failed.");time.Pause(PauseCause.UserMenu);
        Reject(()=>a.Execute("game.pause",Json(new{paused=false})),"PAUSE_CHANGED");Check(time.IsPaused&&time.Causes.SetEquals(new[]{PauseCause.UserMenu,PauseCause.PauseFeature}),"Resume changed pause causes.");
        time.Resume(PauseCause.UserMenu);Execute(a,"game.pause",new{paused=false});Check(!time.IsPaused,"Own pause did not resume after other cause cleared.");return Task.CompletedTask;
    });
    await Test("invalid event cursor type is rejected",()=>
    {
        Reject(()=>a.Execute("game.events",Json(new{afterSequence="bad"})),"BAD_REQUEST");return Task.CompletedTask;
    });
    await Test("malformed limits ownership coordinates and generation rejected",()=>
    {
        var before=game.Calls.Count;
        Reject(()=>a.Execute("game.entities",Json(new{limit="10"})),"BAD_REQUEST");
        Reject(()=>a.Execute("game.entities",Json(new{owner=7})),"BAD_REQUEST");
        Reject(()=>BeginOrder(a,Json(new{kind="move",entityIds=new[]{11},position=new{x="10",y="20"}})),"BAD_REQUEST");
        Reject(()=>BeginOrder(a,Json(new{kind="stop",entityIds=new[]{11},expectedBattleGeneration="7"})),"BAD_REQUEST");
        Check(game.Calls.Count==before,"Malformed arguments changed game state.");return Task.CompletedTask;
    });
}
await Test("first order waits for applied selection and a later simulation tick",async()=>
{
    var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="move",entityIds=new[]{11},position=new{x=10f,y=20f}});
    f.Queue.Drain();Check(!pending.IsCompleted&&f.Game.IssuedCommands.Count==0&&f.Game.SelectedEntityIds.Count==0,"First order issued against empty native selection.");
    Check(f.Game.PendingSelectionCount==3,"Initial selection sequence missing or duplicated.");
    f.Queue.Drain();f.Game.ApplySelectionActions();f.Queue.Drain();
    Check(!pending.IsCompleted&&f.Game.IssuedCommands.Count==0,"Selection equality in the same tick completed the order.");
    Check(Execute(f.Adapter,"game.state",new{}).GetProperty("eventSequence").GetInt64()==0,"Pending selection emitted success.");
    f.Game.AdvanceTick();f.Queue.Drain();var receipt=Json(await pending.WaitAsync(TimeSpan.FromSeconds(1)));
    Check(receipt.GetProperty("issuedAtTick").GetInt32()==101,"Receipt used the selection tick instead of command tick.");
    Check(f.Game.IssuedCommands.Count==1&&f.Game.IssuedCommands[0].EntityIds.SequenceEqual(new[]{11}),"Command captured wrong native selection.");
    Check(f.Game.LastDestination.x==10&&f.Game.LastDestination.y==20,"First valid move did not reach the fixture native command.");
    f.Queue.Drain();Check(f.Game.IssuedCommands.Count==1,"Completed order executed twice.");
});
await Test("later tick still requires exact selected set without reselection",async()=>
{
    var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11,13}});
    f.Queue.Drain();f.Game.AdvanceTick();var selections=f.Game.Calls.Count;
    f.Game.SelectedEntityIds.Remove(13);f.Queue.Drain();
    Check(!pending.IsCompleted&&f.Game.IssuedCommands.Count==0,"Partial selection was accepted.");
    f.Game.SelectedEntityIds.AddRange(new[]{13,21});f.Queue.Drain();
    Check(!pending.IsCompleted&&f.Game.IssuedCommands.Count==0,"Extra selected unit was accepted.");
    f.Game.SelectedEntityIds.Clear();f.Game.SelectedEntityIds.Add(21);f.Queue.Drain();
    Check(!pending.IsCompleted&&f.Game.Calls.Count==selections&&f.Game.PendingSelectionCount==0,"User selection was silently rewritten or used for the pending order.");
    f.Game.SelectedEntityIds.Clear();f.Game.SelectedEntityIds.AddRange(new[]{13,11});f.Queue.Drain();await pending.WaitAsync(TimeSpan.FromSeconds(1));
    Check(f.Game.IssuedCommands.Single().EntityIds.Order().SequenceEqual(new[]{11,13}),"Equivalent set in another order was mishandled.");
});
await Test("concurrent deferred orders cannot capture each other's selection",async()=>
{
    var f=NewDelayedFixture();var first=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});
    var second=QueueOrder(f.Adapter,f.Queue,new{kind="attack",entityIds=new[]{13},targetId=21});
    f.Queue.Drain();Check(f.Game.PendingSelectionCount==3&&!first.IsCompleted&&!second.IsCompleted,"Second order started before the first selection completed.");
    f.Game.AdvanceTick();f.Queue.Drain();await first.WaitAsync(TimeSpan.FromSeconds(1));
    Check(!second.IsCompleted&&f.Game.IssuedCommands.Single().EntityIds.SequenceEqual(new[]{11}),"First order used second selection.");
    f.Game.AdvanceTick();f.Queue.Drain();await second.WaitAsync(TimeSpan.FromSeconds(1));
    Check(f.Game.IssuedCommands.Count==2&&f.Game.IssuedCommands[1].EntityIds.SequenceEqual(new[]{13}),"Second order captured wrong selection.");
});
await Test("cancellation after selection never issues a delayed native order",async()=>
{
    foreach(var applyBeforeCancel in new[]{false,true})
    {
        var f=NewDelayedFixture();using var cancellation=new CancellationTokenSource();
        var pending=QueueOrder(f.Adapter,f.Queue,new{kind="move",entityIds=new[]{11},position=new{x=10f,y=20f}},cancellation.Token);
        f.Queue.Drain();if(applyBeforeCancel)f.Game.AdvanceTick();cancellation.Cancel();
        await RejectTask(pending,"CANCELLED");f.Queue.Drain();f.Game.AdvanceTick();f.Queue.Drain();
        Check(f.Game.IssuedCommands.Count==0,"Canceled order ran after selection applied.");
        Check(Execute(f.Adapter,"game.state",new{}).GetProperty("eventSequence").GetInt64()==0,"Canceled order emitted success.");
        var next=f.Queue.Enqueue(()=>true,CancellationToken.None);f.Queue.Drain();await next.WaitAsync(TimeSpan.FromSeconds(1));
    }
});
await Test("stop cancels a deferred operation after its selection phase",async()=>
{
    var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});
    f.Queue.Drain();f.Queue.Stop();await RejectTask(pending,"STOPPED");f.Game.AdvanceTick();f.Queue.Drain();
    Check(f.Game.IssuedCommands.Count==0,"Stopped bridge issued a deferred order.");
});
await Test("session and local-player changes invalidate deferred orders without caller guards",async()=>
{
    foreach(var change in new Action<Game>[] {g=>g.BattleGeneration++,g=>g.CurrentGameID="replacement-session",g=>g.LocalPlayerId=2,g=>g.LocalPlayerBattleSlotId=2})
    {
        var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});
        f.Queue.Drain();change(f.Game);f.Game.AdvanceTick();f.Queue.Drain();await RejectTask(pending,"STALE_BATTLE");
        Check(f.Game.IssuedCommands.Count==0,"Deferred command crossed a session/player boundary.");
    }
});
await Test("pause between phases prevents the delayed native command",async()=>
{
    var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});
    f.Queue.Drain();f.Game.AdvanceTick();f.Time.Pause(PauseCause.UserMenu);f.Queue.Drain();await RejectTask(pending,"GAME_PAUSED");
    f.Time.Resume(PauseCause.UserMenu);f.Game.AdvanceTick();f.Queue.Drain();
    Check(f.Game.IssuedCommands.Count==0,"A previously rejected order executed after resuming.");
});
await Test("offline and battle-ready gates are rechecked after selection",async()=>
{
    foreach(var ended in new[]{false,true})
    {
        var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});
        f.Queue.Drain();f.Game.AdvanceTick();if(ended)f.Game.BattleView.GameFinished=true;else f.Game.IsMultiplayerGame=true;
        f.Queue.Drain();await RejectTask(pending,ended?"BATTLE_NOT_READY":"OFFLINE_MATCH_REQUIRED");
        Check(f.Game.IssuedCommands.Count==0,"Deferred order bypassed battle gates.");
    }
});
await Test("ownership and target visibility are rechecked before delayed command",async()=>
{
    foreach(var loseTarget in new[]{false,true})
    {
        var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="attack",entityIds=new[]{11},targetId=21});
        f.Queue.Drain();f.Game.AdvanceTick();
        if(loseTarget)f.Entities.Items[21]=f.Entities.Items[21] with{Visible=false};else f.Entities.Items[11]=f.Entities.Items[11] with{Local=false};
        f.Queue.Drain();await RejectTask(pending,loseTarget?"INVALID_TARGET":"INVALID_ENTITY");
        Check(f.Game.IssuedCommands.Count==0,"Deferred command used stale entity validation.");
    }
});
await Test("native failure after selection emits no successful acknowledgement or event",async()=>
{
    var f=NewDelayedFixture();f.Game.ThrowOnMove=true;
    var pending=QueueOrder(f.Adapter,f.Queue,new{kind="move",entityIds=new[]{11},position=new{x=10f,y=20f}});
    f.Queue.Drain();f.Game.AdvanceTick();f.Queue.Drain();await RejectTask(pending,"GAME_API_ERROR");
    Check(Execute(f.Adapter,"game.state",new{}).GetProperty("eventSequence").GetInt64()==0,"Failed native command emitted success event.");
});
await Test("pending head remains counted against bounded queue capacity",async()=>
{
    var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});f.Queue.Drain();
    var trailing=Enumerable.Range(0,31).Select(_=>f.Queue.Enqueue(()=>true,CancellationToken.None)).ToArray();
    Reject(()=>f.Queue.Enqueue(()=>true,CancellationToken.None),"BUSY");f.Queue.Stop();
    await RejectTask(pending,"STOPPED");foreach(var task in trailing)await RejectTask(task,"STOPPED");
});
await Test("unapplied selection times out without reselecting or issuing orders",async()=>
{
    var f=NewDelayedFixture();var pending=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});
    f.Queue.Drain();var selections=f.Game.Calls.Count;f.Game.AdvanceTick(applySelection:false);
    await Task.Delay(TimeSpan.FromSeconds(3.1));f.Queue.Drain();await RejectTask(pending,"SELECTION_NOT_APPLIED");
    f.Game.AdvanceTick();f.Queue.Drain();
    Check(f.Game.Calls.Count==selections&&f.Game.IssuedCommands.Count==0,"Timed-out selection was retried or dispatched later.");
});
await Test("expired queued and deferred work never executes on a delayed game update",async()=>
{
    var q=new MainThreadQueue();var executed=0;var task=q.Enqueue(()=>++executed,CancellationToken.None);
    var f=NewDelayedFixture();var deferred=QueueOrder(f.Adapter,f.Queue,new{kind="stop",entityIds=new[]{11}});f.Queue.Drain();
    await Task.Delay(TimeSpan.FromSeconds(12.1));q.Drain();await RejectTask(task,"EXPIRED");Check(executed==0,"Expired work executed.");
    f.Game.AdvanceTick();f.Queue.Drain();await RejectTask(deferred,"EXPIRED");Check(f.Game.IssuedCommands.Count==0,"Expired deferred order executed.");
});
await ObservationTests.Run(Test);
await ActionTests.Run(Test);
var report=new {scope="Plugin transport and adapter fixture tests; not live IL2CPP game proof",passed=results.Count-failed,failed,total=results.Count,elapsedSeconds=timer.Elapsed.TotalSeconds,tests=results};
var reportPath=Path.Combine(testsDirectory,"plugin-test-results.json");
await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"RESULT {results.Count-failed}/{results.Count} passed; report={reportPath}");
return failed==0?0:1;
