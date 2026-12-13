using System;
using System.Linq;
using System.IO;
using System.Reflection;
using TiaPortalSourceBridge.Alarms;
using System.Collections.Generic;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Openness;

internal static class HmiGuardChecks
{
    static int count;
    static void Check(bool value, string name) { if (!value) throw new Exception(name); count++; }
    static string Table(string type, string symbol = "DB.Code")
    {
        return "<Document><Engineering version='V17'/><Hmi.Tag.TagTable ID='0'><AttributeList><Name>T</Name></AttributeList><ObjectList><Hmi.Tag.Tag ID='1'><AttributeList><Name>Barcode</Name><Length>48</Length><AddressAccessMode>Symbolic</AddressAccessMode></AttributeList><LinkList><DataType><Name>" + type + "</Name></DataType><HmiDataType><Name>" + type + "</Name></HmiDataType><Connection><Name>Integrated1</Name></Connection><ControllerTag><Name>" + symbol + "</Name></ControllerTag></LinkList></Hmi.Tag.Tag></ObjectList></Hmi.Tag.TagTable></Document>";
    }
    static void Reject(Action action, string name) { bool rejected = false; try { action(); } catch (ArgumentException) { rejected = true; } Check(rejected, name); }
    private static void CheckCliManifest()
    {
        var candidates = new[] {new CachedBlockEntry {Name="Same", GroupPath="LineA"},
            new CachedBlockEntry {Name="Same", GroupPath="LineB"}};
        var index = PlcManifestVerification.GroupIndex(candidates, item => item.GroupPath == "LineA" ? "U1" : "U2");
        var block = new ManifestEntry {Kind="Block", Format="XML", Name="Same", GroupPath="LineB"};
        Check(PlcManifestVerification.HasExactTarget(index,block,"u2"),"exact software unit and group");
        Check(!PlcManifestVerification.HasExactTarget(index,block,""),"default scope cannot use a unit object");
        bool wrong = false;
        try { PlcManifestVerification.HasExactTarget(index,block,"U1"); } catch (InvalidDataException) { wrong=true; }
        Check(wrong,"reject wrong group for same block name");
        var backup = new BackupRecord { UnitName="U2" };
        backup.CheckUnit("u2");
        wrong=false;
        try { backup.CheckUnit("U1"); } catch (InvalidOperationException) { wrong=true; }
        Check(wrong,"unit-bound before-image cannot restore into another software unit");
        string nvt = "<Document><SW.Types.PlcNamedValueType><AttributeList><Name>T</Name><Value>7</Value></AttributeList></SW.Types.PlcNamedValueType></Document>";
        Check(PlcManifestVerification.MatchesXml(nvt,nvt) && !PlcManifestVerification.MatchesXml(nvt,nvt.Replace(">7<",">8<")),"retain unknown type payload for readback");
        var table = new ManifestEntry { Kind="HmiTagTable", Name="T", Format="XML" };
        HmiImporter.ValidateManifestObject(table, Table("Bool"), null);
        bool rejected = false;
        try { HmiImporter.ValidateManifestObject(table, Table("Bool").Replace("<Name>T</Name>","<Name>Other</Name>"), null); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected,"manifest cannot change a different HMI object");
        var tag = new ManifestEntry { Kind="HmiTag", Name="Barcode", Format="XML", GroupPath="Station/T" };
        string tagXml = "<Document>" + HmiValidation.Tags(Table("Bool"))[0].OuterXml + "</Document>";
        HmiImporter.ValidateManifestObject(tag,tagXml,null);
        Check(!HmiXmlIdentity.Equal(tagXml,tagXml.Replace("DB.Code","DB.Other")),"single-tag fallback preserves binding evidence");
        var system = new ManifestEntry { Kind="HmiScreenGlobalElements", Name="ScreenGlobalElements", Format="XML" };
        string systemXml = "<Document><Hmi.Screen.GlobalElements ID='1'/></Document>";
        HmiImporter.ValidateManifestObject(system,systemXml,systemXml);
        rejected = false;
        try { HmiImporter.ValidateManifestObject(system, systemXml, Table("Bool")); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected,"global screen backup must match actual system object type");
        var slidein = new ManifestEntry{ Kind="HmiScreenSlidein", Name="Left", Format="XML" };
        HmiImporter.ValidateManifestObject(slidein,"<Document><Hmi.Screen.ScreenSlidein><AttributeList><SlideinType>Left</SlideinType></AttributeList></Hmi.Screen.ScreenSlidein></Document>",null);
        Check(true,"slide-in identity follows exporter fallback");
        rejected = false;
        try { HmiImporter.ValidateManifestObject(table, Table("Bool").Replace("</Document>","<Hmi.Tag.TagTable/></Document>"),null); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected,"HMI manifest rejects multi-object XML before backup/write");
    }
    sealed class TestAlarmUi : IAlarmUiBridge
    {
        internal int Exports;
        internal bool SawBusy;
        public void Export(string project, string hmi, int pid, string file, int timeout)
        {
            Exports++;
            SawBusy = ProjectOperationGuard.Inspect(project).Busy;
            throw new InvalidOperationException("fixture stopped before import");
        }
        public void Import(string project, string hmi, int pid, string file, int timeout)
        { throw new Exception("fixture import cannot be reached"); }
    }

