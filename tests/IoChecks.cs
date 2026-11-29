using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Xml;
using TiaPortalSourceBridge.Web;
using TiaPortalSourceBridge.Indexing;
internal static class IoChecks
{
    static int count;
    static void Check(bool ok, string name) { if (!ok) throw new Exception(name); count++; }
    static Dictionary<string, object> Map(object x) { return IndexJson.Map(x); }
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    static byte[] Request(WebServer server, HttpListener listener, string url, string path, string body, int expected, string origin = null)
    {
        Exception error = null;
        var thread = new Thread(() => { try { typeof(WebServer).GetMethod("ProcessRequest", Flags).Invoke(server, new object[] { listener.GetContext() }); } catch(Exception ex) { error = ex; } }) { IsBackground = true };
        thread.Start();
        var r = (HttpWebRequest)WebRequest.Create(url + path); r.Timeout = 5000;
        if (origin != null) r.Headers["Origin"] = origin;
        if (body != null) { r.Method = "POST"; r.ContentType = "application/json"; byte[] data = Encoding.UTF8.GetBytes(body); r.ContentLength = data.Length; using(var s = r.GetRequestStream()) s.Write(data, 0, data.Length); }
        HttpWebResponse response;
        try { response = (HttpWebResponse)r.GetResponse(); } catch(WebException ex) { response = (HttpWebResponse)ex.Response; if(response == null) throw; }
        byte[] bytes;
        using(response) using(var memory = new MemoryStream()) { Check((int)response.StatusCode == expected, path + " status"); response.GetResponseStream().CopyTo(memory); bytes = memory.ToArray(); }
        Check(thread.Join(5000) && error == null, "HTTP response completes"); return bytes;
    }
    static Dictionary<string, object> ReadJobJson(WebServer server, HttpListener listener, string url, string endpoint, string id)
    {
        var bytes = Request(server, listener, url, "/api/io/" + endpoint + "?id=" + id, null, 200);
        return IndexJson.Serializer().Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
    }
    static void VerifyProgressiveRead(WebServer server, HttpListener listener, string url, string root)
    {
        string dir = Path.Combine(root, "progressive"); Directory.CreateDirectory(dir);
        string project = Path.Combine(dir, "Fixture.ap17"); File.WriteAllText(project, "fixture");
        var store = new ProjectIndexStore(project, "V17");
        var entries = Enumerable.Range(0, 32).Select(i => IndexEntry.Create("plc.block", "PLC", "Group", "DB" + i, "DB", (100 + i).ToString())).ToList();
        entries.Add(IndexEntry.Create("plc.tags", "PLC", "IO", "Tags"));
        const string header = "<Document><Engineering version='V17'/>";
        string tags = header + "<SW.Tags.PlcTagTable><AttributeList><Name>Tags</Name></AttributeList><ObjectList>" +
            string.Concat(Enumerable.Range(0, 256).Select(i => "<SW.Tags.PlcTag><AttributeList><Name>Input" + i + "</Name><DataTypeName>Bool</DataTypeName><LogicalAddress>%I" + (i / 8) + "." + (i % 8) + "</LogicalAddress></AttributeList></SW.Tags.PlcTag>")) +
            "</ObjectList></SW.Tags.PlcTagTable></Document>";
        string members = string.Concat(Enumerable.Range(0, 24).Select(i => "<Member Name='Bit" + i + "' Datatype='Bool'/>"));
        store.BuildCatalog(w => entries);
        store.Hydrate(store.Load().objects, e => e.kind == "plc.tags" ? tags :
            header + "<SW.Blocks.GlobalDB><AttributeList><Name>" + e.name + "</Name><Number>" + e.number + "</Number><Interface><Sections><Section Name='Static'>" + members +
            "</Section></Sections></Interface></AttributeList></SW.Blocks.GlobalDB></Document>", 100, false, 60000);
        var jobs = (IDictionary)typeof(WebServer).GetField("ioJobs", Flags).GetValue(server);
        var jobType = typeof(WebServer).GetNestedType("IoJob", BindingFlags.NonPublic);
        Func<string, bool, object> create = (id, publish) => {
            var instance = Activator.CreateInstance(jobType, true);
            jobType.GetField("id").SetValue(instance, id); jobType.GetField("project").SetValue(instance, project);
            jobType.GetField("plc").SetValue(instance, "PLC"); jobType.GetField("cached").SetValue(instance, true);
            jobType.GetField("publishPoints").SetValue(instance, publish); jobs[id] = instance;
            return instance;
        };
        var read = typeof(WebServer).GetMethod("ReadIo", Flags);
        var task = create("progress", true);
        var initial = ReadJobJson(server, listener, url, "status", "progress");
        Check(!(bool)initial["data_available"] && (int)initial["data_version"] == 0, "no partial data during tag acquisition");
        IoSnapshot frozen = null;
        Action<string> inspect = message => {
            frozen = (IoSnapshot)jobType.GetField("preview").GetValue(task);
            var status = ReadJobJson(server, listener, url, "status", "progress");
            Check((string)status["state"] == "reading" && (bool)status["data_available"] && (int)status["data_version"] == 1 && (bool)status["references_pending"], "real cached job publishes tags before scanning blocks");
            var page = ReadJobJson(server, listener, url, "data", "progress&view=points&area=I&page=2");
            Check((int)page["data_version"] == 1 && (int)page["page"] == 2 && (int)page["total"] == 256, "preview is pageable and filterable");
            var first = IoTable.Maps(page, "rows").First();
            Check(first["reference_count"] == null && page["points_read_utc"] != null && page["read_completed_utc"] == null, "partial evidence and times are explicitly marked");
            Request(server, listener, url, "/api/io/references?id=progress&row=" + first["id"], null, 409);
            Request(server, listener, url, "/api/io/export?id=progress", null, 409);
            Request(server, listener, url, "/api/io/cylinder-blocks?id=progress", null, 409);
            Check(jobType.GetField("result").GetValue(task) == null, "preview is never a completed write baseline");
        };
        jobType.GetField("report").SetValue(task, inspect);
        read.Invoke(server, new[] {task});
        var final = ReadJobJson(server, listener, url, "data", "progress");
        var done = ReadJobJson(server, listener, url, "status", "progress");
        Check((int)done["data_version"] == 2 && !(bool)done["references_pending"] && (string)done["state"] == "completed" && done["read_completed_utc"] != null, "completion publishes final evidence and timestamp");
        Check((int)final["total_all"] == 1024 && frozen.rows.Count == 256 && jobType.GetField("preview").GetValue(task) == null, "in-flight readers retain stable preview after promotion");
        var result = (IoSnapshot)jobType.GetField("result").GetValue(task);
        var point = result.rows.First(r => r.id == frozen.rows[0].id); point.references.Add(new IoReference()); point.comment = "mutated final";
        Check(frozen.rows[0].references.Count == 0 && frozen.rows[0].comment != point.comment && frozen.points_read_utc == result.points_read_utc, "mutable working rows and reference lists never leak into preview");
        var broken = create("broken", true);
        jobType.GetField("report").SetValue(broken, (Action<string>)(message => { throw new IOException("fixture interruption"); }));
        try { read.Invoke(server, new[] {broken}); throw new Exception("expected fixture interruption"); }
        catch (TargetInvocationException ex) { Check(ex.InnerException is IOException, "fixture interrupted after publishing"); }
        var failed = ReadJobJson(server, listener, url, "status", "broken");
        Check((string)failed["state"] == "failed" && !(bool)failed["data_available"] && (int)failed["data_version"] == 0, "failed job revokes preview");
        Request(server, listener, url, "/api/io/data?id=broken", null, 409);

        if (Environment.GetEnvironmentVariable("TIA_IO_PREVIEW_BENCH") != "1") return;
        var old = new List<double>(); var early = new List<double>(); var full = new List<double>();
        for (int pass = 0; pass < 6; pass++) {
            foreach (bool publish in pass % 2 == 0 ? new[] {false, true} : new[] {true, false}) {
                var bench = create("bench", publish); var clock = System.Diagnostics.Stopwatch.StartNew();
                double firstPageMs = 0;
                jobType.GetField("report").SetValue(bench, (Action<string>)(message => firstPageMs = clock.Elapsed.TotalMilliseconds));
                read.Invoke(server, new[] {bench}); clock.Stop();
                if (pass == 0) continue; // Warm caches before comparing both publication policies.
                if (publish) { early.Add(firstPageMs); full.Add(clock.Elapsed.TotalMilliseconds); }
                else old.Add(clock.Elapsed.TotalMilliseconds);
            }
        }
        old.Sort(); early.Sort(); full.Sort();
        Console.WriteLine("I/O preview benchmark: local source cache, 256 native tags + 32 DBs x 24 Bool, median of 5; final-only first_available_ms={0:F1}; progressive first_available_ms={1:F1}, completed_ms={2:F1} (server publication, excludes browser polling).", old[2], early[2], full[2]);
    }

