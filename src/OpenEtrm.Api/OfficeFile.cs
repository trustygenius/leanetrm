using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Xml;
using OpenEtrm.MarketData;

namespace OpenEtrm.Api;

/// <summary>A packaged office file was refused. <see cref="Reason"/> is the stable name of the rule it broke.</summary>
public sealed class OfficeFileRefusal(string reason,string message):MarketDataException("desk_document_content",message)
{
    public string Reason{get;}=reason;
}

/// <summary>
/// Admits a macro-free packaged word-processor document or spreadsheet by what it contains. Nothing here opens,
/// renders or converts the file: it reads the container's own headers, inflates each entry under a bound and reads
/// the package's XML. Content is admitted by allowlist: a part, relationship or field this does not name is refused.
/// </summary>
public static class OfficeFile
{
    public const int MaximumEntries=1000;
    public const long MaximumInflatedBytes=64L*1024*1024;
    // Room for a timestamp or alignment field, not for another file.
    const int MaximumExtra=32;
    // One piece of markup: far above what a document or a worksheet needs, far below what would strain the process.
    public const int MaximumMarkupBytes=16*1024*1024;
    const int MaximumDepth=256;
    const uint LocalHeader=0x04034b50,CentralHeader=0x02014b50,EndOfDirectory=0x06054b50,Descriptor=0x08074b50;
    const string Relationships="application/vnd.openxmlformats-package.relationships+xml";
    const string WordMain="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";
    const string SheetMain="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    const string Word="http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    const string Sheet="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    const string OfficeRelationship="http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    static readonly HashSet<string> SharedParts=new(StringComparer.OrdinalIgnoreCase){Relationships,
        "application/vnd.openxmlformats-package.core-properties+xml",
        "application/vnd.openxmlformats-officedocument.extended-properties+xml",
        "application/vnd.openxmlformats-officedocument.custom-properties+xml",
        "application/vnd.openxmlformats-officedocument.theme+xml",
        "application/vnd.openxmlformats-officedocument.customXmlProperties+xml",
        "application/vnd.ms-office.classificationlabels+xml",
        "image/png","image/jpeg","image/gif"};
    static readonly HashSet<string> WordParts=new(StringComparer.OrdinalIgnoreCase){WordMain,
        "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml",
        "application/vnd.ms-word.stylesWithEffects+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.settings+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.webSettings+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.fontTable+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.numbering+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.footnotes+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.endnotes+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.comments+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.commentsExtended+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.commentsIds+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.commentsExtensible+xml",
        "application/vnd.openxmlformats-officedocument.wordprocessingml.people+xml"};
    static readonly HashSet<string> SheetParts=new(StringComparer.OrdinalIgnoreCase){SheetMain,
        "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.chartsheet+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.calcChain+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.comments+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.table+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheetMetadata+xml",
        "application/vnd.openxmlformats-officedocument.spreadsheetml.printerSettings",
        "application/vnd.openxmlformats-officedocument.drawing+xml",
        "application/vnd.openxmlformats-officedocument.drawingml.chart+xml",
        "application/vnd.openxmlformats-officedocument.vmlDrawing",
        "application/vnd.ms-office.chartstyle+xml",
        "application/vnd.ms-office.chartcolorstyle+xml",
        "application/vnd.ms-excel.threadedcomments+xml",
        "application/vnd.ms-excel.person+xml"};
    static readonly HashSet<string> Relations=new(new[]{"officeDocument","extended-properties","custom-properties","styles","settings","webSettings",
        "fontTable","theme","numbering","footnotes","endnotes","header","footer","comments","image","hyperlink","customXml","customXmlProps",
        "worksheet","chartsheet","sharedStrings","calcChain","drawing","chart","vmlDrawing","table","printerSettings","sheetMetadata",
        "metadata/core-properties"}.Select(name=>OfficeRelationship+name),StringComparer.OrdinalIgnoreCase)
    {
        "http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties",
        "http://schemas.openxmlformats.org/package/2006/relationships/metadata/thumbnail",
        "http://schemas.microsoft.com/office/2007/relationships/stylesWithEffects",
        "http://schemas.microsoft.com/office/2011/relationships/commentsExtended",
        "http://schemas.microsoft.com/office/2016/09/relationships/commentsIds",
        "http://schemas.microsoft.com/office/2011/relationships/people",
        "http://schemas.microsoft.com/office/2018/08/relationships/commentsExtensible",
        "http://schemas.microsoft.com/office/2020/02/relationships/classificationlabels",
        "http://schemas.microsoft.com/office/2011/relationships/chartStyle",
        "http://schemas.microsoft.com/office/2011/relationships/chartColorStyle",
        "http://schemas.microsoft.com/office/2017/10/relationships/threadedComment",
        "http://schemas.microsoft.com/office/2017/10/relationships/person",
    };
    // Fields that compute from the document itself. A field that fetches, links or runs something is not among them.
    static readonly HashSet<string> Fields=new(StringComparer.OrdinalIgnoreCase){"=","PAGE","NUMPAGES","SECTION","SECTIONPAGES","DATE","TIME","CREATEDATE",
        "SAVEDATE","PRINTDATE","TOC","TC","XE","INDEX","REF","PAGEREF","NOTEREF","STYLEREF","SEQ","LISTNUM","HYPERLINK","TITLE","SUBJECT","AUTHOR",
        "KEYWORDS","COMMENTS","FILENAME","NUMWORDS","NUMCHARS","DOCPROPERTY","FORMTEXT","FORMCHECKBOX","FORMDROPDOWN","SYMBOL","EQ","QUOTE","IF",
        "BIBLIOGRAPHY","CITATION","MERGEFIELD","ADVANCE","TA","TOA","REVNUM","EDITTIME","FILESIZE","INFO","LASTSAVEDBY","USERNAME","USERINITIALS",
        "USERADDRESS","DOCVARIABLE","AUTONUM","AUTONUMLGL","AUTONUMOUT","SHAPE","ADDIN","NUMPAGES","BOOKMARK","SET","ASK"};

