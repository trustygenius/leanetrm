using System.Net;
using System.Net.Sockets;

namespace OpenEtrm.Api;

// A self-hosted model server's address (docs/provider-adapters.md, Local endpoint): an absolute http or https base
// URL that only ManageModelProviders holders read or set. It is checked when it is saved and again before every call,
// and each connection goes to an address resolved and checked at that moment, so a DNS change cannot repoint a call
// at an address the rules refuse. Redirects are never followed. Plain http reaches only loopback and private-range
// addresses; no scheme reaches link-local, metadata, multicast or unspecified addresses.
static class LocalEndpoint
{
    public const string Refused="local_endpoint_refused";
    public const string Message="Enter the server's http or https base URL, such as http://10.0.0.5:8080/v1, without a user name, query or fragment. Plain http reaches only loopback and private-range addresses; link-local and metadata addresses are refused.";

    // The base URL's form, and the address class of an IP-literal host.
    public static Uri Parse(string? text)
    {
        if(text is null||text.Length is <10 or >2048||text.Any(c=>c is <'!' or >'~' or '@' or '?' or '#' or '\\')
            ||!Uri.TryCreate(text,UriKind.Absolute,out var uri)||uri.Scheme is not("http" or "https")
            ||uri.UserInfo.Length>0||uri.Query.Length>0||uri.Fragment.Length>0||uri.Host.Length==0
            ||uri.HostNameType is not(UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            ||uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6&&!Allowed(IPAddress.Parse(uri.DnsSafeHost),uri.Scheme=="https"))
            throw new ModelCallException(Refused,Message);
        return uri;
    }

    // Where chat completions are posted under a base URL.
    public static Uri Chat(Uri endpoint)=>new(endpoint.GetLeftPart(UriPartial.Path).TrimEnd('/')+"/chat/completions");

    // Every address a host resolves to must be allowed, so no answer of the resolver chooses a refused one.
    public static async Task<IPAddress[]> Resolve(string host,bool https,CancellationToken ct)
    {
        var addresses=IPAddress.TryParse(host.Trim('[',']'),out var literal)?[literal]:await Dns.GetHostAddressesAsync(host,ct);
        if(addresses.Length==0||!addresses.All(a=>Allowed(a,https)))throw new HttpRequestException(HttpRequestError.ConnectionError,"The local endpoint resolves to an address the rules refuse.");
        return addresses;
    }

    public static bool Allowed(IPAddress address,bool https)
    {
        if(address.IsIPv4MappedToIPv6)address=address.MapToIPv4();
        if(Forbidden(address))return false;
        return https||Private(address);
    }

    static bool Forbidden(IPAddress a)
    {
        if(a.Equals(IPAddress.Any)||a.Equals(IPAddress.IPv6Any)||a.Equals(IPAddress.Broadcast)||a.IsIPv6Multicast||a.IsIPv6LinkLocal||a.IsIPv6SiteLocal)return true;
        var b=a.GetAddressBytes();
        if(a.AddressFamily==AddressFamily.InterNetwork)
            // 0.0.0.0/8, link-local and cloud metadata 169.254.0.0/16, multicast and reserved 224.0.0.0/3, and the Alibaba metadata address.
            return b[0]==0||b[0]==169&&b[1]==254||b[0]>=224||a.Equals(IPAddress.Parse("100.100.100.200"));
        // These embed IPv4 addresses the IPv4 rules could not see: IPv4-compatible ::/96 (loopback aside), SIIT
        // ::ffff:0:0/96, NAT64 64:ff9b::/96 and 64:ff9b:1::/48, Teredo 2001::/32 and 6to4 2002::/16.
        // fd00:ec2::254 is AWS metadata and fd20:ce::254 Google Cloud metadata.
        return b.Take(12).All(x=>x==0)&&!IPAddress.IsLoopback(a)
            ||b.Take(8).All(x=>x==0)&&b[8]==0xff&&b[9]==0xff&&b[10]==0&&b[11]==0
            ||b[0]==0x00&&b[1]==0x64&&b[2]==0xff&&b[3]==0x9b&&(b.Skip(4).Take(8).All(x=>x==0)||b[4]==0&&b[5]==1)
            ||b[0]==0x20&&b[1]==0x01&&b[2]==0&&b[3]==0||b[0]==0x20&&b[1]==0x02
            ||a.Equals(IPAddress.Parse("fd00:ec2::254"))||a.Equals(IPAddress.Parse("fd20:ce::254"))
            ||a.AddressFamily!=AddressFamily.InterNetworkV6;
    }

    // Loopback, RFC 1918, shared address space 100.64.0.0/10 and IPv6 unique local addresses.
    static bool Private(IPAddress a)
    {
        if(IPAddress.IsLoopback(a))return true;
        var b=a.GetAddressBytes();
        return a.AddressFamily==AddressFamily.InterNetwork
            ?b[0]==10||b[0]==172&&(b[1]&0xf0)==16||b[0]==192&&b[1]==168||b[0]==100&&(b[1]&0xc0)==64
            :(b[0]&0xfe)==0xfc;
    }

    // The handler local calls use: the shared transport's settings, and a connection that resolves the host, checks
    // every address and connects only to a checked one.
    public static SocketsHttpHandler Handler(TimeSpan connectTimeout)=>new()
    {
        UseProxy=false,AllowAutoRedirect=false,UseCookies=false,AutomaticDecompression=DecompressionMethods.None,
        ConnectTimeout=connectTimeout,ActivityHeadersPropagator=null,
        ConnectCallback=async(context,ct)=>
        {
            var https=context.InitialRequestMessage.RequestUri?.Scheme=="https";
            Exception? last=null;
            foreach(var address in await Resolve(context.DnsEndPoint.Host,https,ct))
            {
                var socket=new Socket(address.AddressFamily,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address,context.DnsEndPoint.Port),ct);
                    return new NetworkStream(socket,true);
                }
                catch(SocketException e){socket.Dispose();last=e;}
                catch{socket.Dispose();throw;}
            }
            throw new HttpRequestException(HttpRequestError.ConnectionError,"The local endpoint refused the connection.",last);
        }
    };
}
