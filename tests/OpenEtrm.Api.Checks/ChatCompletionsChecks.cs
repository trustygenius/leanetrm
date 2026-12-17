using System.Collections.Immutable;
using System.Net;
using System.Text;
using System.Text.Json;
using OpenEtrm.Api;

// Conformance of the chat-completions adapter for DeepSeek and a local server against hand-written synthetic
// recordings, and of the local endpoint rules. No check opens a connection to anything but a refused address, which the
// rules stop before connecting.
static class ChatCompletionsChecks
{
    const string Key="synthetic-chat-key-7Q4x",Model="synthetic-chat-model";
    static readonly Uri LocalBase=new("http://10.20.30.40:8095/v1");
    static readonly ModelTransportLimits Limits=new(TimeSpan.FromSeconds(2),100000);
    static JsonElement Json(string text)=>JsonDocument.Parse(text).RootElement.Clone();
    static readonly ModelTool Tool=new("read_synthetic","Read a synthetic record",Json("""{"type":"object","properties":{"id":{"type":"string"}},"additionalProperties":false}"""));
    static ModelRequest Request(string vendor,ImmutableArray<ModelMessage> messages=default,string effort="high")=>
        new(new(vendor,Model,[],vendor=="local"?LocalBase:null),"Synthetic instruction",
            messages.IsDefault?[new ModelUserText("Synthetic question")]:messages,[Tool],new(512,effort,false));
    static void Check(bool ok,string why){if(!ok)throw new Exception(why);}

    static string Chunk(object delta,string? finish=null,object? usage=null,string model=Model,bool choices=true)=>
        "data: "+JsonSerializer.Serialize(new Dictionary<string,object?>
        {
            ["id"]="chatcmpl-synthetic",["object"]="chat.completion.chunk",["created"]=1,["model"]=model,
            ["choices"]=choices?new[]{new Dictionary<string,object?>{["index"]=0,["delta"]=delta,["finish_reason"]=finish}}:Array.Empty<object>(),
            ["usage"]=usage
        })+"\n\n";
    const string Done="data: [DONE]\n\n";
    static object Usage(string vendor)=>vendor=="deepseek"
        ?Json("""{"prompt_tokens":100,"completion_tokens":10,"total_tokens":110,"prompt_cache_hit_tokens":20,"prompt_cache_miss_tokens":80,"prompt_tokens_details":{"cached_tokens":20},"completion_tokens_details":{"reasoning_tokens":3}}""")
        :Json("""{"prompt_tokens":100,"completion_tokens":10,"total_tokens":110,"prompt_tokens_details":{"cached_tokens":20}}""");
    // DeepSeek reports usage on the last content chunk; llama.cpp in a chunk of its own without choices.
    static string Text(string vendor,string model=Model)=>
        Chunk(new{role="assistant",content=(string?)null},model:model)+Chunk(new{reasoning_content="SYNTHETIC-REASONING"},model:model)
        +Chunk(new{content="Rea"},model:model)+Chunk(new{content="dy"},model:model)
        +(vendor=="deepseek"?Chunk(new{content=""},"stop",Usage(vendor),model):Chunk(new{},"stop",model:model)+Chunk(new{},usage:Usage(vendor),model:model,choices:false))+Done;
    static string Tools(string vendor,string finish="tool_calls",string name="read_synthetic",string rest="\"a\"}")=>
        Chunk(new{role="assistant",content=(string?)null})+Chunk(new{reasoning_content="SYNTHETIC-REASONING"})
        +Chunk(new{tool_calls=new[]{new{index=0,id="call-1",type="function",function=new{name,arguments="{\"id\":"}}}})
        +Chunk(new{tool_calls=new[]{new{index=0,function=new{arguments=rest}}}})
        +Chunk(new{},finish)+Chunk(new{},usage:Usage(vendor),choices:false)+Done;

    static async Task<List<ModelEvent>> Run(Fake fake,ModelRequest request,ModelTransportLimits? limits=null,CancellationToken ct=default)
    {
        List<ModelEvent> events=[];
        await foreach(var e in new ModelAdapters(fake,limits??Limits,fake).Stream(request,Key,ct))events.Add(e);
        Check(events.Count>0&&events.SkipLast(1).All(e=>e is ModelTextDelta)&&events[^1] is ModelCompleted or ModelFailed,"exactly one ending");
        Check(!string.Join('\n',events.Select(e=>e is ModelCompleted c?$"{c.Stop} {string.Join(',',c.ToolRequests)} {c.Usage} {c.Served}":e.ToString())).Contains("SYNTHETIC-",StringComparison.Ordinal),"reasoning and error bodies stay private");
        return events;
    }

