# Time from launch until the screen shows something other than the flat launch placeholder.
# Usage: first_picture.py DEVICE BUNDLE_ID FOLDER LABEL [busy]. "busy" also lists what else keeps the Mac busy.
import subprocess,sys,time
from PIL import Image, ImageStat
d,b,o,label=sys.argv[1:5]; busy=len(sys.argv)>5
subprocess.run(["xcrun","simctl","terminate",d,b],capture_output=True); time.sleep(1.5)
t0=time.time(); out=subprocess.run(["xcrun","simctl","launch",d,b],capture_output=True,text=True).stdout
t1=time.time(); pid=out.split(":")[-1].strip(); shown=None; peeked=False
while time.time()-t1<18:
    t=time.time(); subprocess.run(["xcrun","simctl","io",d,"screenshot","--type=png",o+"/f.png"],capture_output=True)
    im=Image.open(o+"/f.png").convert("L").resize((60,130)).crop((0,14,60,124)); s=ImageStat.Stat(im).stddev[0]
    if s>4: shown=t-t1; break
    if busy and not peeked and t-t1>3.5:
        peeked=True; print("   busiest while waiting:"); print("\n".join("     "+" ".join(l.split()[:2])+" "+l.split("/")[-1][:60] for l in subprocess.run("ps -Ao pcpu,etime,command -r | head -9 | tail -8",shell=True,capture_output=True,text=True).stdout.split("\n") if l.strip()))
    time.sleep(.15)
cpu=subprocess.run(["ps","-o","time=","-p",pid],capture_output=True,text=True).stdout.strip()
print("%-28s launch call %.1f s, first picture after %s, processor time %s"%(label,t1-t0,"%.1f s"%shown if shown is not None else "more than 18 s",cpu),flush=True)