    sealed record Entry(string Name,ushort Flags,ushort Method,uint Crc,uint Packed,uint Size,uint Offset);

    static OfficeFileRefusal Refuse(string reason,string message)=>new(reason,message+" Save a plain copy without it, or file a PDF.");
    static OfficeFileRefusal Container(string reason)=>
        new(reason,"This is not a plain word-processor or spreadsheet file the register can admit. Save it again as .docx or .xlsx, or file a PDF.");

    /// <summary>Returns <c>docx</c> or <c>xlsx</c> for an admitted package, and refuses anything else with the rule it broke.</summary>
    public static string Validate(ReadOnlySpan<byte> file)
    {
        var parts=Inflate(file,Directory(file));
        if(!parts.TryGetValue("[Content_Types].xml",out var listing))throw Container("content_types");
        var (defaults,overrides)=ContentTypes(listing!);
        // Part names are compared without regard to case, as a consuming suite compares them.
        string TypeOf(string name)=>overrides.TryGetValue("/"+name,out var stated)?stated
            :defaults.TryGetValue(Path.GetExtension(name).TrimStart('.'),out var byExtension)?byExtension:throw Container("untyped_part");
        var types=parts.Keys.Where(name=>name!="[Content_Types].xml").ToDictionary(name=>name,TypeOf,StringComparer.OrdinalIgnoreCase);
        var mains=types.Where(part=>part.Value.Equals(WordMain,StringComparison.OrdinalIgnoreCase)||part.Value.Equals(SheetMain,StringComparison.OrdinalIgnoreCase)).ToList();
        if(mains.Count!=1)throw Container("main_part");
        var word=mains[0].Value.Equals(WordMain,StringComparison.OrdinalIgnoreCase);
        var allowed=word?WordParts:SheetParts;
        foreach(var (name,type) in types)
        {
            // What a part is treated as follows from where it is and what it is, never from its stated type alone.
            var relationships=name.EndsWith(".rels",StringComparison.OrdinalIgnoreCase)||name.Contains("_rels/",StringComparison.OrdinalIgnoreCase);
            var markup=Markup(name);
            var custom=type.Equals("application/xml",StringComparison.OrdinalIgnoreCase)&&name.StartsWith("customXml/",StringComparison.OrdinalIgnoreCase);
            if(relationships!=type.Equals(Relationships,StringComparison.OrdinalIgnoreCase))throw Container("relationships_name");
            if(!custom&&!SharedParts.Contains(type)&&!allowed.Contains(type))throw Part(type);
            var textual=type.EndsWith("+xml",StringComparison.OrdinalIgnoreCase)||type.EndsWith("/xml",StringComparison.OrdinalIgnoreCase)
                ||type.EndsWith("vmlDrawing",StringComparison.OrdinalIgnoreCase);
            if(textual!=markup)throw Container("part_extension");
            if(!markup)CheckBinary(type,parts[name]!);
        }
        // Every piece of markup gets every content rule, whatever vocabulary or namespace it claims.
        foreach(var name in parts.Keys.Where(Markup))
        {
            if(name=="[Content_Types].xml")continue;
            var outside=name.EndsWith(".rels",StringComparison.OrdinalIgnoreCase)?CheckRelationships(name,parts[name]!,parts):null;
            if(outside is null)CheckMarkup(parts[name]!,OutsideTargets(name,parts));
        }
        var root=parts.TryGetValue("_rels/.rels",out var rootRelationships)?Targets(rootRelationships!,"",OfficeRelationship+"officeDocument"):[];
        if(root.Count!=1||!root[0].Equals(mains[0].Key,StringComparison.OrdinalIgnoreCase))throw Container("main_part");
        return word?"docx":"xlsx";
    }

