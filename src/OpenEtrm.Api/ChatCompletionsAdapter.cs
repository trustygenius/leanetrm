using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenEtrm.Api;

// The chat-completions protocol for DeepSeek and for a self-hosted server such as llama.cpp or vLLM
// (docs/provider-adapters.md, Chat completions). Streamed, stateless, client function tools only. Reasoning text is
// never published: it is kept only inside a tool-call reply, which DeepSeek requires replayed unchanged while tools
// are offered. A completion is final only at the [DONE] marker after a finish reason, and usage counts only from the
// one usage object the stream reports.
sealed class ChatCompletionsAdapter(string vendor,HttpMessageHandler handler,ModelTransportLimits limits):ProviderStream(handler,limits)
{
    public static readonly Uri DeepSeekEndpoint=new("https://api.deepseek.com/chat/completions");
    public const string DeepSeekMapping="deepseek_chat_v1",LocalMapping="local_chat_v1";
    internal static readonly ImmutableArray<string> DeepSeekEfforts=["none","low","high","max"],LocalEfforts=["none","low","medium","high"];
    static string Protocol(string vendor)=>"chat:"+vendor;

    public static void Validate(ModelRequest request,string key)
    {
        ModelAdapters.ValidateRequest(request,key,request.Model.Vendor switch{"deepseek"=>DeepSeekEfforts,"local"=>LocalEfforts,_=>throw new ArgumentException("Unsupported chat-completions vendor.")});
        // A local call goes only to the endpoint pinned to it, checked again here; DeepSeek has a fixed endpoint.
        if(request.Model.Vendor=="local")LocalEndpoint.Parse(request.Model.Endpoint?.OriginalString);
        else if(request.Model.Endpoint is not null)throw new ArgumentException("Only a local provider has a configured endpoint.");
    }

    protected override HttpRequestMessage Compose(ModelRequest request,string key)
    {
        Validate(request,key);
        var messages=new JsonArray();
        if(request.System.Length>0)messages.Add(new JsonObject{["role"]="system",["content"]=request.System});
        foreach(var message in request.Messages)
        {
            switch(message)
            {
                case ModelUserText{Text.Length:>0} text:messages.Add(new JsonObject{["role"]="user",["content"]=text.Text});break;
                case ModelReply reply when reply.Protocol==Protocol(vendor)&&reply.Model==request.Model.Identifier:messages.Add(JsonNode.Parse(reply.Content.GetRawText()));break;
                case ModelToolResults{Results.IsDefaultOrEmpty:false} results:
                    foreach(var result in results.Results)messages.Add(new JsonObject{["role"]="tool",["tool_call_id"]=result.RequestId,["content"]=result.Content});break;
                default:throw new ArgumentException("A reply must belong to this provider and model, and messages must carry content.");
            }
        }
        var effort=request.Parameters.Reasoning!;
        var body=new JsonObject
        {
            ["model"]=request.Model.Identifier,["messages"]=messages,["stream"]=true,["stream_options"]=new JsonObject{["include_usage"]=true},
            ["max_tokens"]=request.Parameters.MaxOutputTokens
        };
        if(vendor=="deepseek")
        {
            // The thinking switch takes precedence over the effort; none disables thinking.
            body["thinking"]=new JsonObject{["type"]=effort=="none"?"disabled":"enabled"};
            if(effort!="none")body["reasoning_effort"]=effort;
        }
        else body["reasoning_effort"]=effort;
        if(!request.Tools.IsEmpty)
        {
            body["tools"]=new JsonArray(request.Tools.Select(t=>(JsonNode?)new JsonObject{["type"]="function",["function"]=new JsonObject
                {["name"]=t.Name,["description"]=t.Description,["parameters"]=JsonNode.Parse(t.InputSchema.GetRawText())}}).ToArray());
            // DeepSeek refuses any other choice in thinking mode; it documents no parallel switch.
            body["tool_choice"]="auto";
            if(vendor=="local")body["parallel_tool_calls"]=true;
        }
        return Post(vendor=="deepseek"?DeepSeekEndpoint:LocalEndpoint.Chat(request.Model.Endpoint!),body,"Authorization",key);
    }
    protected override ProviderParser Parser(ModelRequest request)=>new ChatParser(request,vendor);

