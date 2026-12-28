"""Exercise both published MCP interfaces with throwaway configs. No Portal or PLC connection."""
import json, pathlib, shutil, subprocess, sys, tempfile
Path = pathlib.Path

# Public names at v4.17.1. A count alone will miss an accidental rename.
original = {"tia_" + n for n in """
get_programming_preferences list_process_library read_process_library
render_process_template connection_status list_connections disconnect_all connect
read_hardware_configuration apply_hardware_configuration compile_hardware_configuration
generate_hmi_configuration read_hmi_configuration write_hmi_configuration disconnect
list_blocks list_types list_tag_tables read_tag_table read_hmi_companion_plan
write_hmi_companion write_reviewed_blocks write_tag_table_review import_tag_table
list_block_groups organize_block_groups read_block read_blocks_batch compare_projects
read_logic_patch_plan write_logic_patch read_source read_sources_batch
import_local_files import_block import_source import_blocks_batch import_sources_batch
restore_backup delete_block generate_graph read_graph_model update_graph write_graph
read_graph patch_graph generate_lad list_open_projects list_plcs export_plc_sources
compile_plc compile_hmi list_hmi_text_lists read_hmi_text_list import_hmi_text_list
import_plc_sources save_project read_hmi_editor write_hmi_editor read_hmi_alarms
write_hmi_alarms build_project_index get_project_tree find_references get_task_context
simulation_status simulation_start simulation_control simulation_download
simulation_read simulation_write_test simulation_test_autoreset simulation_peripheral_start
simulation_peripheral_status simulation_peripheral_stop online_status online_connect
online_disconnect online_read online_graph_status online_write_test online_trace_read
online_watch_start online_watch_read online_watch_stop search_hardware_catalog
export_aml import_aml read_unified_hmi compile_unified_hmi list_software_units
query_cross_references read_document read_documents_batch import_document
import_documents_batch simulation_stop
""".split()}
discovery = {"tia_find_tools", "tia_get_tool_usage", "tia_call_readonly_tool"}
def check(ok, reason):
    if not ok:
        raise AssertionError(reason)

def call(name, **args):
    return ("tools/call", dict(name="tia_"+name, arguments=args))

def rpc(exe, cfg, options, requests, invalid=False):
    frames = "".join(json.dumps(dict(jsonrpc="2.0",id=i,method=m,params=p))+"\n"
                     for i,(m,p) in enumerate(requests,1))
    p = subprocess.run([str(exe),"mcp","--config",str(cfg),*options],input=frames.encode(),
                       stdout=subprocess.PIPE,stderr=subprocess.PIPE,timeout=20)
    if invalid:
        check(p.returncode != 0 and not p.stdout, "refuse unknown profile/version")
        return
    check(p.returncode==0, p.stderr[:200])
    lines=p.stdout.splitlines()
    check(len(lines)==len(requests), "reply count")
    result=[]
    for i,line in enumerate(lines,1):
        obj=json.loads(line)
        check(obj["id"]==i and "result" in obj, str(obj)[:220])
        result.append((obj["result"],len(line)))
    return result

def check_contract_errors(exe, cfg, version):
    # None of these frames may reach project selection, discovery or a worker.
    requests = [("tools/call", dict(name="tia_connection_status", arguments=x)) for x in ([], None, "")]
    frames = "".join(json.dumps(dict(jsonrpc="2.0", id=i, method=m, params=p))+"\n"
                     for i, (m,p) in enumerate(requests, 1))
    frames += '{"jsonrpc":"2.0","id":4,"method":"ping"}\n'
    p = subprocess.run([str(exe),"mcp","--config",str(cfg)],input=frames.encode(),
                       stdout=subprocess.PIPE,stderr=subprocess.PIPE,check=True,timeout=20)
    lines = [json.loads(line) for line in p.stdout.splitlines()]
    check([r["id"] for r in lines] == [1,2,3,4] and lines[3]["result"] == {}, "bad frame must not close the client")
    check(all(r["error"]["code"] == -32602 for r in lines[:3]), "reject malformed argument objects")
    mismatched = {"related_blocks_json":"[]"} if version=="V21" else {"sw_import_options":"[]"}
    errors = rpc(exe,cfg,["--portal-version",version],[
        call("write_hmi_configuration",dry_run="false",confirm=False),
        call("write_hmi_configuration",dry_run=True,confirm="true"),
        call("import_blocks_batch", **mismatched),
        call("connection_status",project_path=[]),
    ])
    check(all(r["isError"] and r.get("request_rejected") for r,_ in errors),"refuse invalid policy/target before dispatch")