    static bool Markup(string name)=>Path.GetExtension(name).ToLowerInvariant() is ".xml" or ".rels" or ".vml";

    /// <summary>
    /// Whether these bytes carry a ZIP end-of-directory record within the distance from the end at which an archive
    /// reader looks for one. A file that is a PDF and an archive at once is refused as either, and the record's own
    /// fields are not trusted to say whether it is real.
    /// </summary>
    public static bool EndsInArchive(ReadOnlySpan<byte> file)
    {
        Span<byte> signature=stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(signature,EndOfDirectory);
        return file[Math.Max(0,file.Length-22-ushort.MaxValue)..].IndexOf(signature)>=0;
    }

    static OfficeFileRefusal Part(string type)=>type switch{
        _ when type.Contains("macroEnabled",StringComparison.OrdinalIgnoreCase)||type.Contains("vbaProject",StringComparison.OrdinalIgnoreCase)
            ||type.Contains("macrosheet",StringComparison.OrdinalIgnoreCase)=>Refuse("macro","This file contains macros."),
        _ when type.Contains("oleObject",StringComparison.OrdinalIgnoreCase)||type.Contains("activeX",StringComparison.OrdinalIgnoreCase)
            ||type.Contains("package",StringComparison.OrdinalIgnoreCase)&&!type.Contains("openxmlformats-package",StringComparison.OrdinalIgnoreCase)
            =>Refuse("embedded_object","This file contains an embedded object or control."),
        _ when type.Contains("externalLink",StringComparison.OrdinalIgnoreCase)||type.Contains("connections",StringComparison.OrdinalIgnoreCase)
            ||type.Contains("queryTable",StringComparison.OrdinalIgnoreCase)=>Refuse("external_data","This file links to another workbook or an outside data source."),
        _=>Refuse("part","This file contains a kind of content the register does not admit, such as a pivot table, a glossary or a picture format other than PNG, JPEG or GIF.")};