    sealed class ChatParser(ModelRequest request,string vendor):ProviderParser(request,vendor=="deepseek"?DeepSeekMapping:LocalMapping)
    {
        sealed class Call{public string? Id,Name;public readonly StringBuilder Arguments=new();}
        string? id,finish;
        bool usageSeen;
        readonly StringBuilder text=new(),reasoning=new();
        readonly SortedDictionary<int,Call> calls=[];

        public override ModelEvent[] Apply(string name,JsonElement e)
        {
            if(name!="message"||Text(e,"object")!="chat.completion.chunk"||Text(e,"id") is not {Length:>0} chunk||id is not null&&id!=chunk)throw Unreadable();
            id=chunk;
            Identify(Text(e,"model"));
            if(usageSeen)throw Unreadable();
            if(Get(e,"choices") is not {ValueKind:JsonValueKind.Array} choices||choices.GetArrayLength()>1)throw Unreadable();
            var published=new List<ModelEvent>();
            foreach(var choice in choices.EnumerateArray())
            {
                if(finish is not null||Count(choice,"index")!=0||!Named(choice,"index","delta","finish_reason","logprobs"))throw Unreadable();
                var delta=Get(choice,"delta");
                if(delta.ValueKind!=JsonValueKind.Object||!Named(delta,"role","content","reasoning_content","tool_calls")
                    ||Get(delta,"role").ValueKind is not(JsonValueKind.Undefined or JsonValueKind.Null)&&Text(delta,"role")!="assistant")throw Unreadable();
                if(Fragment(delta,"reasoning_content") is {} thought)reasoning.Append(thought);
                if(Fragment(delta,"content") is {Length:>0} content){text.Append(content);published.Add(new ModelTextDelta(content));}
                if(Get(delta,"tool_calls") is {ValueKind:JsonValueKind.Array} fragments)foreach(var fragment in fragments.EnumerateArray())Assemble(fragment);
                else if(Get(delta,"tool_calls").ValueKind is not(JsonValueKind.Undefined or JsonValueKind.Null))throw Unreadable();
                finish=Get(choice,"finish_reason") is {ValueKind:JsonValueKind.String} reason?reason.GetString():Get(choice,"finish_reason").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined?null:throw Unreadable();
            }
            // Usage arrives once, with or after the finish reason, and nothing follows it but the end marker.
            if(Get(e,"usage") is {ValueKind:JsonValueKind.Object} usage)
            {
                if(finish is null)throw Unreadable();
                usageSeen=true;FinalUsage=Normalize(usage);
            }
            else if(Get(e,"usage").ValueKind is not(JsonValueKind.Undefined or JsonValueKind.Null))throw Unreadable();
            return [..published];
        }

        static string? Fragment(JsonElement delta,string name)=>Get(delta,name) switch
        {
            {ValueKind:JsonValueKind.String} s=>s.GetString(),{ValueKind:JsonValueKind.Null or JsonValueKind.Undefined}=>null,_=>throw Unreadable()
        };

        // The first fragment of a call names it; later ones only extend its arguments.
        void Assemble(JsonElement fragment)
        {
            if(Count(fragment,"index") is not {} index||index>=128||!Named(fragment,"index","id","type","function"))throw Unreadable();
            var function=Get(fragment,"function");
            if(function.ValueKind is not(JsonValueKind.Object or JsonValueKind.Undefined)||function.ValueKind==JsonValueKind.Object&&!Named(function,"name","arguments"))throw Unreadable();
            if(!calls.TryGetValue((int)index,out var call))
            {
                if(Text(fragment,"id") is not {Length:>0} callId||Text(fragment,"type")!="function"||Text(function,"name") is not {Length:>0} tool)throw Unreadable();
                calls[(int)index]=call=new(){Id=callId,Name=tool};
            }
            else if(Get(fragment,"id").ValueKind is not(JsonValueKind.Undefined or JsonValueKind.Null)&&Text(fragment,"id")!=call.Id
                ||Get(function,"name").ValueKind is not(JsonValueKind.Undefined or JsonValueKind.Null)&&Text(function,"name")!=call.Name)throw Unreadable();
            if(Fragment(function.ValueKind==JsonValueKind.Object?function:default,"arguments") is {} arguments)call.Arguments.Append(arguments);
        }