def tools(exe,cfg,*options):
    (init,_),(catalog,size)=rpc(exe,cfg,options,[("initialize",{}),("tools/list",{})])
    check("tia_find_tools" in init["instructions"],"client instructions")
    defs={t["name"]:t for t in catalog["tools"]}
    check(len(defs)==len(catalog["tools"]),"duplicate tools")
    check(discovery <= defs.keys(),"discovery surface")
    for t in defs.values():
        schema=t["inputSchema"]
        check(set(schema["required"])<=schema["properties"].keys(),t["name"])
        check(all(p.get("description") for p in schema["properties"].values()),"parameter help "+t["name"])
    return defs,size


def verify_alarm_preview(exe, config, root):
    # Tiny synthetic workbook, file-only path. No session, PLC, Portal or UI access.
    from zipfile import ZipFile
    src=root/'alarm-fixture.xlsx'
    with ZipFile(src,'w') as z:
        z.writestr("docProps/custom.xml",'<Properties><property name="TIA_Version"/></Properties>')
        z.writestr("xl/workbook.xml",'<workbook xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="DiscreteAlarms" r:id="r1"/></sheets></workbook>')
        z.writestr("xl/_rels/workbook.xml.rels",'<Relationships><Relationship Id="r1" Target="worksheets/sheet1.xml"/></Relationships>')
        strings=["ID","Name","Class","Trigger tag","Trigger bit","Alarm text [zh-CN], Alarm text","1","Sample","Errors","Demo","0","Original"]
        z.writestr("xl/sharedStrings.xml",'<sst>'+''.join('<si><t>'+s+'</t></si>' for s in strings)+'</sst>')
        rows=['<row r="%s">'%r+''.join('<c r="%s%s" t="s"><v>%s</v></c>'%(col,r,(r-1)*6+i)
              for i,col in enumerate("ABCDEF"))+'</row>' for r in [1,2]]
        z.writestr("xl/worksheets/sheet1.xml",'<worksheet><sheetData>'+''.join(rows)+'</sheetData></worksheet>')
    source=src.read_bytes()
    def preview(text):
        return call("write_hmi_alarms",source_file=str(src),dry_run=True,response_mode="compact",
                    changes_json=json.dumps([dict(op="update",id=1,texts={"zh-CN":text})]))
    for (reply,_),action in zip(rpc(exe,config,[],[preview("Modified"),preview("Original")]),["review_preview","no_change"]):
        check(not reply["isError"],str(reply["content"])[:320])
        data=reply["structuredContent"]
        meta=reply["_meta"]
        check(meta["stages"]["compile"]=="not_run" and not data["imported"],"file preview side effects")
        next_step=meta["nextStep"]
        check(next_step["action"]==action and not next_step["automatic"],next_step)
        if action=="review_preview":
            check(next_step["carry"]=={"expected_hash":data["before_hash"]} and
                  next_step["required_confirmation"]==["confirm"],"bounded alarm hint")
        else:
            check("tool" not in next_step,"no follow-up for unchanged alarms")
    check(src.read_bytes()==source,"preview must leave the file unchanged")
    entries=[json.loads(f.read_text(encoding="utf-8-sig")) for f in (root/"logs"/"execution").glob("*.done")]
    records=[e for e in entries if e["action"]=="tia_write_hmi_alarms"]
    check(len(records)==2 and all(r["stages"]["preflight"]=="passed" and r["next_action"] for r in records),
          "workflow in execution history")
    check(data["before_hash"] not in str(records) and str(src.name) not in str(records),"no hash/file payload in workflow log")
    print("PASS: file-only alarm preview, unchanged guard and execution evidence.")