    // A picture is the picture format its type states; printer settings are not another container in disguise.
    static void CheckBinary(string type,byte[] content)
    {
        ReadOnlySpan<byte> bytes=content;
        var known=type.ToLowerInvariant() switch{
            "image/png"=>bytes.StartsWith((ReadOnlySpan<byte>)[0x89,0x50,0x4E,0x47,0x0D,0x0A,0x1A,0x0A]),
            "image/jpeg"=>bytes.StartsWith((ReadOnlySpan<byte>)[0xFF,0xD8,0xFF]),
            "image/gif"=>bytes.StartsWith("GIF87a"u8)||bytes.StartsWith("GIF89a"u8),
            _=>!bytes.StartsWith((ReadOnlySpan<byte>)[0xD0,0xCF,0x11,0xE0])&&!bytes.StartsWith("PK"u8)&&!bytes.StartsWith("MZ"u8)&&!bytes.StartsWith("%PDF"u8)};
        if(!known)throw Refuse("part","This file contains a part that is not the kind of content it is labelled as.");
    }

    // The container: one disk, no ZIP64, nothing before the first entry or after the directory, entries back to back,
    // local headers that agree with the directory, stored or deflated, never encrypted.
    static List<Entry> Directory(ReadOnlySpan<byte> file)
    {
        static ushort U16(ReadOnlySpan<byte> s,int at)=>BinaryPrimitives.ReadUInt16LittleEndian(s[at..]);
        static uint U32(ReadOnlySpan<byte> s,int at)=>BinaryPrimitives.ReadUInt32LittleEndian(s[at..]);
        var end=file.Length-22;
        if(end<0||U32(file,end)!=EndOfDirectory)throw Container("end_of_directory");
        int count=U16(file,end+10);long size=U32(file,end+12),start=U32(file,end+16);
        if(U16(file,end+4)!=0||U16(file,end+6)!=0||U16(file,end+8)!=count||U16(file,end+20)!=0)throw Container("disks");
        if(count==ushort.MaxValue||size==uint.MaxValue||start==uint.MaxValue)throw Container("zip64");
        if(count is 0 or >MaximumEntries)throw Container("entry_count");
        if(start+size!=end)throw Container("directory_position");
        var entries=new List<Entry>(count);var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var at=(int)start;long inflated=0;
        for(var index=0;index<count;index++)
        {
            if(at+46>end||U32(file,at)!=CentralHeader)throw Container("directory_entry");
            ushort flags=U16(file,at+8),method=U16(file,at+10);int nameLength=U16(file,at+28),extra=U16(file,at+30),comment=U16(file,at+32);
            uint packed=U32(file,at+20),length=U32(file,at+24),offset=U32(file,at+42);
            if(packed==uint.MaxValue||length==uint.MaxValue||offset==uint.MaxValue)throw Container("zip64");
            if((flags&~0x080E)!=0)throw Container((flags&1)!=0?"encrypted":"flags");
            if(method is not(0 or 8))throw Container("method");
            if(U16(file,at+34)!=0||comment!=0||extra>MaximumExtra||at+46+nameLength+extra>end)throw Container("directory_entry");
            var name=Name(file.Slice(at+46,nameLength));
            if(!names.Add(name))throw Container("duplicate_name");
            inflated+=length;
            if(inflated>MaximumInflatedBytes)throw Container("inflated_size");
            entries.Add(new(name,flags,method,U32(file,at+16),packed,length,offset));
            at+=46+nameLength+extra;
        }
        if(at!=end)throw Container("directory_position");
        var cursor=0L;
        foreach(var entry in entries.OrderBy(e=>e.Offset))
        {
            if(entry.Offset!=cursor||cursor+30>start||U32(file,(int)cursor)!=LocalHeader)throw Container(cursor==0?"leading_data":"entry_position");
            var local=file[(int)cursor..];int nameLength=U16(local,26),extra=U16(local,28);
            var described=(entry.Flags&8)!=0;
            if(U16(local,6)!=entry.Flags||U16(local,8)!=entry.Method||extra>MaximumExtra||cursor+30+nameLength+extra+entry.Packed>start
                ||!local.Slice(30,nameLength).SequenceEqual(Encoding.UTF8.GetBytes(entry.Name)))throw Container("local_header");
            // With a data descriptor the local header may leave the sizes blank; otherwise it states the directory's.
            bool blank=U32(local,14)==0&&U32(local,18)==0&&U32(local,22)==0,same=U32(local,14)==entry.Crc&&U32(local,18)==entry.Packed&&U32(local,22)==entry.Size;
            if(!(same||described&&blank))throw Container("local_header");
            cursor+=30+nameLength+extra+entry.Packed;
            if(!described)continue;
            var signed=cursor+16<=start&&U32(file,(int)cursor)==Descriptor;var fields=(int)cursor+(signed?4:0);
            if(fields+12>start||U32(file,fields)!=entry.Crc||U32(file,fields+4)!=entry.Packed||U32(file,fields+8)!=entry.Size)throw Container("descriptor");
            cursor=fields+12;
        }
        if(cursor!=start)throw Container("trailing_data");
        return entries;
    }

