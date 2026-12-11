"""List issues that are ready to start: open, not an epic, not waiting for Villem, not in
progress, and every issue under "### Depends on" is closed.
Usage: python tools/ready_issues.py [--json] [--villem]   (--villem lists what waits for Villem instead)"""
import json, re, subprocess, sys

REPO = "integrated-ee/newday-erp"
ORDER = ["M0 Kernel spike", "Slice 1", "R1 Service business", "R2 Reseller", "R3 Manufacturer", "Later"]
VILLEM = {"villem", "needs-villem", "decision"}
BLOCKING = {"epic", "in-progress"} | VILLEM
FOR_VILLEM = "--villem" in sys.argv

def gh_json(*args):
    out = subprocess.run(["gh", *args], capture_output=True, text=True, encoding="utf-8", check=True).stdout
    return json.loads(out)

issues = gh_json("issue", "list", "-R", REPO, "--state", "all", "--limit", "1000",
                 "--json", "number,title,state,stateReason,labels,milestone,body")
# Only issues closed as completed unblock their dependants.
closed = {i["number"] for i in issues if i["state"] == "CLOSED" and i.get("stateReason") == "COMPLETED"}
if len(issues) >= 1000:
    sys.exit("More than 1000 issues: raise the limit in tools/ready_issues.py")
ready = []
for i in issues:
    if i["state"] != "OPEN":
        continue
    labels = {l["name"] for l in i["labels"]}
    if FOR_VILLEM:
        if labels & VILLEM and "epic" not in labels:
            ms = (i["milestone"] or {}).get("title", "Later")
            ready.append({"number": i["number"], "title": i["title"], "milestone": ms, "workstream": ",".join(sorted(labels & VILLEM))})
        continue
    if not i["milestone"] or labels & BLOCKING or i["milestone"]["title"] == "Later":
        continue
    # The "Depends on" section runs until the next heading.
    m = re.search(r"### Depends on\s*\n(.*?)(?=\n#|\Z)", i["body"] or "", re.S)
    deps = [int(n) for n in re.findall(r"#(\d+)", m.group(1))] if m else []
    if all(d in closed for d in deps):
        ms = (i["milestone"] or {}).get("title", "Later")
        ws = next((l[3:] for l in labels if l.startswith("ws:")), "-")
        ready.append({"number": i["number"], "title": i["title"], "milestone": ms, "workstream": ws})

ready.sort(key=lambda r: (ORDER.index(r["milestone"]) if r["milestone"] in ORDER else 99, r["number"]))
if "--json" in sys.argv:
    print(json.dumps(ready, indent=1))
else:
    for r in ready:
        print(f"#{r['number']:<4} {r['milestone']:<22} {r['workstream']:<14} {r['title']}")