def test_lad(exe,config,version):
    opt=["--portal-version",version]
    [(usage,_)] = rpc(exe,config,opt,[call("get_tool_usage",tool_name="tia_test_lad")])
    args=usage["structuredContent"]["examples"][0]["arguments"]
    def test(**more): return call("test_lad",**dict(args,**more))
    before=args["before_xml"]
    data={"Enable":True,"Block":False,"Test":False}
    commands=[test(),test(network=0),test(max_rows=1),test(cases=[dict(inputs=data,expected={"Ready":True})]),
              test(cases=[dict(inputs=data,expected={"Ready":False})]),test(after_xml=before),
              test(network=42),test(cases=[dict(inputs={"Enable":True})]),test(cases=[]),
              test(cases=[dict(inputs=dict(data,Test=1))]),test(cases=[dict(inputs=data,expected={"Wrong":True})]),
              test(after_xml=before.replace('Name="Contact"','Name="TON"',1)),
              test(before_xml='<!DOCTYPE x [<!ENTITY x "abc">]><x>&x;</x>'),
              test(after_xml=before.replace('DemoRelay','OtherName')),
              test(cases=[dict(inputs=dict(data,Unknown=False))]),test(before_xml="<Document/>")]
    res=[x[0] for x in rpc(exe,config,opt,commands)]
    def value(i):return res[i]["structuredContent"]
    check(not any(res[i]["isError"] for i in (0,1,2,3,5)),str(res[0])[:340])
    check(value(0)["total"]==8 and value(0)["changed"]==2,"truth table coverage")
    for row in value(0)["rows"]:
        ins=row["inputs"]
        check(row["before"]["Ready"]==(ins["Enable"] and ins["Block"] or ins["Test"]),"parallel logic")
        check(row["after"]["Ready"]==(ins["Enable"] and not ins["Block"] or ins["Test"]),"negated contact")
    check("常闭" in str(value(1)["networks"][0]["changes"]),"contact diff")
    check(value(2)["truncated"] and value(2)["total"]==8 and len(value(2)["rows"])==1,"limit only affects visible rows")
    check(value(3)["asserted"]==1 and value(3)["failed"]==0,"expected after")
    check(res[4]["isError"] and value(4)["failed"]==1 and value(4)["rows"][0]["mismatches"]==["Ready"],"assertion mismatch")
    check(value(5)["changed"]==0,"identical block")
    check(all(x["isError"] for x in res[6:]),"invalid XML/unsupported parts/missing inputs must never pass")
    [reply]=rpc(exe,config,opt+["--profile","compact"],[call("call_readonly_tool",tool_name="tia_test_lad",arguments=args)])
    check(not reply[0]["isError"] and reply[0]["structuredContent"]["changed"]==2,"compact offline LAD gateway")
    print("PASS:",version,"LAD before/after truth table, explicit cases, assertions, protocol and unsupported guards.")

    if version=="V17":
        # Generated XML from the real offline builder, with multiple state and limit cases.
        nets=[dict(coil="Ready",coil_type=k,branches=[[dict(symbol="Enable")]]) for k in ["set","reset","negated"]]
        nets.extend(dict(coil="Ready",branches=[[dict(symbol="In"+str(i)) for i in range(size)]]) for size in [10,11])
        build=call("generate_lad",block_name="Relay",block_number=11,networks_json=json.dumps(nets))
        generated=rpc(exe,config,opt,[build])[0][0]["structuredContent"]["xml"]
        def run(n,**kw):return call("test_lad",before_xml=generated,network=n,**kw)
        extra=rpc(exe,config,opt,[run(1),run(2),run(3),run(4),run(5),
            run(5,cases=[dict(inputs={"In"+str(i):True for i in range(11)},expected={"Ready":True})])])
        for i in range(3):
            r=extra[i][0]["structuredContent"]
            for row in r["rows"]:
                ins=row["inputs"]
                value=(ins["Ready"] or ins["Enable"]) if i==0 else (ins["Ready"] and not ins["Enable"]) if i==1 else not ins["Enable"]
                check(row["after"]["Ready"]==value,"S/R or inverted coil")
        check(extra[3][0]["structuredContent"]["total"]==1024,"10 input exhaustive boundary")
        check(extra[4][0]["isError"] and not extra[5][0]["isError"],"11 inputs require explicit cases")
        import re
        renumber=re.sub(r'UId="(\d+)"',lambda m:'UId="'+str(int(m.group(1))+150)+'"',before)
        [(report,_)] = rpc(exe,config,opt,[test(network=0,after_xml=renumber)])
        check(not report["structuredContent"]["networks"][0]["changes"],"UId renumbering alone is not a contact change")
        print("PASS: generated set/reset/negated coils, enumeration limit, explicit 11-input case and stable UId normalization.")