    static string Name(ReadOnlySpan<byte> bytes)
    {
        string name;
        try{name=new UTF8Encoding(false,true).GetString(bytes);}
        catch(ArgumentException){throw Container("name");}
        // Plain ASCII names only: two names that differ by how a character is composed cannot then be told apart by eye or by a reader.
        if(name.Length is 0 or >260||bytes.ContainsAnyExceptInRange((byte)0x20,(byte)0x7E)||name.Contains('\\')
            ||name.Split('/').Any(segment=>segment is "" or "." or ".."))throw Container("name");
        return name;
    }

    // Every entry is inflated to its declared size and checksum, so a declared size is never trusted.
    static Dictionary<string,byte[]> Inflate(ReadOnlySpan<byte> file,List<Entry> entries)
    {
        var parts=new Dictionary<string,byte[]>(StringComparer.Ordinal);
        foreach(var entry in entries)
        {
            var local=file[(int)entry.Offset..];
            var data=local.Slice(30+BinaryPrimitives.ReadUInt16LittleEndian(local[26..])+BinaryPrimitives.ReadUInt16LittleEndian(local[28..]),(int)entry.Packed).ToArray();
            var content=new byte[entry.Size];
            if(entry.Method==0){if(entry.Packed!=entry.Size)throw Container("stored_size");data.CopyTo(content,0);}
            else
            {
                try
                {
                    using var stream=new DeflateStream(new MemoryStream(data),CompressionMode.Decompress);
                    var read=0;
                    while(read<content.Length){var count=stream.Read(content,read,content.Length-read);if(count==0)break;read+=count;}
                    if(read!=content.Length||stream.ReadByte()!=-1)throw Container("inflated_size");
                }
                catch(InvalidDataException){throw Container("deflate");}
            }
            if(Crc32(content)!=entry.Crc)throw Container("checksum");
            parts[entry.Name]=content;
        }
        return parts;
    }

    static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(index=>{
        var value=(uint)index;
        for(var bit=0;bit<8;bit++)value=(value&1)!=0?(value>>1)^0xEDB88320u:value>>1;
        return value;}).ToArray();

