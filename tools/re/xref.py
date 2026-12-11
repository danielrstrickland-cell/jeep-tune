import sys,collections
d=open('/home/claude/data/flash.bin','rb').read()
CAL=(0x2000,0x42ab)
refs=collections.defaultdict(list)
for i in range(2,len(d)-1):
    if CAL[0]<=i<CAL[1]: continue
    v=(d[i]<<8)|d[i+1]
    if CAL[0]<=v<CAL[1]:
        p=d[i-2:i].hex()
        if p[:2] in ('17','27','37') :
            refs[v].append((i-2,p))
import pickle; pickle.dump(dict(refs),open('/home/claude/hunt/refs.pkl','wb'))
if __name__=='__main__':
    for a in sys.argv[1:]:
        a=int(a,16)
        for v in range(a-4,a+5):
            if v in refs: print(f"{v:04x}: "+" ".join(f"{o:05x}:{p}" for o,p in refs[v]))