    static void VerifyByteMapping()
    {
        var fc = IndexEntry.Create("plc.block","PLC","Area/Station","Map","LAD","1");
        var db = IndexEntry.Create("plc.block","PLC","Data","Signals","DB","12");
        string fields = "<Member Name='Input' Datatype='Struct'><Member Name='Stop' Datatype='Bool'><Comment><Text>stop</Text></Comment></Member></Member><Member Name='Output' Datatype='Struct'><Member Name='Lamp' Datatype='Bool'/></Member>";
        string dbXml = "<Document><SW.Blocks.GlobalDB><AttributeList><Name>Signals</Name><Number>12</Number><MemoryLayout>Standard</MemoryLayout><Interface><Sections><Section Name='Static'>" + fields + "</Section></Sections></Interface></AttributeList></SW.Blocks.GlobalDB></Document>";
        Func<string,string,string> op = (name,access) => "<StlStatement><StlToken Text='" + name + "'/><Access Scope='" + (access.StartsWith("<Symbol") ? "GlobalVariable" : "Address") + "'>" + access + "</Access></StlStatement>";
        string input = "<Symbol><Component Name='InByte'/></Symbol>", output = "<Symbol><Component Name='OutByte'/></Symbol>";
        string db0 = "<Address Area='DB' Type='Byte' BlockNumber='12' BitOffset='0'/>", db2 = db0.Replace("Offset='0'", "Offset='16'");
        string xml = "<StatementList>" + op("L",input) + op("T",db0) + op("L",db2) + op("T",output) + "</StatementList>";
        Func<string,string,IoSnapshot> expand = (code,layout) => {
            var snap = new IoSnapshot();
            snap.rows.Add(new IoRow { id="i", name="InByte", data_type="Byte", address="%IB50", unit="", area="I" });
            snap.rows.Add(new IoRow { id="q", name="OutByte", data_type="Byte", address="%QB60", unit="", area="Q" });
            IoMapping.Expand(snap,new[] { fc,db },e => e == fc ? code : layout); return snap;
        };
        var rows = expand(xml,dbXml).rows.Where(r => r.mapping_fc != null).ToArray();
        Check(rows.Length == 2 && rows[0].address == "%I50.0" && rows[0].name == "Signals.Input.Stop" && rows[0].comment == "stop", "byte input to DB bool");
        Check(rows[1].address == "%Q60.0" && rows[1].name == "Signals.Output.Lamp" && rows[1].mapping_group == "Area/Station", "aligned DB output and project folder");
        Check(expand(xml,dbXml.Replace("Standard","Optimized")).rows.Count == 2, "no absolute layout inferred for optimized DB");
        Check(expand(xml.Replace("</StlStatement>","</StlStatement><StlStatement><StlToken Text='NOP'/></StlStatement>"),dbXml).rows.Count == 2,"no mapping across intervening instruction");
        Check(expand(xml,dbXml.Replace("Datatype='Struct'","Datatype='Unknown'")).rows.Count == 2, "unknown layout cannot generate points");
    }
    static void VerifyArrayDeclarations()
    {
        var db = IndexEntry.Create("plc.block","PLC","Station/Alarm","Flags","DB","12");
        string xml = "<Document><SW.Blocks.GlobalDB><AttributeList><Name>Flags</Name><Interface><Sections><Section Name='Static'><Member Name='Alarm' Datatype='Array[-1..0, 2..3] of Bool'><Subelement Path='-1,3'><Comment><Text>door open</Text></Comment></Subelement></Member><Member Name='Packed' Datatype='Array[20..21] of Byte'/><Member Name='Sub' Datatype='Struct'><Member Name='Ok' Datatype='Bool'/></Member></Section></Sections></Interface></AttributeList></SW.Blocks.GlobalDB></Document>";
        var snapshot = new IoSnapshot();
        IoDeclarations.Add(snapshot,new[] { db },e => xml);
        Check(snapshot.rows.Count == 21 && snapshot.rows.All(r => r.area=="DB" && r.group=="Station/Alarm" && r.address==""),"DB group and symbolic addresses");
        Check(snapshot.rows.Single(r => r.name=="Flags.Alarm[-1,3]").comment=="door open" && snapshot.rows.Any(r=>r.name=="Flags.Alarm[0,2]"),"two dimensional signed bounds and per-element comments");
        Check(snapshot.rows.Count(r => r.origin.Contains("Byte")) == 16 && snapshot.rows.Any(r=>r.name=="Flags.Packed[21].%X7"),"each packed byte contributes eight labelled bits");
        Check(snapshot.rows.Any(r=>r.name=="Flags.Sub.Ok") && snapshot.rows.Select(r=>r.id).Distinct().Count()==21,"struct Bool and distinct element identities");
    }
    static void VerifyCylinderAvailability()
    {
        var mapper=IndexEntry.Create("plc.block","PLC","Station/Mapping","Map","LAD","1");
        Func<string,string> access=name=>"<Access Scope='GlobalVariable'><Symbol><Component Name='"+name+"'/></Symbol></Access>";
        string db="<Access Scope='GlobalVariable'><Symbol><Component Name='Signals'/><Component Name='Spare'/></Symbol></Access>";
        string net="<FlgNet><Parts>"+db.Replace("<Access ","<Access UId='1' ")+access("OutputTag").Replace("<Access ","<Access UId='2' ")+"<Part Name='Contact' UId='3'/><Part Name='Coil' UId='4'/></Parts><Wires><Wire><Powerrail/><NameCon UId='3' Name='in'/></Wire><Wire><NameCon UId='3' Name='out'/><NameCon UId='4' Name='in'/></Wire><Wire><IdentCon UId='1'/><NameCon UId='3' Name='operand'/></Wire><Wire><IdentCon UId='2'/><NameCon UId='4' Name='operand'/></Wire></Wires></FlgNet>";
        string xml="<Document><SW.Blocks.FC><AttributeList><Name>Map</Name></AttributeList><ObjectList><SW.Blocks.CompileUnit><AttributeList><NetworkSource>"+net+"</NetworkSource></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FC></Document>";
        var snap=new IoSnapshot { cylinderBlocks=new[]{mapper},cylinderProgramsTotal=1,cylinderProgramsRead=1,tables_total=1,tables_read=1 };
        var point=new IoRow { id="q",unit="",name="OutputTag",address="%Q52.6",area="Q",data_type="Bool",group="Tags" };
        var alias=new IoRow { id="alias",unit="",name="OtherTag",address="%Q52.6",area="Q",data_type="Bool",group="Tags" };
        snap.rows.AddRange(new[]{point,alias,new IoRow {id="db",unit="",name="Signals.Spare",area="DB",data_type="Bool"}});
        var usage=new CylinderIoUsage(snap,e=>xml);
        Check(usage.Complete && usage.For(point).Availability=="unused","pure output mapping is not business usage");
        Check(usage.PreferredSymbol(point)=="Signals.Spare" && usage.Aliases(point).Contains("Signals.Spare"),"mapped DB symbol retained for generation and host boundary");
        Check(usage.For(point).Bank=="Station/Mapping" && usage.For(alias).Bank=="Station/Mapping","raw aliases inherit one stable mapping bank");
        string otherUse=xml.Replace("</ObjectList>",db+"</ObjectList>");
        var occupied=new CylinderIoUsage(snap,e=>otherUse);
        Check(occupied.For(point).Availability=="used" && occupied.For(alias).Availability=="used","DB member used elsewhere reserves all aliases of physical point");
        Check(occupied.For(point).Blocks.Contains("Map"),"logic in same mapping block remains business usage");
        var physicalUse=new CylinderIoUsage(snap,e=>xml.Replace("</ObjectList>",access("OtherTag")+"</ObjectList>"));
        Check(physicalUse.For(point).Availability=="used","physical alias reference reserves primary name");
        snap.rows.Add(new IoRow {id="byte",unit="",name="OutputByte",address="%QB52",area="Q",data_type="Byte"});
        var byteUse=new CylinderIoUsage(snap,e=>xml.Replace("</ObjectList>",access("OutputByte")+"</ObjectList>"));
        Check(byteUse.For(point).Availability=="used","byte reference reserves overlapping physical Bool");
        snap.cylinderProgramsTotal=2;
        Check(new CylinderIoUsage(snap,e=>xml).For(point).Availability=="unknown","incomplete executable program coverage cannot prove unused");
        Check(new CylinderIoUsage(snap,e=>otherUse).For(point).Availability=="used","known use is retained despite incomplete coverage");
        snap.cylinderProgramsTotal=1;
        string stl="<StatementList><StlStatement><StlToken Text='A'/>"+db+"</StlStatement><StlStatement><StlToken Text='='/ >"+access("OutputTag")+"</StlStatement></StatementList>";
        stl=stl.Replace("'/ >","'/>");
        Check(new CylinderIoUsage(snap,e=>xml.Replace(net,stl)).For(point).Availability=="unused","exact STL A/assignment output mapping is not business use");
        var conditioned=stl.Replace("<StatementList>","<StatementList><StlStatement><StlToken Text='A'/>"+access("Enable")+"</StlStatement>");
        Check(new CylinderIoUsage(snap,e=>xml.Replace(net,conditioned)).For(point).Availability=="used","conditioned STL assignment is not discarded as mapping");
        var storage=IndexEntry.Create("plc.block","PLC","Data","Signals","DB","12");
        snap.cylinderBlocks=new[]{mapper,storage};
        string storageXml="<Document><SW.Blocks.GlobalDB><AttributeList><Name>Signals</Name><Number>12</Number><MemoryLayout>Standard</MemoryLayout><Interface><Sections><Section Name='Static'><Member Name='Spare' Datatype='Bool'/></Section></Sections></Interface></AttributeList></SW.Blocks.GlobalDB></Document>";
        string absolute="<Access Scope='Address'><Address Area='DB' Type='Byte' BlockNumber='12' BitOffset='0'/></Access>";
        var absoluteUse=new CylinderIoUsage(snap,e=>e==storage?storageXml:xml.Replace("</ObjectList>",absolute+"</ObjectList>"));
        Check(absoluteUse.For(point).Availability=="used","absolute DB byte use overlaps direct mapped Bool output");
    }
    static int Main(string[] args)
    {
        VerifyCylinderAvailability();
        string root = Path.Combine(Path.GetTempPath(), "tia-io-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try {
            VerifyByteMapping();
            VerifyArrayDeclarations();
            string xml = "<Document><SW.Tags.PlcTagTable><ObjectList><SW.Tags.PlcTag><AttributeList><Name>Motor1</Name><DataTypeName>Bool</DataTypeName><LogicalAddress>%I10.2</LogicalAddress></AttributeList><ObjectList><MultilingualText CompositionName='Comment'><ObjectList><MultilingualTextItem><AttributeList><Culture>zh-CN</Culture><Text>启动 &amp; 复位</Text></AttributeList></MultilingualTextItem></ObjectList></MultilingualText></ObjectList></SW.Tags.PlcTag><SW.Tags.PlcUserConstant><AttributeList><Name>Limit</Name><DataTypeName>Int</DataTypeName><Value>10</Value></AttributeList></SW.Tags.PlcUserConstant></ObjectList></SW.Tags.PlcTagTable></Document>";
            var rows = IoTable.Parse(xml, "默认变量表", "", "").ToList();
            Check(rows.Count == 2 && rows[0].area == "I" && rows[1].area == "CONST", "tags and constants");
            Check(rows[0].comment.Contains("启动 & 复位"), "multilingual comment");
            Check(IoTable.Address("%E10.2") == "I10.2" && IoTable.Address("%AW12") == "QW12", "localized addresses");
            Check(IoTable.SortAddress(new IoRow { address = "%I2.0" }) < IoTable.SortAddress(rows[0]), "numeric address order");
            Check(IoTable.Filter(rows, "IO", "", "").Count() == 1, "I/Q filter");
            Check(IoTable.Filter(rows, "ALL", "启动", "").Count() == 1, "comment search");
            bool rejected = false; try { IoTable.Parse("<!DOCTYPE x [<!ENTITY e SYSTEM 'file:///missing'>]><x>&e;</x>", "", "", "").ToArray(); } catch(XmlException) { rejected = true; }
            Check(rejected, "DTD prohibited");
            var snapshot = new IoSnapshot { project_path = Path.Combine(root,"A.ap17"), plc_name = "PLC1", tables_read = 1, tables_total = 2,
                read_started_utc = DateTime.UtcNow.ToString("o"), read_completed_utc = DateTime.UtcNow.ToString("o"), rows = rows };
            var refs = Map(new { total = 3, ready = 2, errors = new[] { new { name = "Missing", state = "error", error = "export failed" } }, references = new[] {
                new { block="A", group="Main", unit="", target="\"Motor1\"", access="reads", location="network 1", evidence="native", state="ready" },
                new { block="B", group="Main", unit="", target="Motor10", access="reads", location="network 2", evidence="native", state="ready" },
                new { block="C", group="Main", unit="Unit1", target="Motor1", access="writes", location="network 1", evidence="native", state="ready" },
                new { block="D", group="Main", unit="", target="Motor1", access="reads", location="network 1", evidence="scope=LocalVariable", state="ready" },
                new { block="E", group="Main", unit="", target="%I10.2", access="writes", location="network 3", evidence="native", state="stale" }
            }});
            IoTable.AttachIndex(snapshot, refs);
            Check(rows[0].references.Count == 2, "exact symbol/address, unit and local scope isolation");
            Check(snapshot.warnings.Count == 1 && rows[0].references[1].state == "stale", "partial/stale evidence visible");
            var special = new IoSnapshot { rows = new List<IoRow> { new IoRow { name = "Motor start", address = "", unit = "" } } };
            IoTable.AttachIndex(special, Map(new { references = new[] { new { target = "\"Motor start\"", unit = "", evidence = "scope=GlobalVariable" } } }));
            Check(special.rows[0].references.Count == 1, "quoted tag name with spaces");
            var native = Map(new { truncated=true, items=new[] { new { name="Motor1", address="%I10.2", references=new[] { new { name="OfficialBlock", path="Main", locations=new[] { new { access="Read", reference_location="Network 8", referenced_as_name="Motor1" } } } } } } });
            IoTable.AttachNative(snapshot, native, "", "默认变量表", "");
            Check(rows[0].references.Count == 3 && snapshot.warnings.Count == 2, "native nesting and truncation");
            IoTable.AttachNative(snapshot, Map(new { items = native["items"] }), "", "OtherTable", "");
            Check(rows[0].references.Count == 3, "native references cannot cross tag tables");
            rows[0].comment = "=HYPERLINK(\"https://example.invalid\")\n中文 & < >";
            byte[] workbook = IoWorkbook.Create(snapshot, rows.ToArray());
            File.WriteAllBytes(args[0], workbook);
            using(var archive = new ZipArchive(new MemoryStream(workbook), ZipArchiveMode.Read)) {
                foreach (var entry in archive.Entries) {
                    var part = new XmlDocument(); using (var stream = entry.Open()) part.Load(stream);
                    Check(part.DocumentElement != null, "valid XML package part: " + entry.FullName);
                }
                Check(archive.GetEntry("xl/worksheets/sheet3.xml") != null, "three worksheet package");
                var doc = new XmlDocument(); using(var s = archive.GetEntry("xl/worksheets/sheet1.xml").Open()) doc.Load(s);
                Check(doc.SelectNodes("//*[local-name()='f']").Count == 0, "no formulas from comments");
                Check(doc.SelectSingleNode("//*[local-name()='c' and @r='E2']").Attributes["t"].Value == "inlineStr", "formula-like comment is text");
                Check(doc.SelectSingleNode("//*[local-name()='c' and @r='E2']").InnerText == rows[0].comment, "Excel text roundtrip");
            }
            // The real index must exclude another PLC with a similar name.
            var store = new ProjectIndexStore(snapshot.project_path, "V17");
            store.BuildCatalog(w => new List<IndexEntry> { IndexEntry.Create("plc.block","PLC1","","A"), IndexEntry.Create("plc.block","PLC10","","B") });
            Check(Convert.ToInt32(Map(store.IoReferenceSnapshot("PLC1"))["total"]) == 1, "index exact PLC scope");
            store.Hydrate(store.Load().objects, e => xml, 100, false);
            int rereads = 0;
            store.RefreshIoContent("PLC1");
            store.Hydrate(store.Load().objects, e => { rereads++; return xml; }, 100, false);
            Check(rereads == 1, "refresh rereads selected PLC even without changed metadata");
            string config = Path.Combine(root,"config.json"); File.WriteAllText(config, IndexJson.Serializer().Serialize(new { tiaPortalVersion="V17", projectPath=snapshot.project_path, sourceDirectory=root })); File.WriteAllText(snapshot.project_path,"fixture");
            var probe = new TcpListener(IPAddress.Loopback,0); probe.Start(); int port=((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            var server=new WebServer(config,port); var listener=(HttpListener)typeof(WebServer).GetField("_listener",Flags).GetValue(server); listener.Start();
            try {
                string url="http://127.0.0.1:"+port;
                VerifyProgressiveRead(server,listener,url,root);
                Request(server,listener,url,"/api/io/read","{}",409);
                Request(server,listener,url,"/api/io/read","{}",403,"https://foreign.example");
                Request(server,listener,url,"/api/io/export?id=unknown",null,404);
                var jobType=typeof(WebServer).GetNestedType("IoJob",BindingFlags.NonPublic); var job=Activator.CreateInstance(jobType,true);
                jobType.GetField("id").SetValue(job,"fixture"); jobType.GetField("state").SetValue(job,"completed"); jobType.GetField("result").SetValue(job,snapshot);
                ((IDictionary)typeof(WebServer).GetField("ioJobs",Flags).GetValue(server)).Add("fixture",job);
                var data=IndexJson.Serializer().Deserialize<Dictionary<string,object>>(Encoding.UTF8.GetString(Request(server,listener,url,"/api/io/data?id=fixture&area=CONST",null,200)));
                Check(Convert.ToInt32(data["total"])==1 && Convert.ToString(data["plc_name"])=="PLC1", "snapshot target and filter");
                Request(server,listener,url,"/api/io/references?id=fixture&row="+rows[0].id,null,200);
                var exported=Request(server,listener,url,"/api/io/export?id=fixture&area=CONST",null,200);
                using(var zip=new ZipArchive(new MemoryStream(exported),ZipArchiveMode.Read)) { var doc=new XmlDocument();using(var s=zip.GetEntry("xl/worksheets/sheet1.xml").Open())doc.Load(s);Check(doc.SelectNodes("//*[local-name()='row']").Count==2,"export uses full filter"); }
                var guard=(ActionTarget)typeof(WebServer).GetField("actionTargets",Flags).GetValue(server);
                var lanes=(Dictionary<string,ActionProgress>)typeof(ActionRunner).GetField("_lanes",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
                lanes["tia"]=new ActionProgress {status="running"};
                try { Request(server,listener,url,"/api/io/read",IndexJson.Serializer().Serialize(new {project_path=snapshot.project_path,plc_name="PLC1",target_token=guard.Sign(snapshot.project_path,"PLC1")}),409); }
                finally { lanes.Clear(); }
            } finally { listener.Close(); }
            Console.WriteLine("PASS: "+count+" I/O checks (parsing, scoped references, workbook, HTTP, busy target; no TIA writes).");return 0;
        } catch(Exception ex) { Console.Error.WriteLine(ex);return 1; }
        // Temporary fixtures contain no engineering data and are retained for diagnosis.
    }
}