    public static async Task Run()
    {
        foreach(var vendor in new[]{"deepseek","local"})
        {
            var fake=new Fake(vendor,Text(vendor));
            var events=await Run(fake,Request(vendor));
            Check(string.Concat(events.OfType<ModelTextDelta>().Select(e=>e.Text))=="Ready","text streamed without reasoning");
            Check(events[^1] is ModelCompleted{Stop:ModelStop.EndTurn,Usage.Status:UsageStatus.Recognized,Reply:null,Served:Model},vendor+" recognized completion");
            var usage=((ModelCompleted)events[^1]).Usage;
            Check(usage.Mapping==(vendor=="deepseek"?"deepseek_chat_v1":"local_chat_v1")&&usage.UncachedInput.Count==80&&usage.CacheRead.Count==20
                &&usage.CacheWrite.Source==TokenSource.NotBilled&&usage.Output.Count==10&&usage.Reasoning.Count==(vendor=="deepseek"?3:null),vendor+" disjoint cache-hit usage");
            var body=Json(fake.Bodies[0]);
            Check(body.GetProperty("stream").GetBoolean()&&body.GetProperty("stream_options").GetProperty("include_usage").GetBoolean()
                &&body.GetProperty("max_tokens").GetInt32()==512&&body.GetProperty("messages")[0].GetProperty("role").GetString()=="system"
                &&body.GetProperty("tool_choice").GetString()=="auto"&&body.GetProperty("tools")[0].GetProperty("function").GetProperty("name").GetString()=="read_synthetic",vendor+" explicit request");
            Check(vendor=="deepseek"?body.GetProperty("thinking").GetProperty("type").GetString()=="enabled"&&body.GetProperty("reasoning_effort").GetString()=="high"&&!body.TryGetProperty("parallel_tool_calls",out _)
                :body.GetProperty("reasoning_effort").GetString()=="high"&&body.GetProperty("parallel_tool_calls").GetBoolean(),vendor+" reasoning parameters");
            var off=new Fake(vendor,Text(vendor));
            await Run(off,Request(vendor,effort:"none") with{System=""});
            var plain=Json(off.Bodies[0]);
            Check(plain.GetProperty("messages")[0].GetProperty("role").GetString()=="user"
                &&(vendor=="deepseek"?plain.GetProperty("thinking").GetProperty("type").GetString()=="disabled"&&!plain.TryGetProperty("reasoning_effort",out _):plain.GetProperty("reasoning_effort").GetString()=="none"),vendor+" none disables thinking; no instruction substituted");

            var loop=new Fake(vendor,Tools(vendor),Text(vendor));
            var toolEnd=(ModelCompleted)(await Run(loop,Request(vendor)))[^1];
            Check(toolEnd is {Stop:ModelStop.ToolUse,Reply:not null,Usage.Status:UsageStatus.Recognized}&&toolEnd.ToolRequests.Length==1,"tool stop has replay and request");
            var tool=toolEnd.ToolRequests[0];
            Check(tool.Id=="call-1"&&tool.Name=="read_synthetic"&&tool.Input.GetRawText()=="{\"id\":\"a\"}","assembled tool JSON");
            await Run(loop,Request(vendor,[new ModelUserText("Synthetic question"),toolEnd.Reply!,new ModelToolResults([new(tool.Id,"Synthetic result",false)])]));
            var next=Json(loop.Bodies[1]).GetProperty("messages");
            var assistant=next[2];
            Check(assistant.GetProperty("role").GetString()=="assistant"&&assistant.GetProperty("reasoning_content").GetString()=="SYNTHETIC-REASONING"
                &&assistant.GetProperty("tool_calls")[0].GetProperty("function").GetProperty("arguments").GetString()=="{\"id\":\"a\"}","reasoning replayed with its tool calls");
            Check(next[3].GetProperty("role").GetString()=="tool"&&next[3].GetProperty("tool_call_id").GetString()=="call-1"&&next[3].GetProperty("content").GetString()=="Synthetic result","tool result returned");

            var mismatch=await Run(new Fake(vendor,Text(vendor,"unexpected-model")),Request(vendor));
            Check(mismatch.Count==1&&mismatch[0] is ModelFailed{Failure:ModelFailure.ModelMismatch,Usage.Status:UsageStatus.Unrecognized,Served:"unexpected-model"},"mismatch rejected before text");
            var missing=Text(vendor).Replace(vendor=="deepseek"?Chunk(new{content=""},"stop",Usage(vendor)):Chunk(new{},usage:Usage(vendor),choices:false),
                vendor=="deepseek"?Chunk(new{content=""},"stop"):"",StringComparison.Ordinal);
            var unknown=(await Run(new Fake(vendor,missing),Request(vendor)))[^1];
            Check(unknown is ModelCompleted{Stop:ModelStop.EndTurn,Usage.Status:UsageStatus.Unknown}&&ModelCalls.Outcome(unknown,"limit_elapsed")=="usage_unrecognized","missing usage is unknown, never zero");
            foreach(var (from,to) in new[]{("\"completion_tokens\":10","\"completion_tokens\":-1"),("\"total_tokens\":110","\"total_tokens\":111"),
                ("\"total_tokens\":110","\"total_tokens\":110,\"new_charge\":1"),("\"cached_tokens\":20","\"cached_tokens\":200")})
                Check((await Run(new Fake(vendor,Text(vendor).Replace(from,to,StringComparison.Ordinal)),Request(vendor)))[^1] is ModelCompleted{Usage.Status:UsageStatus.Unrecognized},vendor+" invalid or unknown usage is not priced: "+to);
            Check((await Run(new Fake(vendor,"data: {broken}\n\n"),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport},"malformed chunk");
            Check((await Run(new Fake(vendor,Text(vendor).Replace("\"index\":0","\"index\":1",StringComparison.Ordinal)),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport},"a second choice is unreadable");
            Check((await Run(new Fake(vendor,Text(vendor).Replace("\"content\":\"Rea\"","\"content\":7",StringComparison.Ordinal)),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport},"malformed text");
            Check((await Run(new Fake(vendor,Text(vendor).Replace("\"role\":\"assistant\"","\"role\":\"assistant\",\"audio\":{\"id\":\"x\"}",StringComparison.Ordinal)),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport},"unknown delta content is unreadable");
            Check((await Run(new Fake(vendor,Text(vendor)[..^Done.Length]),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport,Usage.Status:UsageStatus.Recognized},"EOF before the end marker is interrupted, with its final usage");
            Check((await Run(new Fake(vendor,Chunk(new{content="x"})+Done),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport},"an end marker without a finish reason is unreadable");
            Check((await Run(new Fake(vendor,Tools(vendor,name:"unoffered")),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport,Usage.Status:UsageStatus.Recognized},"an unoffered tool is never executable");
            Check((await Run(new Fake(vendor,Tools(vendor,"stop")),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport},"tool calls need the tool finish reason");
            Check((await Run(new Fake(vendor,Tools(vendor,"length")),Request(vendor)))[^1] is ModelCompleted{Stop:ModelStop.OutputLimit,ToolRequests.IsEmpty:true,Reply:null},"an output limit never releases tool work");
            Check((await Run(new Fake(vendor,Tools(vendor,rest:"\"a\"")),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Transport},"incomplete tool arguments are unreadable");
            Check((await Run(new Fake(vendor,Text(vendor)),Request(vendor),new(TimeSpan.FromSeconds(2),10)))[^1] is ModelFailed{Failure:ModelFailure.ResponseTooLarge},"bounded response");
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            var untouched=new Fake(vendor,Text(vendor));
            Check((await Run(untouched,Request(vendor),ct:cancelled.Token))[^1] is ModelFailed{Failure:ModelFailure.Cancelled,Usage.Status:UsageStatus.Recognized}&&untouched.Bodies.Count==0,"pre-send cancellation bills nothing");
            foreach(var (status,failure) in new[]{(401,ModelFailure.Authentication),(402,ModelFailure.Authentication),(429,ModelFailure.RateLimited),(503,ModelFailure.Overloaded),(422,ModelFailure.InvalidRequest),(302,ModelFailure.Transport)})
                Check((await Run(new Fake(vendor,"SYNTHETIC-ECHO "+Key,status),Request(vendor)))[^1] is ModelFailed f&&f.Failure==failure&&f.Usage.Status==UsageStatus.Unknown,"HTTP failure classified without echo");
            Check((await Run(new Fake(vendor,Chunk(new{content=""},"insufficient_system_resource")+Done),Request(vendor)))[^1] is ModelFailed{Failure:ModelFailure.Overloaded},"provider capacity is overload");
            Console.WriteLine("PASS "+vendor+" chat completions: request, text, tool continuation, cache-hit usage, malformed chunks, mismatch, missing usage, bounds");
        }
        Endpoints();
        await PinnedConnections();
    }

    static void Endpoints()
    {
        foreach(var url in new[]{"http://10.0.0.5:8080/v1","http://127.0.0.1:8095/v1","http://192.168.1.2/v1","http://172.20.0.1:1/","http://100.64.1.1/v1",
            "http://[fd00::5]:8080/v1","https://models.example.com/v1","http://gpu-box.internal:8095/v1","https://203.0.113.9/v1"})
            Check(LocalEndpoint.Parse(url).OriginalString==url,"accepted endpoint "+url);
        foreach(var url in new[]{null,"","ftp://10.0.0.5/v1","http://user:pw@10.0.0.5/v1","http://10.0.0.5/v1?x=1","http://10.0.0.5/v1#f","http://169.254.169.254/latest",
            "https://169.254.169.254/v1","http://203.0.113.9/v1","http://0.0.0.0:8080/v1","http://[fe80::1]/v1","http://[::ffff:169.254.169.254]/v1","https://[fd00:ec2::254]/v1","http://[fd20:ce::254]/v1","https://[::ffff:0:a9fe:a9fe]/v1","https://[64:ff9b:1::a9fe:a9fe]/v1","https://[2001:0:4136:e378:8000:63bf:3fff:fdd2]/v1",
            "http://[64:ff9b::a9fe:a9fe]/v1","http://10.0.0.5/v 1","http://10.0.0.5\\@evil/v1","https://224.0.0.1/v1","http://100.100.100.200/v1","relative/v1"})
        {
            try{LocalEndpoint.Parse(url);throw new Exception("refused endpoint accepted: "+url);}
            catch(ModelCallException e){Check(e.Code=="local_endpoint_refused","refusal code");}
        }
        Check(LocalEndpoint.Chat(new("http://10.0.0.5:8080/v1/")).ToString()=="http://10.0.0.5:8080/v1/chat/completions"&&LocalEndpoint.Chat(LocalBase).ToString()=="http://10.20.30.40:8095/v1/chat/completions","chat path under the base URL");
        foreach(var missing in new Uri?[]{null,new("http://user@10.0.0.5/v1")})
        {
            try{ModelAdapters.Validate(Request("local") with{Model=new("local",Model,[],missing)},Key);throw new Exception("unusable local endpoint accepted");}
            catch(ModelCallException e){Check(e.Code=="local_endpoint_refused","a local call needs a usable pinned endpoint");}
        }
        try{ModelAdapters.Validate(Request("deepseek") with{Model=new("deepseek",Model,[],LocalBase)},Key);throw new Exception("DeepSeek endpoint override accepted");}
        catch(ArgumentException){}
        Console.WriteLine("PASS local endpoint form, address classes and chat path");
    }

    // A name or literal that resolves to a refused address is refused at connection time, before any socket opens.
    static async Task PinnedConnections()
    {
        using var client=new HttpMessageInvoker(LocalEndpoint.Handler(TimeSpan.FromSeconds(2)));
        foreach(var url in new[]{"http://169.254.169.254/v1/chat/completions","http://203.0.113.9/v1/chat/completions"})
        {
            try{using var r=await client.SendAsync(new HttpRequestMessage(HttpMethod.Post,url),CancellationToken.None);throw new Exception("refused address connected: "+url);}
            catch(HttpRequestException e){Check(e.HttpRequestError==HttpRequestError.ConnectionError&&e.ToString().Contains("rules refuse",StringComparison.Ordinal),"refused at connection: "+url);}
        }
        var request=await Run(new Fake("local",Text("local")),Request("local"));
        Check(request[^1] is ModelCompleted,"local call reaches its pinned endpoint");
        Console.WriteLine("PASS local connections check every resolved address");
    }

    sealed class Fake(string vendor,params string[] recordings):HttpMessageHandler
    {
        readonly Queue<string> responses=new(recordings);
        public List<string> Bodies {get;}=[];
        readonly int status=200;
        public Fake(string vendor,string recording,int status):this(vendor,recording){this.status=status;}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Check(request.RequestUri!.ToString()==(vendor=="deepseek"?"https://api.deepseek.com/chat/completions":"http://10.20.30.40:8095/v1/chat/completions"),"provider endpoint");
            Check(request.Headers.Authorization?.Scheme=="Bearer"&&request.Headers.Authorization.Parameter==Key,"credential in header");
            Bodies.Add(await request.Content!.ReadAsStringAsync(ct));
            return new((HttpStatusCode)status){Content=new StringContent(responses.Dequeue(),Encoding.UTF8,status==200?"text/event-stream":"application/json")};
        }
    }
}