    private static void CheckAlarmGuard()
    {
        var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"bridge-alarm-test-"+Guid.NewGuid().ToString("N")));
        var prior = Console.Out;
        string project = Path.Combine(temp.FullName, "Test.ap17");
        string receipts = ProjectOperationGuard.StorageDirectory(project);
        try
        {
            using(var server = new McpServer(Path.Combine(temp.FullName,"mcp-config.json")))
            {
                var fake = new TestAlarmUi();
                typeof(McpServer).GetField("alarmUi",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(server,fake);
                var method = typeof(McpServer).GetMethod("CallGuardedAlarmTool",BindingFlags.Instance|BindingFlags.NonPublic);
                var request = new Dictionary<string,object>{{"project_path",project},{"hmi_name","fixture"},{"dry_run",false},{"confirm",true}};
                Func<bool> refused = () => {
                    try { method.Invoke(server,new object[]{"tia_write_hmi_alarms",request}); return false; }
                    catch(TargetInvocationException) { return true; }
                };
                using(var held = ProjectOperationGuard.Enter(project,"other fixture","",true))
                {
                    Check(refused() && fake.Exports == 0,"concurrent project blocks alarm UI before opening it");
                    held.Complete(false);
                }
                Check(refused() && fake.Exports == 1 && fake.SawBusy, "alarm UI owns the shared engineering receipt");
                Check(!ProjectOperationGuard.Inspect(project).Unresolved, "failed fixture export released its pre-write lease");
            }
        }
        finally
        {
            Console.SetOut(prior);
            if(Directory.Exists(receipts)) Directory.Delete(receipts,true);
            temp.Delete(true);
        }
    }

    static int Main(string[] args)
    {
        string expected = Table("String");
        Check(HmiValidation.Validate(expected).Count == 0, "explicit typed XML structurally valid");
        Check(HmiValidation.Compare(expected, Table("Int")).Length == 2, "compile-success/default-Int regression detected");
        Check(HmiValidation.Compare(Table("UDInt"), Table("Int")).Length == 2, "UDInt coercion detected");
        Check(HmiValidation.Compare(Table("Bool"), Table("Int")).Length == 2, "Bool coercion detected");
        Check(HmiValidation.Compare(expected, Table("String", "DB.Other")).Length == 1, "PLC symbol change detected");
        Check(HmiValidation.Compare(expected, expected.Replace("<Name>Integrated1</Name>", "<Name>Wrong</Name>")).Length == 1, "connection change detected");
        Check(HmiValidation.Compare(expected, expected.Replace("<Length>48</Length>", "<Length>2</Length>")).Length == 1, "string truncation detected");
        Check(HmiValidation.Compare(expected, expected.Replace("ID='1'", "ID='FA'").Replace("><", ">\n  <")).Length == 0, "renumbering and indentation ignored");
        Check(HmiValidation.Validate(expected.Replace("<DataType><Name>String</Name></DataType>", "")).Any(e => e.Contains("explicit_type_required")), "missing type rejected");
        Check(HmiValidation.Validate(expected.Replace("ControllerTag", "PlcTag")).Any(e => e.Contains("invalid_symbol_link")), "wrong PLC link rejected");
        Check(HmiValidation.Validate(expected.Replace("<Length>48</Length>", "")).Any(e => e.Contains("string_length_required")), "missing string length rejected");
        string screen = "<Document><Hmi.Screen.Screen><AttributeList><Name>S</Name></AttributeList><ObjectList><Hmi.Screen.IOField><AttributeList><ObjectName>BarcodeField</ObjectName></AttributeList><ObjectList><Hmi.Dynamic.TagConnectionDynamic><LinkList><Tag><Name>Barcode</Name></Tag></LinkList></Hmi.Dynamic.TagConnectionDynamic></ObjectList></Hmi.Screen.IOField></ObjectList></Hmi.Screen.Screen></Document>";
        Check(HmiValidation.Compare(screen, screen.Replace("<Name>Barcode</Name>", "<Name>Wrong</Name>")).Length == 1, "screen binding change detected");
        Check(HmiValidation.Compare(screen, screen.Replace("<Tag><Name>Barcode</Name></Tag>", "")).Length == 1, "screen binding loss detected");
        string model = "{\"tag_tables\":[{\"name\":\"T\",\"tags\":[{\"name\":\"B\",\"data_type\":\"Bool\",\"connection\":\"C\",\"plc_tag\":\"DB.B\"}]}]}";
        var generated = HmiModelBuilder.Generate(model, "V17", args[0]);
        Check(generated[0].xml.Contains("ControllerTag") && !generated[0].xml.Contains("<PlcTag"), "generator emits native symbol link");
        Reject(() => HmiModelBuilder.Generate(model.Replace("\"data_type\":\"Bool\",", ""), "V17", args[0]), "generator requires explicit type");
        Reject(() => HmiModelBuilder.Generate(model.Replace("Bool", "String"), "V17", args[0]), "generator requires explicit string length");
        string json = new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(new[] { new { kind = "tag_tables", xml = expected }, new { kind = "tag_tables", xml = expected } });
        Reject(() => HmiOperations.ParseDocuments(json, "V17"), "whole batch duplicate identity rejected");
        Check(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(HmiOperations.Coverage()).Contains("integrated_connections"), "coverage explicitly excludes integrated connections");
        var issues = new List<string>(); var warnings = new List<string>();
        var existing = new Dictionary<string, string> { { "T", Table("Bool") } };
        Action<string, string, string> issue = (code, name, detail) => issues.Add(code);
        HmiValidation.CheckTagEvidence(new[] { new HmiDocument { kind = "tag_tables", name = "T", xml = expected } }, existing, issue, warnings);
        Check(issues.Contains("type_unverified"), "unwitnessed String type blocked before import");
        issues.Clear();
        HmiValidation.CheckTagEvidence(new[] { new HmiDocument { kind = "tag_tables", name = "T", xml = Table("Bool", "DB.New") } }, existing, issue, warnings);
        Check(issues.Contains("plc_binding_unverified"), "new PLC binding blocked before import");
        issues.Clear();
        HmiValidation.CheckTagEvidence(new[] { new HmiDocument { kind = "tag_tables", name = "T2", xml = Table("Bool") } }, existing, issue, warnings);
        Check(issues.Contains("tag_name_conflict"), "cross-table name conflict blocked before import");
        issues.Clear();
        HmiValidation.CheckTagEvidence(new[] { new HmiDocument { kind = "tag_tables", name = "T", xml = Table("Bool") } }, existing, issue, warnings);
        Check(issues.Count == 0 && warnings.Count > 0, "preserved native binding reports PLC-end validation limitation");
        string members = "<ObjectList><Hmi.Tag.TagStructureMember CompositionName='Members'><AttributeList><Name>State</Name><LogicalAddress>%DB1.DBX2.0</LogicalAddress></AttributeList><ObjectList><Hmi.Tag.TagStructureMember CompositionName='Members'><AttributeList><Name>Ready</Name></AttributeList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.TagStructureMember></ObjectList>";
        string structure = Table("Bool").Replace("<Name>Barcode</Name>", "<Name>RFID/A.B{2}</Name>").Replace("</Hmi.Tag.Tag>", members + "</Hmi.Tag.Tag>");
        var paths = HmiValidation.TagPaths(structure).Select(p => p.Key).ToArray();
        Check(paths.Contains("RFID/A.B{2}.State.Ready") && paths.Contains("RFID/A.B{2}.State"), "nested paths preserve literal punctuation in root names");
        Check(!paths.Contains("RFID/A.B{2}.State.Readyy"), "member prefix never accepts misspelled member");
        Check(HmiValidation.Validate(structure).Count == 0, "members inherit type and need no fabricated explicit type");
        Check(HmiValidation.Compare(structure, structure.Replace(members, "")).Length > 0, "removed members fail readback");
        Check(HmiValidation.Compare(structure, structure.Replace("%DB1.DBX2.0", "%DB1.DBX3.0")).Length == 1, "member address drift detected");
        Check(HmiValidation.Validate(structure.Replace(members, members.Replace("</ObjectList></Hmi.Tag.TagStructureMember>", "</ObjectList></Hmi.Tag.TagStructureMember><Hmi.Tag.TagStructureMember><AttributeList><Name>State</Name></AttributeList></Hmi.Tag.TagStructureMember>"))).Any(e=>e.Contains("tag_path_conflict")), "ambiguous member paths rejected");
        issues.Clear();
        HmiValidation.CheckTagEvidence(new[] { new HmiDocument { kind="tag_tables", name="T", xml=structure.Replace("%DB1.DBX2.0", "%DB1.DBX3.0") } }, new Dictionary<string,string>{{"T",structure}}, issue, warnings);
        Check(issues.Contains("plc_binding_unverified"), "unchanged root binding cannot hide altered member binding");
        string internalTag = Table("Bool").Replace("<Connection><Name>Integrated1</Name></Connection>", "").Replace("<ControllerTag><Name>DB.Code</Name></ControllerTag>", "");
        Check(HmiValidation.Validate(internalTag).Count == 0, "internal symbolic-mode tag needs no fake PLC connection");
        string db = "<Document><SW.Blocks.GlobalDB><AttributeList><Name>DB</Name><Number>1</Number><MemoryLayout>Standard</MemoryLayout><Interface><Sections xmlns='urn:interface'><Section Name='Static'><Member Name='Command' Datatype='Struct'><Member Name='Recipe' Datatype='Byte'/><Member Name='Start' Datatype='Bool'/></Member><Member Name='Status' Datatype='Struct'><Member Name='NG' Datatype='Bool'/><Member Name='OK' Datatype='Bool'/><Member Name='Running' Datatype='Bool'/><Member Name='Ended' Datatype='Bool'/><Member Name='Fault' Datatype='Bool'/><Member Name='Value' Datatype='Real'/></Member></Section></Sections></Interface></AttributeList></SW.Blocks.GlobalDB></Document>";
        var layout = HmiPlcBindingValidation.ReadLayout(db);
        Check(layout.Bits == 64 && layout.Fields.Single(f=>f.Name=="DB.Status.Ended").Bit == 19, "standard structs pack Bool and align Real to word boundaries");
        Func<string,string,string> absolute = (type,address) => Table(type).Replace("Symbolic", "Absolute").Replace("<Name>Barcode</Name>", "<Name>Barcode</Name><LogicalAddress>"+address+"</LogicalAddress>").Replace("<ControllerTag><Name>DB.Code</Name></ControllerTag>", "");
        Func<string,string,string> verify = (type,address) => HmiPlcBindingValidation.Check(HmiValidation.Tags(absolute(type,address))[0],layout);
        Check(verify("Bool","%DB1.DBX2.3") == null, "existing Bool member accepts new HMI binding");
        Check(verify("Word","%DB1.DBW2") == null, "packed Bool alarm word accepted within declared DB");
        Check(verify("Bool","%DB1.DBX2.6") != null, "padding is not a Bool member");
        Check(verify("Real","%DB1.DBD2") != null, "wrongly aligned Real rejected");
        Check(verify("Word","%DB1.DBW8") != null, "out of bounds word rejected");
        Check(verify("Bool","%DB2.DBX2.3") != null, "wrong DB number rejected");
        Check(verify("Bool","%DB1.DBW2") != null, "type and address width mismatch rejected");
        Check(HmiPlcBindingValidation.Check(HmiValidation.Tags(absolute("Bool","%DB1.DBX2.3"))[0],HmiPlcBindingValidation.ReadLayout(db.Replace("Standard","Optimized"))) != null, "optimized DB offsets never inferred");
        Check(HmiPlcBindingValidation.Check(HmiValidation.Tags(Table("Bool","DB.Status.Ended"))[0],layout) == null, "symbolic path and type verified");
        Check(HmiPlcBindingValidation.Check(HmiValidation.Tags(Table("Int","DB.Status.Ended"))[0],layout) != null, "symbolic type mismatch rejected");
        string hiddenDb=db.Replace("<Member Name='Ended' Datatype='Bool'/>","<Member Name='Ended' Datatype='Bool'><AttributeList><BooleanAttribute Name='ExternalAccessible'>false</BooleanAttribute></AttributeList></Member>");
        Check(HmiPlcBindingValidation.Check(HmiValidation.Tags(absolute("Word","%DB1.DBW2"))[0],HmiPlcBindingValidation.ReadLayout(hiddenDb)) != null, "alarm word cannot span hidden PLC member");
        bool unsupported=false; try { HmiPlcBindingValidation.ReadLayout(db.Replace("Datatype='Real'","Datatype='UnknownUDT'")); } catch(InvalidOperationException) { unsupported=true; }
        Check(unsupported,"unknown UDT layout is blocked, never guessed");
        issues.Clear();
        HmiValidation.CheckTagEvidence(new[]{new HmiDocument{kind="tag_tables",name="T",xml=absolute("Bool","%DB1.DBX2.3")}}, existing, issue, warnings, t=>HmiPlcBindingValidation.Check(t,layout));
        Check(issues.Count==0,"verified live PLC binding can pass evidence check");
        issues.Clear();
        HmiValidation.CheckTagEvidence(new[]{new HmiDocument{kind="tag_tables",name="T",xml=absolute("Bool","%DB1.DBX2.6")}}, existing, issue, warnings, t=>HmiPlcBindingValidation.Check(t,layout));
        Check(issues.Contains("plc_binding_unverified"),"failed resolver evidence remains blocked");
        string body = "<Member Name='Axes' Datatype='Array[1..2] of Struct'><Member Name='Values' Datatype='Array[0..3] of Real'/><Member Name='Ctrl' Datatype='&quot;Control&quot;'/></Member>";
        string typeDefinition = "<Document><SW.Types.PlcStruct><AttributeList><Name>Control</Name><Interface><Sections><Section Name='None'><Member Name='Enabled' Datatype='Bool'/></Section></Sections></Interface></AttributeList></SW.Types.PlcStruct></Document>";
        string complexDb = db.Substring(0, db.IndexOf("<Member")) + body + db.Substring(db.IndexOf("</Section>"));
        int loads = 0;
        var complex = HmiPlcBindingValidation.ReadLayout(complexDb, n => { loads++; return typeDefinition; });
        Check(loads == 1 && complex.Fields.Single(f=>f.Name=="DB.Axes[2].Ctrl.Enabled").Bit == 272, "resolved UDT array stride and per-layout type cache");
        string arr = Table("Array [0..3] of Real", "DB.Axes[1].Values").Replace("<Length>48", "<Length>16");
        Func<string,string> validateTag = xml => HmiPlcBindingValidation.Check(HmiValidation.Tags(xml)[0],complex);
        Check(validateTag(arr)==null && validateTag(arr.Replace("[0..3]","[1..4]"))!=null, "array type includes exact native bounds");
        Check(validateTag(arr.Replace("<Length>16","<Length>12"))!=null && validateTag(arr.Replace("Axes[1]","Axes[0]"))!=null, "array byte length and enclosing struct index checked");
        var tags = HmiValidation.TagPaths(arr).ToDictionary(x=>x.Key,x=>x.Value,StringComparer.OrdinalIgnoreCase);
        Check(HmiValidation.ScreenTagExists(tags,"Barcode[0]") && HmiValidation.ScreenTagExists(tags,"Barcode[3]"), "screen array endpoints resolve");
        Check(!HmiValidation.ScreenTagExists(tags,"Barcode[-1]") && !HmiValidation.ScreenTagExists(tags,"Barcode[4]") && !HmiValidation.ScreenTagExists(tags,"Barcode[x]"), "screen out-of-range and dynamic references blocked");
        var scalarPaths = HmiValidation.TagPaths(Table("Int")).ToDictionary(x=>x.Key,x=>x.Value);
        Check(!HmiValidation.ScreenTagExists(scalarPaths,"Barcode[0]"), "scalar has no index");
        string ctrl = Table("Control","DB.Axes[2].Ctrl").Replace("</Hmi.Tag.Tag>", "<ObjectList><Hmi.Tag.TagStructureMember><AttributeList><Name>Enabled</Name></AttributeList></Hmi.Tag.TagStructureMember></ObjectList></Hmi.Tag.Tag>");
        Check(validateTag(ctrl)==null && validateTag(ctrl.Replace("Enabled","Other"))!=null && validateTag(Table("Control","DB.Axes[2].Ctrl"))!=null, "UDT member tree is complete and matches target");
        string embedded = complexDb.Replace("Datatype='&quot;Control&quot;'/>","Datatype='&quot;Control&quot;'><Sections><Section Name='None'><Member Name='Enabled' Datatype='Bool'/></Section></Sections></Member>");
        Check(HmiPlcBindingValidation.Check(HmiValidation.Tags(ctrl)[0],HmiPlcBindingValidation.ReadLayout(embedded))==null,"inline PLC UDT evidence");
        foreach (string candidate in new[] {arr,ctrl})
        {
            issues.Clear();
            HmiValidation.CheckTagEvidence(new[]{new HmiDocument{kind="tag_tables",name="T",xml=candidate}},existing,issue,warnings,t=>HmiPlcBindingValidation.Check(t,complex));
            Check(issues.Count==0,"previously unseen native type passes with matching live PLC evidence");
            issues.Clear();
            HmiValidation.CheckTagEvidence(new[]{new HmiDocument{kind="tag_tables",name="T",xml=candidate}},existing,issue,warnings);
            Check(issues.Contains("type_unverified"),"previously unseen type blocked without PLC evidence");
        }
        issues.Clear();
        HmiValidation.CheckTagEvidence(new[]{new HmiDocument{kind="tag_tables",name="T",xml=arr.Replace("<HmiDataType><Name>Array [0..3] of Real","<HmiDataType><Name>Array [0..3] of Int")}},existing,issue,warnings,t=>HmiPlcBindingValidation.Check(t,complex));
        Check(issues.Contains("type_unverified"),"PLC declaration cannot authorize an unrelated HMI type");
        string chars = db.Replace("Datatype='Real'","Datatype='Array[1..30] of Char'");
        var charLayout = HmiPlcBindingValidation.ReadLayout(chars);
        Check(HmiPlcBindingValidation.Check(HmiValidation.Tags(absolute("String","%DB1.DBX4.0"))[0],charLayout).Contains("String"),"Char buffer cannot serve as S7 String");
        Check(!HmiPlcBindingValidation.AllowsLiveType(HmiValidation.Tags(Table("DInt"))[0]) &&
            HmiPlcBindingValidation.AllowsLiveType(HmiValidation.Tags(Table("DInt").Replace("<Length>48","<Length>4"))[0]),"new scalar type requires matching native length");
        string iface = "<Interface><Sections><Section Name='Static'><Member Name='Edit' Datatype='String[30]'/></Section></Sections></Interface>";
        string idbXml = "<SW.Blocks.InstanceDB><AttributeList><Name>IDB</Name><InstanceOfType>FB</InstanceOfType><InstanceOfName>Press</InstanceOfName>"+iface+"</AttributeList></SW.Blocks.InstanceDB>";
        string ownerXml = "<SW.Blocks.FB><AttributeList><Name>Press</Name>"+iface+"</AttributeList></SW.Blocks.FB>";
        string textTag = Table("String","IDB.Edit").Replace("<Length>48","<Length>30").Replace("<HmiDataType><Name>String","<HmiDataType><Name>WString");
        Func<string,string,string,string> inst = (t,d,f) => HmiPlcBindingValidation.CheckInstanceString(HmiValidation.Tags(t)[0],HmiValidation.Parse(d).DocumentElement,HmiValidation.Parse(f).DocumentElement);
        Check(inst(textTag,idbXml,ownerXml)==null,"matching live IDB and FB bounded string");
        Check(inst(textTag,idbXml,ownerXml.Replace("String[30]","String[29]"))!=null && inst(textTag,idbXml.Replace("Press","Other"),ownerXml)!=null,"instance owner and length verified");
        Check(inst(textTag,idbXml.Replace("String[30]","Array[1..30] of Char"),ownerXml)!=null && inst(textTag.Replace("Symbolic","Absolute"),idbXml,ownerXml)!=null,"reject char array and absolute instance access");
        Check(inst(textTag,idbXml,ownerXml.Replace("Datatype='String[30]'/>","Datatype='String[30]'><AttributeList><BooleanAttribute Name='ExternalWritable'>false</BooleanAttribute></AttributeList></Member>"))!=null,"protected instance buffer rejected");
        CheckCliManifest();
        CheckAlarmGuard();
        Console.WriteLine("PASS: " + count + " HMI guard checks; no project connection or writes."); return 0;
    }
}