def validate_examples(exe, config, options, catalog, version):
    names=sorted(catalog.keys()-discovery)
    responses=rpc(exe,config,options,[call("get_tool_usage",tool_name=name) for name in names])
    for name,(reply,_) in zip(names,responses):
        check(not reply["isError"],(version,name,reply.get("diagnostic")))
        info=reply["structuredContent"]
        example=info["examples"][0]
        args=example["arguments"]
        schema=catalog[name]["inputSchema"]
        props=schema["properties"]
        check(example["template_only"] and example["name"]==name,(version,name))
        check(set(schema["required"])<=args.keys()<=props.keys(),(version,name,set(args)-set(props)))
        for field,value in args.items():
            spec=props[field]
            expected={"integer":int,"boolean":bool,"string":str,"array":list,"object":dict}
            check(type(value)==expected[spec["type"]],(version,name,field))
            if "enum" in spec: check(value in spec["enum"],(version,name,field,"enum"))
            if field.endswith("_json"): json.loads(value)
            if "confirm" in field: check(value is False,(version,name,"no consent"))
            if field.startswith("project_path"): check(value.endswith(".ap"+version[1:]),(name,field))
            if field=="portal_version": check(value==version,(version,name,field))
        if "dry_run" in props: check(args["dry_run"] is True,name)
        if name=="tia_import_local_files":
            check(set(props["items"]["items"]["required"])<=args["items"][0].keys(),"local file shape")
        if name=="tia_simulation_download":
            check(("ip" in args)==(version=="V21"),(version,name))
            if version=="V21": check(args["start_plc"] is False,"no implicit start")
    return len(names)