    static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc=uint.MaxValue;
        foreach(var value in data)crc=CrcTable[(byte)(crc^value)]^(crc>>8);
        return ~crc;
    }

    static XmlReader Reader(byte[] part)=>XmlReader.Create(new MemoryStream(part),new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
        MaxCharactersInDocument=MaximumMarkupBytes,IgnoreComments=true,IgnoreProcessingInstructions=true});

    static void Read(byte[] part,Action<XmlReader> visit)
    {
        if(part.Length>MaximumMarkupBytes)throw Container("markup_size");
        try
        {
            using var reader=Reader(part);
            while(reader.Read())
            {
                if(reader.Depth>MaximumDepth)throw Container("markup_depth");
                visit(reader);
            }
        }
        catch(XmlException){throw Container("xml");}
    }

    static (Dictionary<string,string> Defaults,Dictionary<string,string> Overrides) ContentTypes(byte[] listing)
    {
        var defaults=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);var overrides=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        Read(listing,reader=>{
            if(reader.NodeType!=XmlNodeType.Element)return;
            var type=reader.GetAttribute("ContentType");
            // One part, one type: a second statement for the same name or extension is refused, not resolved.
            if(reader.LocalName=="Default"&&reader.GetAttribute("Extension") is {} extension&&type is not null){if(!defaults.TryAdd(extension,type))throw Container("content_types");}
            else if(reader.LocalName=="Override"&&reader.GetAttribute("PartName") is {} name&&type is not null){if(!overrides.TryAdd(name,type))throw Container("content_types");}
        });
        return (defaults,overrides);
    }

    sealed record Relation(string Id,string Type,string Target,bool External);

    static List<Relation> ReadRelations(byte[] part)
    {
        var found=new List<Relation>();
        Read(part,reader=>{
            if(reader.NodeType!=XmlNodeType.Element||reader.LocalName!="Relationship")return;
            var mode=reader.GetAttribute("TargetMode");
            if(mode is not(null or "Internal" or "External"))throw Container("relationship_target");
            found.Add(new(reader.GetAttribute("Id")??"",reader.GetAttribute("Type")??"",reader.GetAttribute("Target")??"",mode=="External"));
        });
        return found;
    }

    // The part a relationships part speaks for, and the folder its targets are relative to.
    static (string Source,string Folder) Owner(string name)
    {
        var slash=name.LastIndexOf("_rels/",StringComparison.OrdinalIgnoreCase);
        if(slash<0||(slash>0&&name[slash-1]!='/')||name.IndexOf('/',slash+6)>=0||!name.EndsWith(".rels",StringComparison.OrdinalIgnoreCase))throw Container("relationships_name");
        return (name[..slash]+name[(slash+6)..^5],name[..slash]);
    }

    static string Resolve(string folder,string target)
    {
        if(target.Length>1024)throw Container("relationship_target");
        var path=target.StartsWith('/')?target[1..]:folder+target;var segments=new List<string>();
        foreach(var segment in path.Split('#')[0].Split('/'))
        {
            if(segment=="..")
            {
                if(segments.Count==0)throw Container("relationship_target");
                segments.RemoveAt(segments.Count-1);
            }
            else if(segment is not("" or "."))
            {
                try{segments.Add(Uri.UnescapeDataString(segment));}
                catch(UriFormatException){throw Container("relationship_target");}
            }
        }
        return string.Join('/',segments);
    }

    static List<string> Targets(byte[] part,string folder,string type)=>
        ReadRelations(part).Where(r=>!r.External&&r.Type.Equals(type,StringComparison.OrdinalIgnoreCase)).Select(r=>Resolve(folder,r.Target)).ToList();

    // A relationship is of a named kind, points inside the package at a part that exists, or is a web or mail hyperlink.
    static object CheckRelationships(string name,byte[] part,Dictionary<string,byte[]> parts)
    {
        var (source,folder)=Owner(name);
        if(source.Length!=0&&!parts.Keys.Contains(source,StringComparer.OrdinalIgnoreCase))throw Container("relationships_name");
        foreach(var relation in ReadRelations(part))
        {
            var type=relation.Type;
            if(!Relations.Contains(type))throw type.EndsWith("/attachedTemplate",StringComparison.OrdinalIgnoreCase)?Refuse("remote_template","This file is attached to a template stored elsewhere.")
                :type.EndsWith("/oleObject",StringComparison.OrdinalIgnoreCase)||type.EndsWith("/package",StringComparison.OrdinalIgnoreCase)||type.EndsWith("/control",StringComparison.OrdinalIgnoreCase)
                    ?Refuse("embedded_object","This file contains an embedded object or control.")
                :type.EndsWith("/vbaProject",StringComparison.OrdinalIgnoreCase)||type.Contains("macrosheet",StringComparison.OrdinalIgnoreCase)?Refuse("macro","This file contains macros.")
                :type.EndsWith("/aFChunk",StringComparison.OrdinalIgnoreCase)?Refuse("foreign_chunk","This file embeds a document of another format.")
                :type.Contains("externalLink",StringComparison.OrdinalIgnoreCase)||type.EndsWith("/connections",StringComparison.OrdinalIgnoreCase)||type.EndsWith("/queryTable",StringComparison.OrdinalIgnoreCase)
                    ?Refuse("external_data","This file links to another workbook or an outside data source.")
                :Refuse("relationship","This file contains a kind of content the register does not admit.");
            if(relation.External)
            {
                if(!type.Equals(OfficeRelationship+"hyperlink",StringComparison.OrdinalIgnoreCase)||!Uri.TryCreate(relation.Target,UriKind.Absolute,out var link)
                    ||link.Scheme is not("http" or "https" or "mailto"))
                    throw Refuse("external_target","This file fetches or links to content outside itself other than a web or mail hyperlink.");
            }
            else if(relation.Target.Contains(':')||relation.Target.Contains('\\')||!parts.Keys.Contains(Resolve(folder,relation.Target),StringComparer.OrdinalIgnoreCase))
                throw Container("relationship_target");
        }
        return part;
    }

    // The identifiers of a part's outside hyperlinks: only a hyperlink element may use one.
    static HashSet<string> OutsideTargets(string name,Dictionary<string,byte[]> parts)
    {
        var slash=name.LastIndexOf('/');var sibling=name[..(slash+1)]+"_rels/"+name[(slash+1)..]+".rels";
        var key=parts.Keys.FirstOrDefault(candidate=>candidate.Equals(sibling,StringComparison.OrdinalIgnoreCase));
        return key is null?[]:ReadRelations(parts[key]).Where(r=>r.External).Select(r=>r.Id).ToHashSet(StringComparer.Ordinal);
    }

    static readonly System.Text.RegularExpressions.Regex Fetching=new(
        @"(?:^|[^A-Z0-9_.])(?:_XLFN\.|_XLWS\.|_XLL\.)*(?:WEBSERVICE|RTD|CALL|REGISTER(?:\.ID)?|EXEC|IMAGE)\s*\(|\][^\[\],()]*!",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant|System.Text.RegularExpressions.RegexOptions.Compiled,TimeSpan.FromSeconds(1));

    // A formula that opens a data-exchange channel, calls out of the workbook or names another workbook.
    static void AdmitFormula(string formula)
    {
        var code=new StringBuilder(formula.Length);
        for(var at=0;at<formula.Length;at++)
        {
            var c=formula[at];
            if(c is not('"' or '\''))  {code.Append(char.ToUpperInvariant(c));continue;}
            // A text in double quotes and a sheet name in single quotes each end at their own unpaired quote.
            var close=at+1;
            while(true)
            {
                close=formula.IndexOf(c,close);
                if(close<0)throw Formula();
                if(close+1<formula.Length&&formula[close+1]==c){close+=2;continue;}
                break;
            }
            if(c=='\''&&formula.AsSpan(at,close-at).Contains('['))throw Formula();
            code.Append(c=='"'?"\"\"":"X");at=close;
        }
        var bare=code.ToString();
        if(bare.Contains('|')||Fetching.IsMatch(bare))throw Formula();
    }

    static OfficeFileRefusal Formula()=>Refuse("formula","This file contains a formula that fetches data from, links to or runs something outside the workbook.");

    // A field's instruction can be split across runs, so it is gathered whole between its begin and separate marks.
    sealed class Field
    {
        public StringBuilder Text{get;}=new();
        public bool Nested{get;set;}
        public bool Judged{get;private set;}
        public void Judge(){if(Judged)return;Judged=true;AdmitField(Text.ToString(),Nested);}
    }

    static void AdmitField(string instruction,bool nested)
    {
        var words=instruction.TrimStart();
        var kind=words.StartsWith('=')?"=":new string(words.TakeWhile(c=>!char.IsWhiteSpace(c)&&c!='\\'&&c!='"').ToArray());
        // A field whose kind is itself produced by another field cannot be judged.
        if(kind.Length==0&&!nested||Fields.Contains(kind))return;
        throw kind.ToUpperInvariant() is "DDE" or "DDEAUTO" or "INCLUDEPICTURE" or "INCLUDETEXT" or "LINK" or "IMPORT" or "RD"
            ?Refuse("field","This file contains a field that fetches or links to content outside itself.")
            :Refuse("field","This file contains a field of a kind the register does not admit.");
    }

    /// <summary>
    /// The content rules, applied to every piece of markup by element and attribute name alone, so that a part cannot
    /// escape them by claiming another type, vocabulary or namespace.
    /// </summary>
    static void CheckMarkup(byte[] part,HashSet<string> outside)
    {
        var fields=new Stack<Field>();
        var texts=new Stack<(int Depth,bool Formula,StringBuilder Text)>();
        var first=true;
        Read(part,reader=>{
            switch(reader.NodeType)
            {
                case XmlNodeType.Element:
                    var name=reader.LocalName;
                    if(first){first=false;if(name=="DataMashup")throw Refuse("external_data","This file links to another workbook or an outside data source.");}
                    if(name=="altChunk")throw Refuse("foreign_chunk","This file embeds a document of another format.");
                    var hyperlink=name is "hyperlink" or "hlinkClick" or "hlinkHover" or "hlinkMouseOver";
                    if(name=="fldSimple")
                        for(var index=0;index<reader.AttributeCount;index++){reader.MoveToAttribute(index);if(reader.LocalName=="instr")AdmitField(reader.Value,false);}
                    else if(name=="fldChar")
                    {
                        string? mark=null;
                        for(var index=0;index<reader.AttributeCount;index++){reader.MoveToAttribute(index);if(reader.LocalName=="fldCharType")mark=reader.Value;}
                        if(mark=="begin")
                        {
                            // A field opened inside another's instruction makes part of that instruction.
                            if(fields.Count>0&&!fields.Peek().Judged)fields.Peek().Nested=true;
                            fields.Push(new());
                        }
                        else if(mark=="separate"&&fields.Count>0)fields.Peek().Judge();
                        else if(mark=="end"&&fields.Count>0)fields.Pop().Judge();
                    }
                    for(var index=0;index<reader.AttributeCount;index++)
                    {
                        reader.MoveToAttribute(index);
                        // An outside address may be reached only through a hyperlink's own relationship.
                        if(outside.Contains(reader.Value)&&!(hyperlink&&reader.LocalName=="id"))
                            throw Refuse("external_target","This file fetches or links to content outside itself other than a web or mail hyperlink.");
                        // A hyperlink goes where its relationship says; an action of its own is something else.
                        if(reader.LocalName is "src" or "href"&&reader.Value.AsSpan().IndexOfAny(':','\\','/')>=0||hyperlink&&reader.LocalName=="action"&&reader.Value.Length!=0)
                            throw Refuse("external_target","This file fetches or links to content outside itself other than a web or mail hyperlink.");
                    }
                    reader.MoveToElement();
                    if(reader.IsEmptyElement)break;
                    if(name is "instrText" or "delInstrText")texts.Push((reader.Depth,false,new()));
                    else if(name is "f" or "definedName"||name.Contains("formula",StringComparison.OrdinalIgnoreCase))texts.Push((reader.Depth,true,new()));
                    break;
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace when texts.Count>0:
                    var target=texts.Peek().Formula||fields.Count==0||fields.Peek().Judged?texts.Peek().Text:fields.Peek().Text;
                    if(target.Length+reader.Value.Length>(texts.Peek().Formula?8192:65536))
                        throw texts.Peek().Formula?Formula():Refuse("field","This file contains a field too long to be judged.");
                    target.Append(reader.Value);
                    break;
                case XmlNodeType.EndElement when texts.Count>0&&texts.Peek().Depth==reader.Depth:
                    var closed=texts.Pop();
                    if(closed.Formula)AdmitFormula(closed.Text.ToString());
                    // An instruction outside any begin mark is judged where it stands.
                    else if(fields.Count==0)AdmitField(closed.Text.ToString(),false);
                    break;
            }
        });
        foreach(var open in fields)open.Judge();
    }
}
