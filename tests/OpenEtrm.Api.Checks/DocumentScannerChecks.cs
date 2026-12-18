using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenEtrm.Api;
using OpenEtrm.MarketData;

/// <summary>The scanner client against an independent in-process daemon that speaks the stream-scan protocol.</summary>
internal static class DocumentScannerChecks
{
 sealed class Daemon:IAsyncDisposable
 {
  readonly TcpListener listener=new(IPAddress.Loopback,0);
  readonly CancellationTokenSource stop=new();
  readonly Task loop;
  public Func<byte[],string> Answer=_=>"stream: OK";
  public Queue<string> Versions=new();
  public string Version="ClamAV 1.0.0/27000/Mon Dec 14 08:00:00 2026";
  public bool Silent;
  public List<byte[]> Received=[];
  public int Port=>((IPEndPoint)listener.LocalEndpoint).Port;
  public Daemon(){listener.Start();loop=Task.Run(Serve);}

  async Task Serve()
  {
   try{while(true){using var client=await listener.AcceptTcpClientAsync(stop.Token);await Handle(client.GetStream());}}
   catch(OperationCanceledException){}
  }

  async Task Handle(NetworkStream wire)
  {
   var command=new List<byte>();
   var one=new byte[1];
   while(await wire.ReadAsync(one,stop.Token)==1&&one[0]!=0)command.Add(one[0]);
   var text=Encoding.ASCII.GetString(command.ToArray());
   if(Silent){await Task.Delay(Timeout.Infinite,stop.Token);}
   string reply;
   if(text=="zVERSION")reply=Versions.Count>0?Versions.Dequeue():Version;
   else if(text=="zINSTREAM")
   {
    using var body=new MemoryStream();
    var size=new byte[4];
    while(true)
    {
     await wire.ReadExactlyAsync(size,stop.Token);
     var length=(int)BinaryPrimitives.ReadUInt32BigEndian(size);
     if(length==0)break;
     var part=new byte[length];await wire.ReadExactlyAsync(part,stop.Token);body.Write(part);
    }
    Received.Add(body.ToArray());reply=Answer(body.ToArray());
   }
   else reply="UNKNOWN COMMAND";
   await wire.WriteAsync(Encoding.ASCII.GetBytes(reply+"\0"),stop.Token);
  }

  public async ValueTask DisposeAsync(){stop.Cancel();listener.Stop();await loop;}
 }

 static async Task Refused(Func<Task> work,string code,string label)
 {
  try{await work();}
  catch(MarketDataException error) when(error.Code==code){return;}
  throw new Exception(label);
 }

 /// <summary>The client against the real engine, where a container runtime provides one at <paramref name="endpoint"/>.</summary>
 public static async Task RunLive(string endpoint)
 {
  var scanner=ClamdScanner.Parse(endpoint,TimeSpan.FromSeconds(30));
  var pdf="%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\ntrailer\n<< /Root 1 0 R >>\n%%EOF\n"u8.ToArray();
  var clean=await scanner.Scan(pdf,default);
  if(!clean.Clean||clean.Engine!="ClamAV"||clean.EngineVersion.Length==0||clean.SignatureVersion.Length==0)
   throw new Exception("The engine must report a clean synthetic PDF with its own and its signatures' versions.");
  // The industry-standard harmless test file, assembled here so that no copy of it is stored in the repository.
  var test=System.Text.Encoding.ASCII.GetBytes(@"X5O!P%@AP[4\PZX54(P^)7CC)7}$"+"EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*");
  var detected=await scanner.Scan(test,default);
  if(detected.Clean)throw new Exception("The engine must report the harmless test file.");
  var large=new byte[DocumentFile.MaximumBytes];"%PDF-1.4\n"u8.CopyTo(large);
  if(!(await scanner.Scan(large,default)).Clean)throw new Exception("The largest admitted file must fit the engine's stream limit.");
  Console.WriteLine($"PASS the engine {clean.Engine} {clean.EngineVersion}, signatures {clean.SignatureVersion}, scans a clean PDF and the largest admitted file and reports the test file as {detected.Detection}");
 }