with tempfile.TemporaryDirectory(prefix="catalog-") as tmp:
    root=Path(tmp)
    engine=root/"engines"/"v21"
    engine.mkdir(parents=True)
    main=root/"Bridge.exe"
    secondary=engine/"V21.exe"
    shutil.copytree(Path(__file__).resolve().parents[1]/'templates'/'process',root/'templates'/'process')
    shutil.copy2(sys.argv[1],main)
    shutil.copy2(sys.argv[2],secondary)
    cfg=root/"mcp-config.json"
    vcfg=engine/"mcp-config.json"
    for file,version in [(cfg,"V17"),(vcfg,"V21")]:
        file.write_text(json.dumps(dict(tiaPortalVersion=version,projectPath="Offline.ap"+version[1:],
            connectionMode="AttachOnly",allowProjectUpgrade=False,saveProjectAfterImport=False)))
    native,_=tools(secondary,vcfg)
    (engine/"tool-catalog.json").write_text(json.dumps(list(native.values())))
    full,total=tools(main,cfg)
    for exe,file,version in [(main,cfg,"V17"),(main,cfg,"V21"),(secondary,vcfg,"V21")]:
        check_contract_errors(exe,file,version)
    verify_alarm_preview(main,cfg,root)
    for version in ["V16","V17","V18","V19","V20","V21"]:test_lad(main,cfg,version)
    test_lad(secondary,vcfg,"V21")
    check(len(original)==97 and original<=full.keys(),"legacy surface")
    check("tia_online_diagnose" in full,"local online analysis")
    compact=["--profile","compact"]
    check(set(full)==set(tools(main,cfg,"--profile","full")[0]),"default full")
    sizes={}
    templates=validate_examples(secondary,vcfg,[],native,"V21")
    for version in [None,"V16","V17","V18","V19","V20","V21"]:
        opt=["--portal-version",version] if version else []
        small,size=tools(main,cfg,*compact,*opt)
        check(len(small)==27 and size<40000, (version,len(small),size))
        sizes[version or "auto"]=size
        check(not {"tia_delete_block","tia_simulation_download","tia_online_write_test"} & small.keys(),"compact surface")
        if not version:
            continue
        scoped,_=tools(main,cfg,*opt)
        templates+=validate_examples(main,cfg,opt,scoped,version)
        is21=version=="V21"
        check(("tia_read_document" in scoped)==is21, "native documents")
        check(("tia_import_local_files" in small)!=is21, "import entry")
        check(("tia_simulation_peripheral_start" in scoped)==(version=="V17"), "V17 peripheral")
        for name,old,new in [("tia_simulation_start",["project_path","confirm"],["confirm"]),
                             ("tia_simulation_download",["project_path","instance_name"],["ip","confirm"])]:
            schema=scoped[name]["inputSchema"]
            check(schema["required"]==(new if is21 else old), (version,name))
            check(("ip" in schema["properties"])==is21, "no leaked parameters")
        check(("dry_run" in scoped["tia_simulation_download"]["inputSchema"]["properties"])!=is21,"preflight availability")
    check(len(tools(secondary,vcfg,*compact)[0])==27,"standalone V21")
    for options in (["--profile","small"],["--profile"],["--portal-version","V22"],["--profile","compact","--profile","full"]):
        rpc(main,cfg,options,[("tools/list",{})],True)
    rpc(secondary,vcfg,["--portal-version","V17"],[("tools/list",{})],True)
    def proxy(n,**args):
        return call("call_readonly_tool",tool_name="tia_"+n,arguments=args)
    good=[
        call("find_tools",query="离散报警",portal_version="V17"),
        call("find_tools",limit=1),call("find_tools",offset=1,limit=1),
        call("get_tool_usage",tool_name="tia_simulation_download",project_path="Fixture.ap21"),
        call("get_tool_usage",tool_name="tia_simulation_download",portal_version="V17"),
        call("get_tool_usage",tool_name="tia_simulation_start"),
        proxy("get_programming_preferences"),
        call("find_tools",query="tia_list_types"),
        proxy("list_process_library",limit=5)]
    bad=[
        proxy("save_project",confirm=True),proxy("online_connect"),proxy("simulation_download"),
        proxy("compile_plc"),proxy("call_readonly_tool"),proxy("get_tool_usage"),
        proxy("get_programming_preferences",confirm=True),proxy("get_programming_preferences",unexpected="x"),
        proxy("read_block"),call("call_readonly_tool",tool_name="tia_read_block",arguments=[]),
        call("call_readonly_tool",tool_name="tia_read_block",arguments={"project_path":"B.ap17"},project_path="A.ap17"),
        call("find_tools",limit=-1),call("find_tools",project_path="Fixture.ap17",portal_version="V21"),
        call("get_tool_usage",tool_name="tia_read_document",portal_version="V17"),
        call("get_tool_usage",tool_name="tia_no_such_tool"),call("delete_block")]
    replies=rpc(main,cfg,compact,good+bad)
    for j,(result,_) in enumerate(replies):
        check(result.get("isError")== (j>=len(good)),(j,str(result)[:320]))
    data=[r["structuredContent"] for r,_ in replies[:len(good)]]
    check(any(x["name"]=="tia_read_hmi_alarms" for x in data[0]["items"]),"Chinese search")
    check(data[1]["next_offset"]==1 and data[1]["items"]!=data[2]["items"],"search paging")
    check(data[3]["required"]==["ip","confirm"] and data[3]["preflight_supported"] is False,"V21 usage")
    check(data[4]["required"]==["project_path","instance_name"] and data[4]["preflight_supported"],"legacy usage")
    check(set(data[5]["examples_by_version"])=={"V17","V21"},"ambiguous usage")
    check(data[3]["examples"][0]["access"]=="full", "hidden mutation needs full mode")
    check(all(data[5]["examples_by_version"][v]["example"]["arguments"]["confirm"] is False
              for v in ["V17","V21"]), "version templates never authorize a start")
    check(data[7]["items"][0]["can_proxy"] and data[7]["items"][0]["access"]=="tia_call_readonly_tool","read gateway")
    errors=rpc(main,cfg,["--portal-version","V21"],[
        call("get_tool_usage",tool_name="tia_read_block",project_path="Fixture.ap17"),
        call("simulation_download",dry_run=True),call("simulation_download"),call("simulation_start")])
    check(all(r["isError"] for r,_ in errors),"reject before worker or download")
    for res,_ in errors[1:]:
        check(res["_meta"]["nextStep"]["automatic"] is False and "tool" not in res["_meta"]["nextStep"],
              "invalid call must not suggest a follow-up write")
        check("nextStep.action" in res["content"][0]["text"], "workflow in text client")
    print("PASS: validated", templates, "version-scoped usage examples, including native V21.")
    vcfg.write_text(json.dumps(dict(json.loads(vcfg.read_text()),toolProfiles=["core"])))
    for exe,file in [(secondary,vcfg),(main,cfg)]:
        subset,_=tools(exe,file,"--portal-version","V21")
        check("tia_read_document" not in subset,"disabled native groups")
        result=rpc(exe,file,["--portal-version","V21"],[proxy("read_document")])[0][0]
        check(result["isError"],"proxy must respect group policy")
    print("PASS: 97 legacy tools, online diagnostics, discovery, profiles, version routing and proxy guards. Full bytes",total,"compact bytes",sizes)