        public override ModelEvent Done()
        {
            if(finish is null)throw Unreadable();
            var usage=FinalUsage??ModelUsage.Unknown(Mapping);
            switch(finish)
            {
                case "stop":
                    if(calls.Count>0)throw Unreadable();
                    return new ModelCompleted(ModelStop.EndTurn,[],null,usage,Served!);
                // An output limit never releases tool work.
                case "length":return new ModelCompleted(ModelStop.OutputLimit,[],null,usage,Served!);
                case "content_filter":return new ModelCompleted(ModelStop.Refusal,[],null,usage,Served!);
                case "insufficient_system_resource":return new ModelFailed(ModelFailure.Overloaded,usage,Served);
                case "tool_calls":break;
                default:throw Unreadable();
            }
            if(calls.Count==0||calls.Keys.Select((k,i)=>k!=i).Any(b=>b))throw Unreadable();
            var requests=ImmutableArray.CreateBuilder<ModelToolRequest>();
            var replayed=new JsonArray();
            foreach(var call in calls.Values)
            {
                if(!Request.Tools.Any(t=>t.Name==call.Name)||requests.Any(r=>r.Id==call.Id))throw Unreadable();
                var arguments=call.Arguments.ToString();
                using(var parsed=ModelTransport.Parse(arguments))
                {
                    if(parsed.RootElement.ValueKind!=JsonValueKind.Object)throw Unreadable();
                    requests.Add(new(call.Id!,call.Name!,parsed.RootElement.Clone()));
                }
                replayed.Add(new JsonObject{["id"]=call.Id,["type"]="function",["function"]=new JsonObject{["name"]=call.Name,["arguments"]=arguments}});
            }
            var reply=new JsonObject{["role"]="assistant",["content"]=text.Length>0?text.ToString():null,["tool_calls"]=replayed};
            if(reasoning.Length>0)reply["reasoning_content"]=reasoning.ToString();
            return new ModelCompleted(ModelStop.ToolUse,requests.ToImmutable(),new ModelReply(Protocol(vendor),Request.Model.Identifier,JsonSerializer.SerializeToElement(reply)),usage,Served!);
        }

        // DeepSeek bills cache hits and misses separately and reports both; their sum is the prompt. A local server
        // reports reused prompt tokens as cached. Neither bills cache writes. Reasoning is an informational subset of output.
        ModelUsage Normalize(JsonElement u)
        {
            var prompt=Count(u,"prompt_tokens");var output=Count(u,"completion_tokens");var total=Count(u,"total_tokens");
            var promptDetails=Get(u,"prompt_tokens_details");var cached=Count(promptDetails,"cached_tokens");
            var outDetails=Get(u,"completion_tokens_details");var thinking=Count(outDetails,"reasoning_tokens");
            long? read,uncached;bool fields;
            if(vendor=="deepseek")
            {
                read=Count(u,"prompt_cache_hit_tokens");uncached=Count(u,"prompt_cache_miss_tokens");
                fields=Named(u,"prompt_tokens","completion_tokens","total_tokens","prompt_cache_hit_tokens","prompt_cache_miss_tokens","prompt_tokens_details","completion_tokens_details")
                    &&prompt is not null&&read is not null&&uncached is not null&&(decimal)read+uncached==prompt
                    &&(Get(promptDetails,"cached_tokens").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||cached==read);
            }
            else
            {
                read=Get(promptDetails,"cached_tokens").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null?0:cached;
                uncached=prompt is {} p&&read is {} r&&r<=p?p-r:null;
                fields=Named(u,"prompt_tokens","completion_tokens","total_tokens","prompt_tokens_details","completion_tokens_details")&&uncached is not null;
            }
            var recognized=fields&&output is not null&&total is not null&&(decimal)prompt!+output==total
                &&(promptDetails.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||Named(promptDetails,"cached_tokens")&&(Get(promptDetails,"cached_tokens").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||cached is not null))
                &&(outDetails.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||Named(outDetails,"reasoning_tokens")&&(Get(outDetails,"reasoning_tokens").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null||thinking is not null))
                &&!(thinking>output);
            return new(Mapping,recognized?UsageStatus.Recognized:UsageStatus.Unrecognized,Tokens(uncached),Tokens(read),TokenCount.NotBilled,Tokens(output),Tokens(thinking));
        }
    }
}