 public static async Task Run()
 {
  var content=new byte[200_000];Random.Shared.NextBytes(content);
  await using(var daemon=new Daemon())
  {
   var scanner=new ClamdScanner("127.0.0.1",daemon.Port,TimeSpan.FromSeconds(5));
   var clean=await scanner.Scan(content,default);
   if(!clean.Clean||clean.Engine!="ClamAV"||clean.EngineVersion!="1.0.0"||clean.SignatureVersion!="27000 (Mon Dec 14 08:00:00 2026)")
    throw new Exception("A clean verdict must name the engine and the signature set that produced it.");
   if(daemon.Received.Count!=1||!daemon.Received[0].AsSpan().SequenceEqual(content))throw new Exception("The scanner must receive exactly the bytes to be stored.");
   daemon.Answer=_=>"stream: Synthetic-Test-Signature FOUND";
   var detected=await scanner.Scan(content,default);
   if(detected.Clean||detected.Detection!="Synthetic-Test-Signature")throw new Exception("A detection must carry the engine's name for it.");
   Console.WriteLine("PASS the scanner client sends the exact bytes and reports the engine, signature set and detection");
   foreach(var answer in new[]{"INSTREAM size limit exceeded. ERROR","stream: OK trailing","stream:  FOUND",""})
   {
    daemon.Answer=_=>answer;
    await Refused(()=>scanner.Scan(content,default),"document_scanner_unavailable","An answer that is neither clean nor a detection must refuse the file: "+answer);
   }
   daemon.Answer=_=>"stream: OK";
   daemon.Versions=new(["ClamAV 1.0.0/27000/Mon Dec 14 08:00:00 2026","ClamAV 1.0.0/27001/Tue Dec 15 08:00:00 2026"]);
   await Refused(()=>scanner.Scan(content,default),"document_scanner_unavailable","A signature reload during the scan must not label a receipt.");
   daemon.Version="not a version";
   await Refused(()=>scanner.Scan(content,default),"document_scanner_unavailable","An unidentified engine must refuse the file.");
   daemon.Version="ClamAV 1.0.0/27000/Mon Dec 14 08:00:00 2026";daemon.Silent=true;
   await Refused(()=>new ClamdScanner("127.0.0.1",daemon.Port,TimeSpan.FromMilliseconds(300)).Scan(content,default),"document_scanner_unavailable","A silent scanner must refuse the file at its timeout.");
  }
  int closed;
  using(var probe=new TcpListener(IPAddress.Loopback,0)){probe.Start();closed=((IPEndPoint)probe.LocalEndpoint).Port;}
  await Refused(()=>new ClamdScanner("127.0.0.1",closed,TimeSpan.FromSeconds(2)).Scan(content,default),"document_scanner_unavailable","An unreachable scanner must refuse the file.");
  await Refused(()=>new MissingDocumentScanner().Scan(content,default),"document_scanner_unavailable","An installation without a scanner must refuse the file.");
  Console.WriteLine("PASS an error, a malformed answer, a reload, a timeout and an absent scanner each refuse the file");

  var pdf=Convert.ToBase64String("%PDF-1.4 synthetic"u8);
  if(DocumentFile.RequirePdf(pdf,"Paper.PDF").Length!=18)throw new Exception("A PDF with a plain filename is admitted.");
  foreach(var (body,name) in new[]{(pdf,"paper.docx"),(pdf,"a/paper.pdf"),(pdf,(string?)null),(Convert.ToBase64String("PK\u0003\u0004 not a pdf"u8),"paper.pdf"),
   ("not base64","paper.pdf"),(Convert.ToBase64String("%PDF-"u8),"paper.pdf")})
  {
   try{DocumentFile.RequirePdf(body,name);}
   catch(MarketDataException error) when(error.Code=="desk_document"){continue;}
   throw new Exception("Admitted a file that is not a bounded PDF with a plain .pdf filename: "+name);
  }
  Console.WriteLine("PASS only a bounded PDF with a plain filename is offered to the scanner");
 }
}
