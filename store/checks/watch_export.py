# Follows an export on a simulator: size of the hidden temp file, finished files, and processor time per process.
# Usage: watch_export.py DEVICE SECONDS
import subprocess, time, sys, os, glob, re
dev, limit = sys.argv[1], float(sys.argv[2])
data = subprocess.run(["xcrun","simctl","get_app_container",dev,"io.github.lowkeyspectator.simplevideoeditor","data"],capture_output=True,text=True).stdout.strip()
folder = data + "/tmp/Export"
def secs(t):
    p = [float(x) for x in re.split("[:]", t.split("-")[-1])]
    s = 0
    for x in p: s = s*60 + x
    return s + (int(t.split("-")[0])*86400 if "-" in t else 0)
def usage():
    out = subprocess.run(["ps","-Ao","pid=,time=,command="],capture_output=True,text=True).stdout
    r = {}
    for line in out.splitlines():
        m = re.match(r"\s*(\d+)\s+(\S+)\s+(.*)", line)
        if m: r[m[1]] = (secs(m[2]), m[3])
    return r
def listing():
    r = []
    if os.path.isdir(folder):
        for n in os.listdir(folder):
            try: r.append((n, os.path.getsize(folder+"/"+n)))
            except OSError: pass
    return r
t0 = time.time(); first = usage(); started = None; last = None
print("load at start", os.getloadavg()[0].__round__(1))
while time.time() - t0 < limit:
    l = listing(); hidden = [x for x in l if x[0].startswith(".")]
    now = time.time() - t0
    if hidden and started is None: started = now; first = usage(); print(f"{now:5.1f}s export file appeared")
    size = sum(x[1] for x in hidden)
    if hidden and (last is None or now - last >= 5): print(f"{now:5.1f}s {size/1e6:7.2f} MB"); last = now
    if started is not None and not hidden:
        print(f"{now:5.1f}s hidden file gone, export took {now-started:.1f}s; folder:", [(n, round(s/1e6,2)) for n,s in l]); break
    time.sleep(0.05)
end = usage(); span = time.time() - t0 - (started or 0)
rows = sorted(((end[p][0]-first.get(p,(0,))[0], p, end[p][1]) for p in end), reverse=True)[:12]
print(f"processor seconds during the {span:.0f}s:")
for s,p,c in rows: print(f"{s:7.1f}  {p:>6}  {('...'+c[-95:]) if len(c)>98 else c}")
print("load at end", os.getloadavg()[0].__round__(1))
