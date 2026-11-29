using System;
using System.Collections.Generic;
using System.IO;
using TiaPortalSourceBridge.Openness;

internal static class ManifestImportChecks
{
    private static int checks;
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; }
    private static ManifestEntry Entry(string name, string path)
    {
        return new ManifestEntry { Kind = "Block", GroupPath = "Station", Name = name, RelativePath = path };
    }
    private static void Main(string[] args)
    {
        string root = args[0];
        Directory.CreateDirectory(root);
        try
        {
            var a = Entry("A", "a.xml"); var b = Entry("B", "b.xml");
            string pa = Path.Combine(root, a.RelativePath), pb = Path.Combine(root,b.RelativePath);
            File.WriteAllText(pa, "A"); File.WriteAllText(pb, "B");
            var entries = new[] { a, b };
            var calls = new List<string>();
            ImportResult result = ManifestImport.Run(entries, root, e => 0, e => "", true, (e,p) => calls.Add(e.Name));
            Check(calls.Count == 2 && result.SuccessCount == 2, "all successful native calls complete once");
            calls.Clear();
            bool unresolved = false;
            try
            {
                ManifestImport.Run(entries, root, e => 0, e => "", true, (e,p) => { calls.Add(e.Name); throw new IOException("fixture lost acknowledgment"); });
            }
            catch (UnconfirmedImportException ex) { unresolved = ex.Message.Contains("a.xml") && ex.InnerException is IOException; }
            Check(unresolved && calls.Count == 1 && calls[0] == "A", "stop at unknown; no replay or later object");
            calls.Clear();
            result = ManifestImport.Run(entries, root, e => 0, e => "", true, (e,p) => {
                calls.Add(e.Name);
                bool locked = false; try { File.WriteAllText(p,"changed during import"); } catch (IOException) { locked = true; }
                Check(locked, "source pinned against concurrent edit");
                if (e == a) File.WriteAllText(pb,"edited after preflight");
            });
            Check(calls.Count == 1 && result.FailureCount == 1 && result.Failures[0].Entry == b, "changed second source skipped before import");
            calls.Clear();
            File.Delete(pb);
            result = ManifestImport.Run(entries, root, e => 0, e => "", false, (e,p) => calls.Add(e.Name));
            Check(calls.Count == 0 && result.FailureCount == 1, "strict preflight fails before first write");
            result = ManifestImport.Run(entries, root, e => 0, e => "", true, (e,p) => calls.Add(e.Name));
            Check(calls.Count == 1 && result.SuccessCount == 1 && result.FailureCount == 1, "continue applies only to known local precheck failures");
            calls.Clear(); bool duplicate = false;
            try { ManifestImport.Run(new[] {a, Entry("a","a.xml")},root,e => 0,e => "",true,(e,p) => calls.Add(e.Name)); }
            catch (InvalidDataException) { duplicate = true; }
            Check(duplicate && calls.Count == 0, "duplicate case-insensitive identity rejected before importing");
            result = ManifestImport.Run(new[] {a, Entry("A","a.xml")},root,e => 0,e => Object.ReferenceEquals(e,a) ? "A" : "B",true,(e,p) => calls.Add(e.Name));
            Check(result.SuccessCount == 2 && calls.Count == 2, "separate Software Units retain identity");
            File.WriteAllText(pb, "B");
            calls.Clear();
            ManifestImport.Run(entries,root,e=>0,e=>"",false,(e,p)=>calls.Add("write "+e.Name),
                (e,p)=>calls.Add("pre "+e.Name),()=>calls.Add("compile"),(e,p)=>calls.Add("verify "+e.Name));
            Check(String.Join("/",calls) == "pre A/pre B/write A/write B/compile/verify A/verify B","preflight before writes, compile once then fresh readback");
            calls.Clear();
            result = ManifestImport.Run(entries,root,e=>0,e=>"",false,(e,p)=>calls.Add("write"),(e,p)=>{ if (e == b) throw new IOException("preflight failure"); });
            Check(result.FailureCount == 1 && calls.Count == 0,"preflight all inputs before mutating");
            unresolved = false;
            try { ManifestImport.Run(entries,root,e=>0,e=>"",false,(e,p)=>calls.Add("write"), null,
                ()=>{throw new IOException("lost compiler");},(e,p)=>calls.Add("verified")); }
            catch (UnconfirmedImportException) { unresolved = true; }
            Check(unresolved && calls.Count == 2,"compilation failed, no confirmed success");
            calls.Clear();
            unresolved = false;
            try { ManifestImport.Run(entries,root,e=>0,e=>"",false,(e,p)=>calls.Add(e.Name), null,
                ()=>File.WriteAllText(pa,"changed after apply"),(e,p)=>calls.Add("verified")); }
            catch (UnconfirmedImportException) { unresolved = true; }
            Check(unresolved && calls.Count == 2,"source changed between apply and recovery read, no replay");
            calls.Clear();
            Action afterCommit = null;
            ManifestImport.Run(entries,root,e=>0,e=>"",false,(e,p)=>calls.Add("apply "+e.Name), null,
                null,(e,p)=>calls.Add("verify "+e.Name), a0=>afterCommit=a0);
            Check(afterCommit != null && String.Join("/",calls)=="apply A/apply B","transaction defers readback");
            calls.Add("commit"); calls.Add("compile"); afterCommit();
            Check(String.Join("/",calls)=="apply A/apply B/commit/compile/verify A/verify B","post-commit engineering readback");
            calls.Clear(); duplicate = false;
            var alias1 = Entry("A","a.xml"); alias1.Format="SCL"; alias1.GroupPath = @"Station\  Subgroup";
            var alias2 = Entry("a","a.xml"); alias2.Format="XML"; alias2.GroupPath = @" /Station//Subgroup/ ";
            try { ManifestImport.Run(new[]{alias1,alias2},root,e=>0,e=>Object.ReferenceEquals(e,alias1) ? " U1 " : "u1",true,
                (e,p)=>calls.Add("apply"), (e,p)=>calls.Add("backup")); }
            catch (InvalidDataException) { duplicate = true; }
            Check(duplicate && calls.Count == 0,"SDK-equivalent unit, group and format aliases rejected before backup or writes");
            duplicate=false; alias2.GroupPath = "AnotherGroup";
            try { ManifestImport.Run(new[]{alias1,alias2}, root,e=>0,e=>"",true,(e,p)=>calls.Add("apply"),
                (e,p)=>calls.Add("backup"),uniquePlcNames:true); }
            catch (InvalidDataException) { duplicate=true; }
            Check(duplicate && calls.Count==0,"new PLC block name cannot appear in two groups of one unit");
            alias2.Kind="Type";
            result=ManifestImport.Run(new[]{alias1,alias2}, root,e=>0,e=>"",true,(e,p)=>calls.Add("apply"),
                uniquePlcNames:true);
            Check(result.SuccessCount==2,"PLC block and type belong to separate collections");
            Console.WriteLine("PASS: " + checks + " two-engine legacy manifest write checks");
        }
        finally { Directory.Delete(root,true); }
    }
}
